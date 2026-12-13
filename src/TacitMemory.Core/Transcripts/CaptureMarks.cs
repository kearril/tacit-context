using Dapper;
using Microsoft.Data.Sqlite;

namespace TacitMemory.Core.Transcripts;

/// <summary>One pending update to capture_marks for a single client.</summary>
internal sealed record CaptureMarkUpdate(string Key, string Cursor, string? Output, bool PreserveExistingOutput);

/// <summary>
/// Per-machine capture watermark database at state/capture.db, kept separate from cache/index.db so `tacit reindex`
/// never discards capture progress.
/// </summary>
internal sealed class CaptureMarks(string stateDirectory)
{
    private readonly Lock _gate = new();

    public string DatabasePath => Path.Combine(stateDirectory, "capture.db");

    public Dictionary<string, (string Cursor, string Output)> ReadClient(string client)
    {
        lock (_gate)
        {
            if (!File.Exists(DatabasePath))
                return new Dictionary<string, (string Cursor, string Output)>(StringComparer.Ordinal);
            using var connection = Open();
            var rows = connection.Query<(string Key, string Cursor, string Output)>(
                "SELECT key, cursor, output FROM capture_marks WHERE client = @client",
                new { client });
            var marks = new Dictionary<string, (string Cursor, string Output)>(StringComparer.Ordinal);
            foreach (var row in rows)
                marks[row.Key] = (row.Cursor, row.Output);
            return marks;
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
