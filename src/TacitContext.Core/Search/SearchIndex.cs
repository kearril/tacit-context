using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Dapper;
using Microsoft.Data.Sqlite;
using TacitContext.Core.Configuration;
using TacitContext.Core.Documents;
using TacitContext.Core.Index;
using TacitContext.Core.Injection;

namespace TacitContext.Core.Search;

internal static class Layers
{
    public const string Page = "page";
    public const string Raw = "raw";
}

/// <summary>What the index knows of a page without reading it.</summary>
internal sealed record PageSummary(string Slug, string Title, string Summary, DateOnly? Updated);

/// <summary>
/// A chunk found by a search. <see cref="Source"/> is a page slug or a transcript id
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
    string? TsTo = null);

internal sealed record PageLink(string From, string To);

/// <summary>
/// The derived index of pages and transcripts at cache/index.db: chunks with independent layer FTS5 tables
/// (pages_fts and raw_fts with column-weighted BM25 and CJK bigrams), vectors cached by the hash of the contextual
/// text they embed, outgoing page wikilinks, raw_sessions metadata with deterministic SHA-256 short-id hashes, and
/// raw_exchanges turn metadata. It can be deleted at any time and is rebuilt from context/ and raw/.
/// Raw queries live in <c>SearchIndex.Raw.cs</c>; short-id resolution and outline caches live in <c>SearchIndex.Handles.cs</c>.
/// </summary>
internal sealed partial class SearchIndex : IDisposable
{
    internal const string SchemaVersion = "2";
    private const int RrfK = 60;
    private const string PagesBm25 = "bm25(pages_fts, 2.0, 1.0)";

    private readonly string _contextPath;
    private readonly string _rawPath;
    private readonly string _databasePath;
    private readonly string? _embeddingModel;
    private readonly Lock _gate = new();
    private SqliteConnection _connection;

    public SearchIndex(string databasePath, string contextPath, string rawPath, string? embeddingModel)
    {
        _databasePath = databasePath;
        _contextPath = contextPath;
        _rawPath = rawPath;
        _embeddingModel = embeddingModel;
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        _connection = OpenCurrent();
        try
        {
            // Vectors of another model are not comparable to the query's. With no model configured they are kept for its return.
            if (embeddingModel is not null && Meta("embedding_model") != embeddingModel)
            {
                _connection.Execute("DELETE FROM vectors");
                SetMeta("embedding_model", embeddingModel);
            }
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        lock (_gate)
            _connection.Dispose();
    }

    /// <summary>Brings every page and transcript up to date and drops what is gone from disk. Rebuilds on corruption.</summary>
    public void SyncAll()
    {
        try
        {
            SyncLayer(Layers.Page);
            SyncLayer(Layers.Raw);
        }
        catch (SqliteException e) when (IsCorrupt(e))
        {
            lock (_gate)
                ResetDatabaseLocked();
            SyncLayer(Layers.Page);
            SyncLayer(Layers.Raw);
        }
    }

    /// <summary>
    /// Deletes and recreates cache/index.db from context/ and raw/, clearing stored vectors so both corruption and an
    /// embedding dimension change recover cleanly. Returns how many pages and transcripts are indexed.
    /// </summary>
    public (int Pages, int Transcripts) Rebuild()
    {
        lock (_gate)
            ResetDatabaseLocked();
        SyncAll();
        lock (_gate)
            return (
                _connection.ExecuteScalar<int>("SELECT count(*) FROM sources WHERE layer = @layer", new { layer = Layers.Page }),
                _connection.ExecuteScalar<int>("SELECT count(*) FROM sources WHERE layer = @layer", new { layer = Layers.Raw }));
    }

    /// <summary>Brings one layer (<see cref="Layers"/>) up to date and drops its sources that are gone from disk.</summary>
    public void SyncLayer(string layer)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pages = Path.Combine(_contextPath, "pages");
        if (layer == Layers.Page && Directory.Exists(pages))
            foreach (var file in Directory.EnumerateFiles(pages, "*.md"))
                if (SyncPage(Path.GetFileNameWithoutExtension(file)) is { } id)
                    seen.Add(id);
        if (layer == Layers.Raw && Directory.Exists(_rawPath))
            foreach (var file in Directory.EnumerateFiles(_rawPath, "*.jsonl", SearchOption.AllDirectories))
                if (SyncTranscript(Path.GetRelativePath(_rawPath, file)) is { } id)
                    seen.Add(id);

        lock (_gate)
        {
            // A source written while this scan ran is not in seen but is on disk: keep it.
            foreach (var id in _connection.Query<string>("SELECT id FROM sources WHERE layer = @layer", new { layer }).Where(id => !seen.Contains(id)).ToList())
                if (!File.Exists(PathOf(id, layer)))
                    Remove(id, layer, null);
        }
    }

