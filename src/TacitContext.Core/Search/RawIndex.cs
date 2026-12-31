using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Dapper;
using Microsoft.Data.Sqlite;
using TacitContext.Core.Configuration;
using TacitContext.Core.Index;
using TacitContext.Core.Injection;

namespace TacitContext.Core.Search;

/// <summary>
/// A chunk found by a raw transcript search. <see cref="Source"/> is a transcript id
/// (&lt;machine&gt;/&lt;client&gt;/&lt;YYYY-MM&gt;/&lt;session&gt;).
/// </summary>
internal sealed record ChunkHit(
    string Source,
    int Ordinal,
    string Text,
    int? LineFrom,
    int? LineTo,
    double Rrf,
    int? SessionHits = null,
    string? ToolText = null,
    string? TsFrom = null,
    string? TsTo = null,
    string? ContextPrefix = null);

/// <summary>
/// The derived index of raw transcripts at cache/index.db paired with an attached content-addressed vector cache at
/// cache/vectors.db: chunks (pure dialogue text plus separate synthetic context_prefix), 4-column raw_fts with
/// raw_fts_vocab term statistics, raw_sessions metadata with deterministic SHA-256 short-id hashes, and raw_exchanges
/// turn metadata. index.db can be deleted or rebuilt independently without losing cached vectors in vectors.db.
/// Query methods live in <c>RawIndex.Query.cs</c>; short-id resolution and outline caches live in <c>RawIndex.Handles.cs</c>.
/// </summary>
internal sealed partial class RawIndex : IDisposable
{
    internal const string SchemaVersion = "4";
    internal const string VectorsSchemaVersion = "1";

    private readonly string _rawPath;
    private readonly string _databasePath;
    private readonly string _vectorsPath;
    private readonly string? _embeddingModel;
    private readonly Lock _gate = new();
    private SqliteConnection _connection;

    public RawIndex(string databasePath, string rawPath, string? embeddingModel, string? vectorsPath = null)
    {
        _databasePath = databasePath;
        _rawPath = rawPath;
        _vectorsPath = vectorsPath ?? Path.Combine(Path.GetDirectoryName(databasePath)!, "vectors.db");
        _embeddingModel = embeddingModel;
        Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(_vectorsPath)!);
        _connection = OpenCurrent();
        try
        {
            SyncEmbeddingModelLocked();
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    internal string RawPath => _rawPath;

    internal string VectorsPath => _vectorsPath;

    public void Dispose()
    {
        lock (_gate)
            _connection.Dispose();
    }

    /// <summary>Brings every transcript up to date and drops those gone from disk. Rebuilds on corruption.</summary>
    public void Sync()
    {
        try
        {
            SyncAllRaw();
        }
        catch (SqliteException e) when (IsCorrupt(e))
        {
            lock (_gate)
                RecoverCorruptDatabaseLocked();
            SyncAllRaw();
        }
    }

    /// <summary>
    /// Deletes and recreates both cache/index.db and cache/vectors.db from raw/, clearing stored vectors so both
    /// corruption and an embedding dimension change recover cleanly. Returns how many transcripts are indexed.
    /// </summary>
    public int Rebuild()
    {
        lock (_gate)
            ResetBothDatabasesLocked();
        Sync();
        lock (_gate)
            return _connection.ExecuteScalar<int>("SELECT count(*) FROM raw_sessions");
    }

    private void SyncAllRaw()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (Directory.Exists(_rawPath))
        {
            foreach (var file in Directory.EnumerateFiles(_rawPath, "*.jsonl", SearchOption.AllDirectories))
                if (SyncTranscript(Path.GetRelativePath(_rawPath, file)) is { } id)
                    seen.Add(id);
        }

        lock (_gate)
        {
            // A transcript written while this scan ran is not in seen but is on disk: keep it.
            foreach (var id in _connection.Query<string>("SELECT id FROM raw_sessions").Where(id => !seen.Contains(id)).ToList())
                if (!File.Exists(PathOf(id)))
                    Remove(id, null);
        }
    }

