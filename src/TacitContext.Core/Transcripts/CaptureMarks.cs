using Dapper;
using Microsoft.Data.Sqlite;
using TacitContext.Core.Service;

namespace TacitContext.Core.Transcripts;

/// <summary>One pending update to capture_marks for a single client.</summary>
internal sealed record CaptureMarkUpdate(string Key, string Cursor, string? Output, bool PreserveExistingOutput);

/// <summary>One pending update to capture_runs for a single client.</summary>
internal sealed record CaptureRunUpdate(string Client, string RunAt, bool Succeeded, bool Captured, string? Error);

/// <summary>
/// Per-machine capture state database at state/capture.db, kept separate from cache/index.db so `tacit reindex`
/// never discards capture watermarks or per-client run status.
/// </summary>
internal sealed class CaptureMarks(string stateDirectory)
{
    private readonly Lock _gate = new();
    // SIMPLIFIED: in-process cache of capture_runs for single-instance service; multi-instance sharing state/capture.db would need direct reads.
    private Dictionary<string, CaptureRunStatus>? _runsCache;

    public string DatabasePath => Path.Combine(stateDirectory, "capture.db");

    public Dictionary<string, (string Cursor, string Output)> ReadClient(string client)
    {
        lock (_gate)
        {
            if (!File.Exists(DatabasePath))
                return new Dictionary<string, (string Cursor, string Output)>(StringComparer.Ordinal);
            using var connection = Open();
            var marks = new Dictionary<string, (string Cursor, string Output)>(StringComparer.Ordinal);
            using var reader = connection.ExecuteReader(
                "SELECT key, cursor, output FROM capture_marks WHERE client = @client",
                new { client });
            while (reader.Read())
                marks[reader.GetString(0)] = (reader.GetString(1), reader.GetString(2));
            return marks;
        }
    }

    /// <summary>
    /// Reads persisted per-client run status without creating state/capture.db or running write DDL, so status polling
    /// stays side-effect-free on fresh machines and upgrades from older databases lacking capture_runs.
    /// </summary>
    public IReadOnlyDictionary<string, CaptureRunStatus> ReadRuns()
    {
        lock (_gate)
        {
            if (_runsCache is not null)
                return new Dictionary<string, CaptureRunStatus>(_runsCache, StringComparer.Ordinal);
            if (!File.Exists(DatabasePath))
                return new Dictionary<string, CaptureRunStatus>(StringComparer.Ordinal);

            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = DatabasePath,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false,
            }.ToString());
            connection.Open();
            connection.Execute("PRAGMA busy_timeout = 30000;");