    /// <summary>Indexes pages/&lt;slug&gt;.md again if it changed, or drops it when it is gone. Returns the id when indexed.</summary>
    public string? SyncPage(string slug)
    {
        if (!Markdown.IsSlug(slug))
            return null;
        return Sync(slug, Layers.Page, text =>
        {
            var page = PageText.Parse(text);
            var title = page.Title ?? slug;
            var summary = page.Summary ?? "";
            var header = summary.Length > 0 ? $"{title}\n{summary}" : title;
            return (
                new SourceFields(title, summary, page.Updated?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), header, header, null),
                Chunker.Page(text),
                page.Links.Select(target => new PageLink(slug, target)).ToList(),
                []);
        });
    }

    private string PathOf(string id, string layer) =>
        layer == Layers.Page ? Path.Combine(_contextPath, "pages", id + ".md") : Path.Combine(_rawPath, id + ".jsonl");

    private sealed record SourceFields(
        string Title,
        string Summary,
        string? Updated,
        string? FirstChunkPrefix,
        string? LaterChunkPrefix,
        RawSessionRow? RawSession);

    private string? Sync(
        string id,
        string layer,
        Func<string, (SourceFields Source, List<Chunk> Chunks, List<PageLink> Links, List<RawExchange> Exchanges)> read)
    {
        var path = PathOf(id, layer);
        lock (_gate)
        {
            if (!File.Exists(path))
            {
                Remove(id, layer, null);
                return null;
            }

            var bytes = TextFile.ReadSharedBytes(path);
            var hash = ContentHash.Of(bytes);
            if (_connection.ExecuteScalar<string?>("SELECT hash FROM sources WHERE id = @id", new { id }) == hash)
                return id;
            if (TextFile.Decode(bytes) is not { } decoded)
            {
                Remove(id, layer, null);
                return null;
            }

            var (source, chunks, links, exchanges) = read(decoded.Text);
            using var transaction = _connection.BeginTransaction();
            Remove(id, layer, transaction);
            _connection.Execute(
                "INSERT INTO sources (id, layer, hash, title, summary, updated) VALUES (@id, @layer, @hash, @Title, @Summary, @Updated)",
                new { id, layer, hash, source.Title, source.Summary, source.Updated },
                transaction);
            if (source.RawSession is { } rawSession)
            {
                _connection.Execute(
                    """
                    INSERT INTO raw_sessions (id, id_hash, machine, client, cwd, title, started, ended, entries)
                    VALUES (@Id, @IdHash, @Machine, @Client, @Cwd, @Title, @Started, @Ended, @Entries)
                    """,
                    rawSession,
                    transaction);
                foreach (var exchange in exchanges)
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
            }

            for (var i = 0; i < chunks.Count; i++)
            {
                var chunk = chunks[i];
                var chunkHeader = i == 0 ? source.FirstChunkPrefix : source.LaterChunkPrefix;
                var embedBody = chunk.EmbedText ?? chunk.Text;
                var embed = chunkHeader is { Length: > 0 } prefix ? prefix + "\n" + embedBody : embedBody;
                var chunkId = _connection.ExecuteScalar<long>(
                    """
                    INSERT INTO chunks (source, ordinal, text, embed, embed_hash, line_from, line_to, tool_text, ts_from, ts_to)
                    VALUES (@id, @i, @text, @embed, @embedHash, @from, @to, @toolText, @tsFrom, @tsTo)
                    RETURNING id
                    """,
                    new
                    {
                        id,
                        i,
                        text = chunk.Text,
                        embed,
                        embedHash = ContentHash.Of(embed),
                        from = chunk.LineFrom,
                        to = chunk.LineTo,
                        toolText = chunk.ToolText,
                        tsFrom = chunk.TsFrom,
                        tsTo = chunk.TsTo,
                    },
                    transaction);
                if (layer == Layers.Page)
                {
                    _connection.Execute(
                        "INSERT INTO pages_fts (rowid, header, body) VALUES (@chunkId, @header, @body)",
                        new
                        {
                            chunkId,
                            header = IndexText.ForIndex(chunkHeader ?? ""),
                            body = IndexText.ForIndex(chunk.Text),
                        },
                        transaction);
                }
                else
                {
                    _connection.Execute(
                        "INSERT INTO raw_fts (rowid, header, dialogue, tools) VALUES (@chunkId, @header, @dialogue, @tools)",
                        new
                        {
                            chunkId,
                            header = IndexText.ForIndex(chunkHeader ?? ""),
                            dialogue = IndexText.ForIndex(embedBody),
                            tools = IndexText.ForIndex(chunk.ToolText ?? ""),
                        },
                        transaction);
                }
            }

            foreach (var link in links.Distinct())
                _connection.Execute("INSERT OR IGNORE INTO links (source, target) VALUES (@From, @To)", link, transaction);
            transaction.Commit();
            return id;
        }
    }

    private void Remove(string id, string layer, SqliteTransaction? transaction)
    {
        if (layer == Layers.Page)
        {
            _connection.Execute("DELETE FROM pages_fts WHERE rowid IN (SELECT id FROM chunks WHERE source = @id)", new { id }, transaction);
            _connection.Execute("DELETE FROM links WHERE source = @id", new { id }, transaction);
        }
        else
        {
            _connection.Execute("DELETE FROM raw_fts WHERE rowid IN (SELECT id FROM chunks WHERE source = @id)", new { id }, transaction);
            _connection.Execute("DELETE FROM raw_exchanges WHERE source = @id", new { id }, transaction);
            _connection.Execute("DELETE FROM raw_sessions WHERE id = @id", new { id }, transaction);
        }

        _connection.Execute("DELETE FROM chunks WHERE source = @id", new { id }, transaction);
        _connection.Execute("DELETE FROM sources WHERE id = @id", new { id }, transaction);
    }

    /// <summary>Texts still waiting for a vector, by the hash they are stored under.</summary>
    internal IReadOnlyList<(string Hash, string Text)> PendingEmbeds(int limit)
    {
        lock (_gate)
        {
            var list = new List<(string Hash, string Text)>();
            using var reader = _connection.ExecuteReader(
                "SELECT embed_hash, min(embed) FROM chunks WHERE embed_hash NOT IN (SELECT hash FROM vectors) GROUP BY embed_hash LIMIT @limit",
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
            if (Meta("embedding_dimensions") != dimensions)
            {
                _connection.Execute("DELETE FROM vectors");
                SetMeta("embedding_dimensions", dimensions);
            }

            using var transaction = _connection.BeginTransaction();
            foreach (var (hash, vector) in vectors)
                _connection.Execute("INSERT OR REPLACE INTO vectors (hash, vector) VALUES (@hash, @blob)",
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

    /// <summary>
    /// Full-text and vector search over pages, fused by reciprocal rank (k = 60): each side gives its top
    /// <paramref name="candidates"/>. With no query vector, full-text order alone.
    /// </summary>
    public IReadOnlyList<ChunkHit> SearchPages(string query, float[]? vector, int candidates = 30)
    {
        lock (_gate)
        {
            var fused = new Dictionary<long, double>();
            if (IndexText.ForQuery(query) is { } match)
            {
                var sql = $"""
                    SELECT c.id
                    FROM pages_fts f
                    JOIN chunks c ON c.id = f.rowid
                    WHERE pages_fts MATCH @match
                    ORDER BY {PagesBm25}, c.source, c.ordinal
                    LIMIT @candidates
                    """;
                var rank = 0;
                foreach (var id in _connection.Query<long>(sql, new { match, candidates }))
                    fused[id] = fused.GetValueOrDefault(id) + 1.0 / (RrfK + ++rank);
            }

            if (vector is not null)
            {
                var rank = 0;
                foreach (var id in NearestPages(vector, candidates))
                    fused[id] = fused.GetValueOrDefault(id) + 1.0 / (RrfK + ++rank);
            }

            return LoadRankedChunksLocked(fused);
        }
    }

    private IReadOnlyList<ChunkHit> LoadRankedChunksLocked(Dictionary<long, double> fused)
    {
        if (fused.Count == 0)
            return [];
        var hits = new List<ChunkHit>(fused.Count);
        using var reader = _connection.ExecuteReader(
            "SELECT id, source, ordinal, text, line_from, line_to, tool_text, ts_from, ts_to FROM chunks WHERE id IN @ids",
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
                reader.IsDBNull(8) ? null : reader.GetString(8)));
        }

        // Ties break by source and position, not by row id, so a rebuilt index answers in the same order.
        return hits
            .OrderByDescending(hit => hit.Rrf)
            .ThenBy(hit => hit.Source, StringComparer.Ordinal)
            .ThenBy(hit => hit.Ordinal)
            .ToList();
    }

    private IEnumerable<long> NearestPages(float[] query, int count) =>
        ReadNearestLocked(
            "SELECT c.id, c.source, c.ordinal, v.vector FROM chunks c JOIN sources s ON s.id = c.source JOIN vectors v ON v.hash = c.embed_hash WHERE s.layer = @layer",
            new { layer = Layers.Page }, query, count);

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

    /// <summary>Live chunk counts and how many of them have a stored vector (excluding orphan vectors).</summary>
    public (int EmbeddedChunks, int TotalChunks) ChunkStats()
    {
        lock (_gate)
        {
            var total = _connection.ExecuteScalar<int>("SELECT count(*) FROM chunks");
            var embedded = _connection.ExecuteScalar<int>(
                "SELECT count(*) FROM chunks c WHERE EXISTS (SELECT 1 FROM vectors v WHERE v.hash = c.embed_hash)");
            return (embedded, total);
        }
    }

    /// <summary>The length of the stored vectors, or null before any is stored.</summary>
    public int? Dimensions
    {
        get
        {
            lock (_gate)
                return Meta("embedding_dimensions") is { } value ? int.Parse(value, CultureInfo.InvariantCulture) : null;
        }
    }

    /// <summary>The indexed pages among <paramref name="slugs"/>, in no particular order.</summary>
    public IReadOnlyList<PageSummary> Pages(IReadOnlyCollection<string> slugs)
    {
        if (slugs.Count == 0)
            return [];
        lock (_gate)
        {
            var list = new List<PageSummary>();
            using var reader = _connection.ExecuteReader(
                "SELECT id, title, summary, updated FROM sources WHERE layer = @layer AND id IN @slugs",
                new { layer = Layers.Page, slugs = slugs.ToArray() });
            while (reader.Read())
            {
                list.Add(new PageSummary(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.IsDBNull(3) ? null : DateOnly.ParseExact(reader.GetString(3), "yyyy-MM-dd", CultureInfo.InvariantCulture)));
            }

            return list;
        }
    }

    /// <summary>Outgoing wikilinks of the given pages, in appearance order.</summary>
    public IReadOnlyList<PageLink> Links(IReadOnlyCollection<string> pages)
    {
        if (pages.Count == 0)
            return [];
        lock (_gate)
        {
            var list = new List<PageLink>();
            using var reader = _connection.ExecuteReader(
                "SELECT source, target FROM links WHERE source IN @pages ORDER BY rowid",
                new { pages = pages.ToArray() });
            while (reader.Read())
                list.Add(new PageLink(reader.GetString(0), reader.GetString(1)));
            return list;
        }
    }

    private string? Meta(string key) => _connection.ExecuteScalar<string?>("SELECT value FROM meta WHERE key = @key", new { key });

    private void SetMeta(string key, string value) =>
        _connection.Execute("INSERT INTO meta (key, value) VALUES (@key, @value) ON CONFLICT (key) DO UPDATE SET value = excluded.value", new { key, value });

    private static bool IsCorrupt(SqliteException exception) => exception.SqliteErrorCode is 11 or 26;

    private void ResetDatabaseLocked()
    {
        _connection.Dispose();
        _connection = CreateFresh();
        if (_embeddingModel is not null)
            SetMeta("embedding_model", _embeddingModel);
    }

    private SqliteConnection OpenCurrent()
    {
        SqliteConnection? existing = null;
        try
        {
            existing = Connect();
            var hasMeta = existing.ExecuteScalar<long>("SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = 'meta'") > 0;
            if (hasMeta
                && existing.ExecuteScalar<string?>("SELECT value FROM meta WHERE key = 'schema'") == SchemaVersion
                && existing.ExecuteScalar<string?>("PRAGMA quick_check") == "ok")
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
        return CreateFresh();
    }

    private SqliteConnection CreateFresh()
    {
        foreach (var suffix in (string[])["", "-wal", "-shm", "-journal"])
            File.Delete(_databasePath + suffix);
        var fresh = Connect();
        try
        {
            fresh.Execute($"""
                CREATE TABLE meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                CREATE TABLE sources (id TEXT PRIMARY KEY, layer TEXT NOT NULL, hash TEXT NOT NULL, title TEXT NOT NULL, summary TEXT NOT NULL, updated TEXT);
                CREATE TABLE raw_sessions (id TEXT PRIMARY KEY, id_hash TEXT NOT NULL, machine TEXT NOT NULL, client TEXT NOT NULL, cwd TEXT NOT NULL, title TEXT NOT NULL, started TEXT NOT NULL, ended TEXT NOT NULL, entries INTEGER NOT NULL);
                CREATE INDEX raw_sessions_id_hash ON raw_sessions (id_hash);
                CREATE INDEX raw_sessions_ended ON raw_sessions (ended DESC);
                CREATE INDEX raw_sessions_scope ON raw_sessions (machine, client, ended DESC);
                CREATE TABLE raw_exchanges (source TEXT NOT NULL, turn INTEGER NOT NULL, line_from INTEGER NOT NULL, line_to INTEGER NOT NULL, ts TEXT NOT NULL, user_preview TEXT, assistant_preview TEXT, assistant_chars INTEGER NOT NULL, tool_count INTEGER NOT NULL, PRIMARY KEY (source, turn));
                CREATE TABLE chunks (id INTEGER PRIMARY KEY, source TEXT NOT NULL, ordinal INTEGER NOT NULL, text TEXT NOT NULL, embed TEXT NOT NULL, embed_hash TEXT NOT NULL, line_from INTEGER, line_to INTEGER, tool_text TEXT, ts_from TEXT, ts_to TEXT);
                CREATE INDEX chunks_source ON chunks (source);
                CREATE INDEX chunks_embed ON chunks (embed_hash);
                CREATE VIRTUAL TABLE pages_fts USING fts5 (header, body, tokenize = 'unicode61');
                CREATE VIRTUAL TABLE raw_fts USING fts5 (header, dialogue, tools, tokenize = 'unicode61');
                CREATE TABLE vectors (hash TEXT PRIMARY KEY, vector BLOB NOT NULL);
                CREATE TABLE links (source TEXT NOT NULL, target TEXT NOT NULL, PRIMARY KEY (source, target));
                INSERT INTO meta (key, value) VALUES ('schema', '{SchemaVersion}');
                """);
            return fresh;
        }
        catch
        {
            fresh.Dispose();
            throw;
        }
    }

    private SqliteConnection Connect()
    {
        // No pooling: a pooled handle would keep the file open after Dispose and block deleting it.
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _databasePath, Pooling = false }.ToString());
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
}