    private string PathOf(string id) => Path.Combine(_rawPath, id + ".jsonl");

    private sealed record TranscriptIndexData(
        RawSessionRow Session,
        string? FirstChunkPrefix,
        string? LaterChunkPrefix,
        List<Chunk> Chunks,
        List<RawExchange> Exchanges);

    private string? SyncSession(string id, Func<string, TranscriptIndexData> read)
    {
        var path = PathOf(id);
        lock (_gate)
        {
            if (!File.Exists(path))
            {
                Remove(id, null);
                return null;
            }

            var bytes = TextFile.ReadSharedBytes(path);
            var hash = ContentHash.Of(bytes);
            if (_connection.ExecuteScalar<string?>("SELECT hash FROM raw_sessions WHERE id = @id", new { id }) == hash)
                return id;
            if (TextFile.Decode(bytes) is not { } decoded)
            {
                Remove(id, null);
                return null;
            }

            var data = read(decoded.Text);
            using var transaction = _connection.BeginTransaction();
            Remove(id, transaction);
            _connection.Execute(
                """
                INSERT INTO raw_sessions (id, hash, id_hash, machine, client, cwd, title, started, ended, entries)
                VALUES (@Id, @Hash, @IdHash, @Machine, @Client, @Cwd, @Title, @Started, @Ended, @Entries)
                """,
                new
                {
                    data.Session.Id,
                    Hash = hash,
                    data.Session.IdHash,
                    data.Session.Machine,
                    data.Session.Client,
                    data.Session.Cwd,
                    data.Session.Title,
                    data.Session.Started,
                    data.Session.Ended,
                    data.Session.Entries,
                },
                transaction);

            foreach (var exchange in data.Exchanges)
            {
                _connection.Execute(
                    """
                    INSERT INTO raw_exchanges (source, turn, line_from, line_to, ts, user_preview, assistant_preview, assistant_chars, tool_count)
                    VALUES (@source, @Turn, @LineFrom, @LineTo, @Ts, @UserPreview, @AssistantPreview, @AssistantChars, @ToolCount)
                    """,
                    new
                    {
                        source = id,
                        exchange.Turn,
                        exchange.LineFrom,
                        exchange.LineTo,
                        exchange.Ts,
                        exchange.UserPreview,
                        exchange.AssistantPreview,
                        exchange.AssistantChars,
                        exchange.ToolCount,
                    },
                    transaction);
            }

            for (var i = 0; i < data.Chunks.Count; i++)
            {
                var chunk = data.Chunks[i];
                var chunkHeader = i == 0 ? data.FirstChunkPrefix : data.LaterChunkPrefix;
                var pureDialogue = chunk.EmbedText ?? chunk.Text;
                var contextPrefix = chunk.ContextPrefix;
                var embed = JoinNonEmpty("\n", chunkHeader, contextPrefix, pureDialogue);
                var chunkId = _connection.ExecuteScalar<long>(
                    """
                    INSERT INTO chunks (source, ordinal, text, context_prefix, embed, embed_hash, line_from, line_to, tool_text, ts_from, ts_to)
                    VALUES (@id, @i, @text, @contextPrefix, @embed, @embedHash, @from, @to, @toolText, @tsFrom, @tsTo)
                    RETURNING id
                    """,
                    new
                    {
                        id,
                        i,
                        text = chunk.Text,
                        contextPrefix,
                        embed,
                        embedHash = ContentHash.Of(embed),
                        from = chunk.LineFrom,
                        to = chunk.LineTo,
                        toolText = chunk.ToolText,
                        tsFrom = chunk.TsFrom,
                        tsTo = chunk.TsTo,
                    },
                    transaction);
                _connection.Execute(
                    "INSERT INTO raw_fts (rowid, header, context, dialogue, tools) VALUES (@chunkId, @header, @context, @dialogue, @tools)",
                    new
                    {
                        chunkId,
                        header = IndexText.ForIndex(chunkHeader ?? ""),
                        context = IndexText.ForIndex(contextPrefix ?? ""),
                        dialogue = IndexText.ForIndex(pureDialogue),
                        tools = IndexText.ForIndex(chunk.ToolText ?? ""),
                    },
                    transaction);
            }

            transaction.Commit();
            return id;
        }
    }

