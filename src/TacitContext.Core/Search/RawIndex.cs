using System.Globalization;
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
/// The derived index of raw transcripts at cache/index.db paired with an attached content-addressed unit-vector cache
/// at cache/vectors.db: chunks (pure dialogue text plus separate synthetic context_prefix), 4-column raw_fts with an
/// in-memory dialogue term document-frequency dictionary, raw_sessions metadata with deterministic SHA-256 short-id
/// hashes, and raw_exchanges turn metadata. index.db can be deleted or rebuilt independently without losing cached
/// vectors in vectors.db.
/// Query methods live in <c>RawIndex.Query.cs</c>; vector math and slab cache live in <c>RawIndex.Vectors.cs</c>;
/// short-id resolution and outline caches live in <c>RawIndex.Handles.cs</c>.
/// </summary>
internal sealed partial class RawIndex : IDisposable
{
    internal const string SchemaVersion = "6";
    internal const string VectorsSchemaVersion = "2";

    private readonly string _rawPath;
    private readonly string _databasePath;
    private readonly string _vectorsPath;
    private readonly string? _embeddingModel;
    private readonly Lock _gate = new();
    private SqliteConnection _connection;
    private SqliteCommand? _ftsSearchCommand;
    private SqliteParameter? _ftsMatchParam;