            if (connection.ExecuteScalar<long>(
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'capture_runs'") == 0)
                return new Dictionary<string, CaptureRunStatus>(StringComparer.Ordinal);

            var runs = new Dictionary<string, CaptureRunStatus>(StringComparer.Ordinal);
            using var reader = connection.ExecuteReader(
                "SELECT client, last_run_at, last_ok_at, last_captured_at, last_error FROM capture_runs");
            while (reader.Read())
            {
                runs[reader.GetString(0)] = new CaptureRunStatus(
                    reader.IsDBNull(1) ? null : reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4));
            }

            _runsCache = runs;
            return new Dictionary<string, CaptureRunStatus>(runs, StringComparer.Ordinal);
        }
    }

    public void RecordRuns(IReadOnlyList<CaptureRunUpdate> updates)
    {
        if (updates.Count == 0)
            return;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            foreach (var update in updates)
            {
                if (update.Succeeded)
                {
                    connection.Execute(
                        """
                        INSERT INTO capture_runs (client, last_run_at, last_ok_at, last_captured_at, last_error)
                        VALUES (@client, @runAt, @runAt, @capturedAt, NULL)
                        ON CONFLICT (client) DO UPDATE SET
                            last_run_at = excluded.last_run_at,
                            last_ok_at = excluded.last_ok_at,
                            last_captured_at = COALESCE(excluded.last_captured_at, capture_runs.last_captured_at),
                            last_error = NULL
                        """,
                        new { client = update.Client, runAt = update.RunAt, capturedAt = update.Captured ? update.RunAt : null },
                        transaction);
                }
                else
                {
                    connection.Execute(
                        """
                        INSERT INTO capture_runs (client, last_run_at, last_ok_at, last_captured_at, last_error)
                        VALUES (@client, @runAt, NULL, NULL, @error)
                        ON CONFLICT (client) DO UPDATE SET
                            last_run_at = excluded.last_run_at,
                            last_error = excluded.last_error
                        """,
                        new { client = update.Client, runAt = update.RunAt, error = update.Error },
                        transaction);
                }
            }

            transaction.Commit();

            if (_runsCache is not null)
            {
                foreach (var update in updates)
                {
                    _runsCache.TryGetValue(update.Client, out var prior);
                    _runsCache[update.Client] = update.Succeeded
                        ? new CaptureRunStatus(
                            update.RunAt,
                            update.RunAt,
                            update.Captured ? update.RunAt : prior?.LastCapturedAt,
                            null)
                        : new CaptureRunStatus(
                            update.RunAt,
                            prior?.LastOkAt,
                            prior?.LastCapturedAt,
                            update.Error);
                }
            }
        }
    }

    public void CommitClient(string client, IReadOnlyList<CaptureMarkUpdate> updates)
    {
        if (updates.Count == 0)
            return;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            foreach (var update in updates)
            {
                if (update.PreserveExistingOutput)
                {
                    connection.Execute(
                        """
                        INSERT INTO capture_marks (client, key, cursor, output)
                        VALUES (@client, @key, @cursor, '')
                        ON CONFLICT (client, key) DO UPDATE SET cursor = excluded.cursor
                        """,
                        new { client, key = update.Key, cursor = update.Cursor },
                        transaction);
                }
                else
                {
                    connection.Execute(
                        """
                        INSERT INTO capture_marks (client, key, cursor, output)
                        VALUES (@client, @key, @cursor, @output)
                        ON CONFLICT (client, key) DO UPDATE SET cursor = excluded.cursor, output = excluded.output
                        """,
                        new { client, key = update.Key, cursor = update.Cursor, output = update.Output ?? "" },
                        transaction);
                }
            }

            transaction.Commit();
        }
    }

    /// <summary>Clears the output path for one deleted session while keeping its cursor so normal scans will not revive it.</summary>
    public void ClearOutput(string output)
    {
        lock (_gate)
        {
            if (!File.Exists(DatabasePath))
                return;
            using var connection = Open();
            connection.Execute("UPDATE capture_marks SET output = '' WHERE output = @output", new { output });
        }
    }

    public void DeleteClient(string client)
    {
        lock (_gate)
        {
            if (!File.Exists(DatabasePath))
                return;
            using var connection = Open();
            connection.Execute("DELETE FROM capture_marks WHERE client = @client", new { client });
        }
    }

    public void ClearAll()
    {
        lock (_gate)
        {
            if (!File.Exists(DatabasePath))
                return;
            using var connection = Open();
            connection.Execute("DELETE FROM capture_marks");
        }
    }

    private SqliteConnection Open()
    {
        Directory.CreateDirectory(stateDirectory);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DatabasePath, Pooling = false }.ToString());
        try
        {
            connection.Open();
            connection.Execute("""
                PRAGMA journal_mode = WAL;
                PRAGMA busy_timeout = 30000;
                CREATE TABLE IF NOT EXISTS capture_marks (
                    client TEXT NOT NULL,
                    key TEXT NOT NULL,
                    cursor TEXT NOT NULL,
                    output TEXT NOT NULL,
                    PRIMARY KEY (client, key)
                );
                CREATE INDEX IF NOT EXISTS capture_marks_output ON capture_marks (output);
                CREATE TABLE IF NOT EXISTS capture_runs (
                    client TEXT PRIMARY KEY,
                    last_run_at TEXT,
                    last_ok_at TEXT,
                    last_captured_at TEXT,
                    last_error TEXT
                );
                """);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}