    private void Remove(string id, SqliteTransaction? transaction)
    {
        _connection.Execute("DELETE FROM raw_fts WHERE rowid IN (SELECT id FROM chunks WHERE source = @id)", new { id }, transaction);
        _connection.Execute("DELETE FROM raw_exchanges WHERE source = @id", new { id }, transaction);
        _connection.Execute("DELETE FROM chunks WHERE source = @id", new { id }, transaction);
        _connection.Execute("DELETE FROM raw_sessions WHERE id = @id", new { id }, transaction);
    }

    /// <summary>Texts still waiting for a vector, by the hash they are stored under.</summary>
    internal IReadOnlyList<(string Hash, string Text)> PendingEmbeds(int limit)
    {
        lock (_gate)
        {
            var list = new List<(string Hash, string Text)>();
            using var reader = _connection.ExecuteReader(
                "SELECT embed_hash, min(embed) FROM chunks WHERE embed_hash NOT IN (SELECT hash FROM vec.vectors) GROUP BY embed_hash LIMIT @limit",
                new { limit });
            while (reader.Read())
                list.Add((reader.GetString(0), reader.GetString(1)));
            return list;
        }
    }

    private void StoreVectors(IReadOnlyList<(string Hash, float[] Vector)> vectors)
    {
        lock (_gate)
        {
            // Vectors of another length come from a reconfigured model and cannot be compared with the stored ones.
            var dimensions = vectors[0].Vector.Length.ToString(CultureInfo.InvariantCulture);
            if (VecMeta("embedding_dimensions") != dimensions)
            {
                _connection.Execute("DELETE FROM vec.vectors");
                SetVecMeta("embedding_dimensions", dimensions);
            }

            using var transaction = _connection.BeginTransaction();
            foreach (var (hash, vector) in vectors)
                _connection.Execute("INSERT OR REPLACE INTO vec.vectors (hash, vector) VALUES (@hash, @blob)",
                    new { hash, blob = MemoryMarshal.AsBytes(vector.AsSpan()).ToArray() }, transaction);
            transaction.Commit();
        }
    }

    /// <summary>
    /// Embeds every chunk still without a vector, a batch at a time. Stops at the first batch the model does not answer,
    /// so search keeps working with the vectors already there.
    /// </summary>
    public async Task FillVectorsAsync(Func<IReadOnlyList<string>, CancellationToken, Task<float[][]?>> embed, CancellationToken cancellationToken, int batch = 32)
    {
        while (PendingEmbeds(batch) is { Count: > 0 } pending)
        {
            if (await embed(pending.Select(item => item.Text).ToList(), cancellationToken) is not { } vectors || vectors.Length != pending.Count
                || vectors.Any(vector => vector.Length == 0 || vector.Length != vectors[0].Length))
                return;
            StoreVectors(pending.Select((item, i) => (item.Hash, vectors[i])).ToList());
        }
    }