    // In-memory dialogue document-frequency table lazily built from raw_fts.dialogue and incrementally updated on writes.
    private bool _dialogueDfLoaded;
    private int _dialogueTotalChunks;
    private readonly Dictionary<string, int> _dialogueDf = new(StringComparer.Ordinal);
    private readonly HashSet<string> _termScratch = new(StringComparer.Ordinal);
    private readonly Dictionary<long, double> _fusedScratch = new();
    private readonly System.Text.StringBuilder _loadSqlScratch = new(1024);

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
        {
            DisposePreparedCommandsLocked();
            _connection.Dispose();
        }
    }

    private void DisposePreparedCommandsLocked()
    {
        _ftsSearchCommand?.Dispose();
        _ftsSearchCommand = null;
        _ftsMatchParam = null;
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
                    RemoveSessionAndUpdateCachesLocked(id);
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
                RemoveSessionAndUpdateCachesLocked(id);
                return null;
            }

            var bytes = TextFile.ReadSharedBytes(path);
            var hash = ContentHash.Of(bytes);
            if (_connection.ExecuteScalar<string?>("SELECT hash FROM raw_sessions WHERE id = @id", new { id }) == hash)
                return id;
            if (TextFile.Decode(bytes) is not { } decoded)
            {
                RemoveSessionAndUpdateCachesLocked(id);
                return null;
            }

            var data = read(decoded.Text);
            var oldDialogues = _dialogueDfLoaded ? ReadIndexedDialoguesLocked(id) : null;
            var newDialogues = _dialogueDfLoaded ? new List<string>(data.Chunks.Count) : null;
            var insertedChunks = _searchCache.ChunkMetaLoaded
                ? new List<(long ChunkId, int Ordinal, int? LineFrom, int? LineTo)>(data.Chunks.Count)
                : null;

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
                var ftsDialogue = chunk.DialogueFtsText ?? TranscriptChunker.StripStandardRolePrefixes(pureDialogue);
                var ftsContext = contextPrefix is null ? "" : TranscriptChunker.StripStandardRolePrefixes(contextPrefix);
                var indexedDialogue = IndexText.ForIndex(ftsDialogue);
                newDialogues?.Add(indexedDialogue);
                insertedChunks?.Add((chunkId, i, chunk.LineFrom, chunk.LineTo));
                _connection.Execute(
                    "INSERT INTO raw_fts (rowid, header, context, dialogue, tools) VALUES (@chunkId, @header, @context, @dialogue, @tools)",
                    new
                    {
                        chunkId,
                        header = IndexText.ForIndex(chunkHeader ?? ""),
                        context = IndexText.ForIndex(ftsContext),
                        dialogue = indexedDialogue,
                        tools = IndexText.ForIndex(chunk.ToolText ?? ""),
                    },
                    transaction);
            }

            transaction.Commit();

            if (oldDialogues is not null)
                ApplyDialogueDfDeltaLocked(oldDialogues, delta: -1);
            if (newDialogues is not null)
                ApplyDialogueDfDeltaLocked(newDialogues, delta: +1);
            SyncSessionInSearchCacheLocked(id, insertedChunks ?? []);
            return id;
        }
    }

    private void RemoveSessionAndUpdateCachesLocked(string id)
    {
        var oldDialogues = _dialogueDfLoaded ? ReadIndexedDialoguesLocked(id) : null;
        Remove(id, null);
        if (oldDialogues is not null)
            ApplyDialogueDfDeltaLocked(oldDialogues, delta: -1);
        if (_searchCache.ChunkMetaLoaded)
            _searchCache.RemoveChunkMetaSource(id);
        if (_searchCache.VectorsLoaded)
            _searchCache.RemoveVectorSource(id);
    }

    private void Remove(string id, SqliteTransaction? transaction)
    {
        _connection.Execute("DELETE FROM raw_fts WHERE rowid IN (SELECT id FROM chunks WHERE source = @id)", new { id }, transaction);
        _connection.Execute("DELETE FROM raw_exchanges WHERE source = @id", new { id }, transaction);
        _connection.Execute("DELETE FROM chunks WHERE source = @id", new { id }, transaction);
        _connection.Execute("DELETE FROM raw_sessions WHERE id = @id", new { id }, transaction);
    }

    private List<string> ReadIndexedDialoguesLocked(string source)
    {
        var list = new List<string>();
        using var reader = _connection.ExecuteReader(
            "SELECT f.dialogue FROM raw_fts f JOIN chunks c ON c.id = f.rowid WHERE c.source = @source",
            new { source });
        while (reader.Read())
            list.Add(reader.GetString(0));
        return list;
    }

    private void EnsureDialogueDfLoadedLocked()
    {
        if (_dialogueDfLoaded)
            return;

        _dialogueDf.Clear();
        _dialogueTotalChunks = 0;
        using var reader = _connection.ExecuteReader("SELECT dialogue FROM raw_fts");
        while (reader.Read())
        {
            _dialogueTotalChunks++;
            IndexText.CollectDistinctIndexedTerms(reader.GetString(0), _termScratch);
            foreach (var term in _termScratch)
                _dialogueDf[term] = _dialogueDf.GetValueOrDefault(term) + 1;
        }
        _dialogueDfLoaded = true;
    }

    private void ApplyDialogueDfDeltaLocked(IReadOnlyList<string> indexedDialogues, int delta)
    {
        for (var i = 0; i < indexedDialogues.Count; i++)
        {
            _dialogueTotalChunks += delta;
            IndexText.CollectDistinctIndexedTerms(indexedDialogues[i], _termScratch);
            foreach (var term in _termScratch)
            {
                var next = _dialogueDf.GetValueOrDefault(term) + delta;
                if (next <= 0)
                    _dialogueDf.Remove(term);
                else
                    _dialogueDf[term] = next;
            }
        }
    }

    private void InvalidateAllCachesLocked()
    {
        DisposePreparedCommandsLocked();
        _searchCache.InvalidateAll();
        _dialogueDfLoaded = false;
        _dialogueTotalChunks = 0;
        _dialogueDf.Clear();
    }

    /// <summary>
    /// Texts still waiting for a vector, ordered by hash with an optional monotonic cursor (<paramref name="afterHash"/>)
    /// so full backfill runs in O(N) instead of rescanning already-embedded prefixes on every batch.
    /// </summary>
    internal IReadOnlyList<(string Hash, string Text)> PendingEmbeds(int limit, string? afterHash = null)
    {
        lock (_gate)
        {
            var list = new List<(string Hash, string Text)>();
            var sql = string.IsNullOrEmpty(afterHash)
                ? """
                  SELECT c.embed_hash, min(c.embed)
                  FROM chunks c
                  WHERE NOT EXISTS (SELECT 1 FROM vec.vectors v WHERE v.hash = c.embed_hash)
                  GROUP BY c.embed_hash
                  ORDER BY c.embed_hash ASC
                  LIMIT @limit
                  """
                : """
                  SELECT c.embed_hash, min(c.embed)
                  FROM chunks c
                  WHERE c.embed_hash > @afterHash
                    AND NOT EXISTS (SELECT 1 FROM vec.vectors v WHERE v.hash = c.embed_hash)
                  GROUP BY c.embed_hash
                  ORDER BY c.embed_hash ASC
                  LIMIT @limit
                  """;
            using var reader = _connection.ExecuteReader(sql, new { limit, afterHash });
            while (reader.Read())
                list.Add((reader.GetString(0), reader.GetString(1)));
            return list;
        }
    }

    private void StoreVectors(IReadOnlyList<(string Hash, float[] Vector)> vectors)
    {
        var unitVectors = new List<(string Hash, float[] UnitVector)>(vectors.Count);
        for (var i = 0; i < vectors.Count; i++)
            unitVectors.Add((vectors[i].Hash, NormalizeUnit(vectors[i].Vector)));

        lock (_gate)
        {
            // Vectors of another length come from a reconfigured model and cannot be compared with the stored ones.
            var dimensions = unitVectors[0].UnitVector.Length.ToString(CultureInfo.InvariantCulture);
            if (VecMeta("embedding_dimensions") != dimensions)
            {
                _connection.Execute("DELETE FROM vec.vectors");
                SetVecMeta("embedding_dimensions", dimensions);
                _searchCache.InvalidateVectors();
            }

            using var transaction = _connection.BeginTransaction();
            foreach (var (hash, unitVector) in unitVectors)
                _connection.Execute("INSERT OR REPLACE INTO vec.vectors (hash, vector) VALUES (@hash, @blob)",
                    new { hash, blob = MemoryMarshal.AsBytes(unitVector.AsSpan()).ToArray() }, transaction);
            transaction.Commit();

            UpsertStoredVectorsInCacheLocked(unitVectors);
        }
    }

    /// <summary>
    /// Embeds every chunk still without a vector, a batch at a time using a monotonic hash cursor. Stops at the first
    /// batch the model does not answer, so search keeps working with the vectors already there.
    /// </summary>
    public async Task FillVectorsAsync(Func<IReadOnlyList<string>, CancellationToken, Task<float[][]?>> embed, CancellationToken cancellationToken, int batch = 32)
    {
        string? afterHash = null;
        while (true)
        {
            var pending = PendingEmbeds(batch, afterHash);
            if (pending.Count == 0)
            {
                if (afterHash is null)
                    return;
                // Re-check once from the start in case concurrent indexing added a smaller hash while backfilling.
                afterHash = null;
                pending = PendingEmbeds(batch, null);
                if (pending.Count == 0)
                    return;
            }

            if (await embed(pending.Select(item => item.Text).ToList(), cancellationToken) is not { } vectors || vectors.Length != pending.Count
                || vectors.Any(vector => vector.Length == 0 || vector.Length != vectors[0].Length))
                return;
            StoreVectors(pending.Select((item, i) => (item.Hash, vectors[i])).ToList());
            afterHash = pending[^1].Hash;
        }
    }

    private IReadOnlyList<ChunkHit> LoadRankedChunksLocked(Dictionary<long, double> fused)
    {
        if (fused.Count == 0)
            return [];
        EnsureChunkMetaLoadedLocked();

        _loadSqlScratch.Clear();
        _loadSqlScratch.Append("SELECT id, text, tool_text, ts_from, ts_to, context_prefix FROM chunks WHERE id IN (");
        var first = true;
        foreach (var id in fused.Keys)
        {
            if (!first)
                _loadSqlScratch.Append(',');
            first = false;
            _loadSqlScratch.Append(CultureInfo.InvariantCulture, $"{id}");
        }
        _loadSqlScratch.Append(')');

        var hits = new List<ChunkHit>(fused.Count);
        using var command = _connection.CreateCommand();
        command.CommandText = _loadSqlScratch.ToString();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var chunkId = reader.GetInt64(0);
            if (!_searchCache.TryGetChunkMeta(chunkId, out var meta))
                continue;
            hits.Add(new ChunkHit(
                _searchCache.SourceOf(meta.SourceId),
                meta.Ordinal,
                reader.GetString(1),
                meta.LineFrom,
                meta.LineTo,
                fused[chunkId],
                SessionHits: null,
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5)));
        }

        // Ties break by source and position, not by row id, so a rebuilt index answers in the same order.
        hits.Sort(static (a, b) =>
        {
            var rrfCmp = b.Rrf.CompareTo(a.Rrf);
            if (rrfCmp != 0)
                return rrfCmp;
            var srcCmp = string.CompareOrdinal(a.Source, b.Source);
            return srcCmp != 0 ? srcCmp : a.Ordinal.CompareTo(b.Ordinal);
        });
        return hits;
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
            _searchCache.InvalidateVectors();
        }
    }

    private void RecoverCorruptDatabaseLocked()
    {
        InvalidateAllCachesLocked();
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
        InvalidateAllCachesLocked();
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