    private IReadOnlyList<ChunkHit> LoadRankedChunksLocked(Dictionary<long, double> fused)
    {
        if (fused.Count == 0)
            return [];
        var hits = new List<ChunkHit>(fused.Count);
        using var reader = _connection.ExecuteReader(
            "SELECT id, source, ordinal, text, line_from, line_to, tool_text, ts_from, ts_to, context_prefix FROM chunks WHERE id IN @ids",
            new { ids = fused.Keys.ToArray() });
        while (reader.Read())
        {
            hits.Add(new ChunkHit(
                reader.GetString(1),
                reader.GetInt32(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetInt32(4),
                reader.IsDBNull(5) ? null : reader.GetInt32(5),
                fused[reader.GetInt64(0)],
                SessionHits: null,
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetString(9)));
        }

        // Ties break by source and position, not by row id, so a rebuilt index answers in the same order.
        return hits
            .OrderByDescending(hit => hit.Rrf)
            .ThenBy(hit => hit.Source, StringComparer.Ordinal)
            .ThenBy(hit => hit.Ordinal)
            .ToList();
    }

    private IEnumerable<long> ReadNearestLocked(string sql, object args, float[] query, int count, int? maxPerSession = null)
    {
        var scored = new List<(long Id, string Source, long Ordinal, double Similarity)>();
        using var reader = _connection.ExecuteReader(sql, args);
        while (reader.Read())
        {
            var blob = (byte[])reader.GetValue(3);
            if (blob.Length == query.Length * sizeof(float))
                scored.Add((reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2), Cosine(MemoryMarshal.Cast<byte, float>(blob), query)));
        }

        var ordered = scored
            .OrderByDescending(item => item.Similarity)
            .ThenBy(item => item.Source, StringComparer.Ordinal)
            .ThenBy(item => item.Ordinal);

        if (maxPerSession is not { } cap)
            return ordered.Take(count).Select(item => item.Id);

        var selected = new List<long>(Math.Min(count, scored.Count));
        var perSession = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in ordered)
        {
            var current = perSession.GetValueOrDefault(item.Source);
            if (current >= cap)
                continue;
            perSession[item.Source] = current + 1;
            selected.Add(item.Id);
            if (selected.Count >= count)
                break;
        }
        return selected;
    }

    /// <summary>Cosine similarity of two vectors of the same length; 0 when either is all zeros.</summary>
    internal static double Cosine(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var length = a.Length;
        var width = Vector<float>.Count;
        var dot = Vector<float>.Zero;
        var normA = Vector<float>.Zero;
        var normB = Vector<float>.Zero;
        var i = 0;
        for (; i <= length - width; i += width)
        {
            var va = new Vector<float>(a.Slice(i, width));
            var vb = new Vector<float>(b.Slice(i, width));
            dot += va * vb;
            normA += va * va;
            normB += vb * vb;
        }

        double d = Vector.Sum(dot), na = Vector.Sum(normA), nb = Vector.Sum(normB);
        for (; i < length; i++)
        {
            d += a[i] * b[i];
            na += a[i] * a[i];
            nb += b[i] * b[i];
        }

        var denominator = Math.Sqrt(na) * Math.Sqrt(nb);
        return denominator > 0 ? d / denominator : 0;
    }

    /// <summary>Live raw chunk counts and how many of them have a stored vector (excluding orphan vectors).</summary>
    public (int EmbeddedChunks, int TotalChunks) ChunkStats()
    {
        lock (_gate)
        {
            var total = _connection.ExecuteScalar<int>("SELECT count(*) FROM chunks");
            var embedded = _connection.ExecuteScalar<int>(
                "SELECT count(*) FROM chunks c WHERE EXISTS (SELECT 1 FROM vec.vectors v WHERE v.hash = c.embed_hash)");
            return (embedded, total);
        }
    }

    /// <summary>The length of the stored vectors, or null before any is stored.</summary>
    public int? Dimensions
    {
        get
        {
            lock (_gate)
                return VecMeta("embedding_dimensions") is { } value ? int.Parse(value, CultureInfo.InvariantCulture) : null;
        }
    }

    private string? VecMeta(string key) =>
        _connection.ExecuteScalar<string?>("SELECT value FROM vec.meta WHERE key = @key", new { key });

    private void SetVecMeta(string key, string value) =>
        _connection.Execute(
            "INSERT INTO vec.meta (key, value) VALUES (@key, @value) ON CONFLICT (key) DO UPDATE SET value = excluded.value",
            new { key, value });

    private static bool IsCorrupt(SqliteException exception) => exception.SqliteErrorCode is 11 or 14 or 26;

    private void SyncEmbeddingModelLocked()
    {
        // Vectors of another model are not comparable to the query's. With no model configured they are kept for its return.
        if (_embeddingModel is not null && VecMeta("embedding_model") != _embeddingModel)
        {
            _connection.Execute("DELETE FROM vec.vectors");
            _connection.Execute("DELETE FROM vec.meta WHERE key = 'embedding_dimensions'");
            SetVecMeta("embedding_model", _embeddingModel);
        }
    }

    private void RecoverCorruptDatabaseLocked()
    {
        _connection.Dispose();
        EnsureVectorsDbHealthy();
        var freshIndex = CreateFreshIndexDb();
        try
        {
            AttachVectors(freshIndex);
            _connection = freshIndex;
        }
        catch (SqliteException e) when (IsCorrupt(e))
        {
            freshIndex.Dispose();
            CreateFreshVectorsDb();
            var retry = CreateFreshIndexDb();
            try
            {
                AttachVectors(retry);
                _connection = retry;
            }
            catch
            {
                retry.Dispose();
                throw;
            }
        }
        catch
        {
            freshIndex.Dispose();
            throw;
        }
        SyncEmbeddingModelLocked();
    }

    private void ResetBothDatabasesLocked()
    {
        _connection.Dispose();
        CreateFreshVectorsDb();
        _connection = CreateFreshIndexDb();
        AttachVectors(_connection);
        if (_embeddingModel is not null)
            SetVecMeta("embedding_model", _embeddingModel);
    }

    private SqliteConnection OpenCurrent()
    {
        EnsureVectorsDbHealthy();
        var indexConn = OpenOrRecreateIndexDb();
        try
        {
            AttachVectors(indexConn);
            return indexConn;
        }
        catch (SqliteException e) when (IsCorrupt(e))
        {
            indexConn.Dispose();
            CreateFreshVectorsDb();
            var retry = OpenOrRecreateIndexDb();
            try
            {
                AttachVectors(retry);
                return retry;
            }
            catch
            {
                retry.Dispose();
                throw;
            }
        }
        catch
        {
            indexConn.Dispose();
            throw;
        }
    }

    private void EnsureVectorsDbHealthy()
    {
        SqliteConnection? existing = null;
        try
        {
            existing = ConnectFile(_vectorsPath);
            var hasMeta = existing.ExecuteScalar<long>("SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = 'meta'") > 0;
            var hasVectors = existing.ExecuteScalar<long>("SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = 'vectors'") > 0;
            if (hasMeta
                && hasVectors
                && existing.ExecuteScalar<string?>("SELECT value FROM meta WHERE key = 'schema'") == VectorsSchemaVersion
                && existing.ExecuteScalar<string?>("PRAGMA quick_check") == "ok")
                return;
        }
        catch (SqliteException)
        {
            // Corrupt or not a database: rebuilt below.
        }
        finally
        {
            existing?.Dispose();
        }

        CreateFreshVectorsDb();
    }

    private void CreateFreshVectorsDb()
    {
        DeleteDatabaseFiles(_vectorsPath);
        using var fresh = ConnectFile(_vectorsPath);
        fresh.Execute($"""
            CREATE TABLE meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE TABLE vectors (hash TEXT PRIMARY KEY, vector BLOB NOT NULL);
            INSERT INTO meta (key, value) VALUES ('schema', '{VectorsSchemaVersion}');
            """);
    }

    private SqliteConnection OpenOrRecreateIndexDb()
    {
        SqliteConnection? existing = null;
        try
        {
            existing = ConnectFile(_databasePath);
            var hasMeta = existing.ExecuteScalar<long>("SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = 'meta'") > 0;
            if (hasMeta
                && existing.ExecuteScalar<string?>("SELECT value FROM main.meta WHERE key = 'schema'") == SchemaVersion
                && existing.ExecuteScalar<string?>("PRAGMA main.quick_check") == "ok")
                return existing;
        }
        catch (SqliteException)
        {
            // Corrupt or not a database: rebuilt below.
        }
        catch
        {
            existing?.Dispose();
            throw;
        }

        existing?.Dispose();
        return CreateFreshIndexDb();
    }

    private SqliteConnection CreateFreshIndexDb()
    {
        DeleteDatabaseFiles(_databasePath);
        var fresh = ConnectFile(_databasePath);
        try
        {
            fresh.Execute($"""
                CREATE TABLE meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                CREATE TABLE raw_sessions (id TEXT PRIMARY KEY, hash TEXT NOT NULL, id_hash TEXT NOT NULL, machine TEXT NOT NULL, client TEXT NOT NULL, cwd TEXT NOT NULL, title TEXT NOT NULL, started TEXT NOT NULL, ended TEXT NOT NULL, entries INTEGER NOT NULL);
                CREATE INDEX raw_sessions_id_hash ON raw_sessions (id_hash);
                CREATE INDEX raw_sessions_ended ON raw_sessions (ended DESC);
                CREATE INDEX raw_sessions_scope ON raw_sessions (machine, client, ended DESC);
                CREATE TABLE raw_exchanges (source TEXT NOT NULL, turn INTEGER NOT NULL, line_from INTEGER NOT NULL, line_to INTEGER NOT NULL, ts TEXT NOT NULL, user_preview TEXT, assistant_preview TEXT, assistant_chars INTEGER NOT NULL, tool_count INTEGER NOT NULL, PRIMARY KEY (source, turn));
                CREATE TABLE chunks (id INTEGER PRIMARY KEY, source TEXT NOT NULL, ordinal INTEGER NOT NULL, text TEXT NOT NULL, context_prefix TEXT, embed TEXT NOT NULL, embed_hash TEXT NOT NULL, line_from INTEGER, line_to INTEGER, tool_text TEXT, ts_from TEXT, ts_to TEXT);
                CREATE INDEX chunks_source ON chunks (source);
                CREATE INDEX chunks_embed ON chunks (embed_hash);
                CREATE VIRTUAL TABLE raw_fts USING fts5 (header, context, dialogue, tools, tokenize = 'unicode61');
                CREATE VIRTUAL TABLE raw_fts_vocab USING fts5vocab (raw_fts, col);
                INSERT INTO main.meta (key, value) VALUES ('schema', '{SchemaVersion}');
                """);
            return fresh;
        }
        catch
        {
            fresh.Dispose();
            throw;
        }
    }

    private void AttachVectors(SqliteConnection connection)
    {
        connection.Execute("ATTACH DATABASE @path AS vec", new { path = _vectorsPath });
        connection.Execute("PRAGMA vec.journal_mode = WAL;");
    }

    private static void DeleteDatabaseFiles(string path)
    {
        foreach (var suffix in (string[])["", "-wal", "-shm", "-journal"])
            File.Delete(path + suffix);
    }

    private static SqliteConnection ConnectFile(string path)
    {
        // No pooling: a pooled handle would keep the file open after Dispose and block deleting it.
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        try
        {
            connection.Open();
            connection.Execute("PRAGMA journal_mode = WAL; PRAGMA busy_timeout = 30000;");
            return connection;
        }
        catch
        {
            // An open handle would keep a corrupt file from being deleted and rebuilt.
            connection.Dispose();
            throw;
        }
    }

    private static string JoinNonEmpty(string separator, string? first, string? second, string? third)
    {
        var parts = new List<string>(3);
        if (!string.IsNullOrEmpty(first))
            parts.Add(first);
        if (!string.IsNullOrEmpty(second))
            parts.Add(second);
        if (!string.IsNullOrEmpty(third))
            parts.Add(third);
        return string.Join(separator, parts);
    }
}
