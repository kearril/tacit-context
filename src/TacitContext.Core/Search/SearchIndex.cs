using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;
using TacitContext.Core.Configuration;
using TacitContext.Core.Documents;
using TacitContext.Core.Index;
using TacitContext.Core.Injection;
using TacitContext.Core.Service;
using TacitContext.Core.Transcripts;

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

/// <summary>SQL pre-filter parameters applied to raw_sessions before full-text or vector recall.</summary>
internal sealed record RawFilter(
    string? Machine = null,
    string? Client = null,
    string? Cwd = null,
    string? SinceUtc = null,
    string? UntilExclusiveUtc = null);

/// <summary>Metadata stored in raw_sessions for one captured transcript; empty strings denote absent values in SQLite.</summary>
internal sealed record RawSessionRow(
    string Id,
    string IdHash,
    string Machine,
    string Client,
    string Cwd,
    string Title,
    string Started,
    string Ended,
    int Entries);

internal sealed record RawIdCandidate(string CanonicalId, string ShortId, string? Date, string? Title);

internal enum RawIdResolutionKind
{
    Found,
    NotFound,
    Ambiguous,
    Invalid,
}

internal sealed record RawIdResolution(
    RawIdResolutionKind Kind,
    string? CanonicalId = null,
    IReadOnlyList<RawIdCandidate>? Candidates = null);

/// <summary>
/// The derived index of pages and transcripts at cache/index.db: chunks with independent layer FTS5 tables
/// (pages_fts and raw_fts with column-weighted BM25 and CJK bigrams), vectors cached by the hash of the contextual
/// text they embed, outgoing page wikilinks, raw_sessions metadata with deterministic SHA-256 short-id hashes, and
/// raw_exchanges turn metadata. It can be deleted at any time and is rebuilt from context/ and raw/.
/// </summary>
internal sealed class SearchIndex : IDisposable
{
    internal const string SchemaVersion = "2";
    internal const int DefaultShortIdLength = 8;
    internal const int MinShortIdPrefixLength = 6;
    internal const int DefaultRawChannelCandidates = 80;
    internal const int DefaultRawMaxPerSessionPerChannel = 3;
    private const int RrfK = 60;
    // Steeper RRF smoothing for raw's 80-candidate channels so deep dual-channel tail noise (rank 35-80) cannot outrank a top single-channel semantic hit.
    private const int RawRrfK = 15;
    private const string PagesBm25 = "bm25(pages_fts, 2.0, 1.0)";
    private const string RawBm25 = "bm25(raw_fts, 0.35, 1.0, 0.55)";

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
                    Remove(id, null);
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

    /// <summary>Indexes a transcript by its path under raw/ again if it changed, or drops it when it is gone.</summary>
    public string? SyncTranscript(string relativePath)
    {
        var relative = relativePath.Replace('\\', '/');
        if (relative.StartsWith(".git/", StringComparison.Ordinal) || !relative.EndsWith(".jsonl", StringComparison.Ordinal) || relative.Count(c => c == '/') != 3)
            return null;
        var id = relative[..^".jsonl".Length];
        var parts = id.Split('/');
        return Sync(id, Layers.Raw, text =>
        {
            var lines = text.Split('\n');
            var row = ParseRawSession(id, parts[0], parts[1], lines);
            var project = TranscriptFiles.ProjectName(row.Cwd.Length > 0 ? row.Cwd : null);
            var firstChunkHeader = RawEmbedPrefix(row.Title, project);
            var chunked = Chunker.TranscriptWithExchanges(lines);
            return (
                new SourceFields(row.Title, "", null, firstChunkHeader, project, row),
                chunked.Chunks,
                [],
                chunked.Exchanges);
        });
    }

    private static RawSessionRow ParseRawSession(string id, string machine, string client, string[] lines)
    {
        string? started = null;
        string? ended = null;
        string? metaTitle = null;
        string? firstUser = null;
        string? cwd = null;
        var entries = 0;

        foreach (var rawLine in lines)
        {
            if (rawLine.Length == 0)
                continue;
            entries++;
            try
            {
                using var document = JsonDocument.Parse(rawLine);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    continue;
                var role = StringOf(root, "role");
                var normalizedTs = TranscriptCollector.NormalizeTimestamp(StringOf(root, "ts"));
                started ??= normalizedTs;

                if (role == "meta")
                {
                    if (metaTitle is null && NonBlank(StringOf(root, "title")) is { } t)
                        metaTitle = TranscriptFiles.Cut(t);
                    if (cwd is null && NonBlank(StringOf(root, "cwd")) is { } c)
                        cwd = c.Replace('\\', '/').Trim();
                    continue;
                }

                if (normalizedTs is not null)
                    ended = normalizedTs;
                if (metaTitle is null && firstUser is null && role == "user" && NonBlank(StringOf(root, "text")) is { } words)
                    firstUser = TranscriptFiles.Cut(words);
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException)
            {
                // Keep counting non-empty lines so entries matches 1-based #L line numbers.
            }
        }

        var finalStarted = started ?? "";
        var finalEnded = ended ?? finalStarted;
        return new RawSessionRow(id, ContentHash.Of(id), machine, client, cwd ?? "", metaTitle ?? firstUser ?? "", finalStarted, finalEnded, entries);
    }

    private static string? NonBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? StringOf(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            return null;
        try
        {
            return value.GetString();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static string? RawEmbedPrefix(string title, string? project)
    {
        if (title.Length > 0 && project is { Length: > 0 } && !title.Contains(project, StringComparison.OrdinalIgnoreCase))
            return $"{title} ({project})";
        return title.Length > 0 ? title : project;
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
                Remove(id, null);
                return null;
            }

            var bytes = TextFile.ReadSharedBytes(path);
            var hash = ContentHash.Of(bytes);
            if (_connection.ExecuteScalar<string?>("SELECT hash FROM sources WHERE id = @id", new { id }) == hash)
                return id;
            if (TextFile.Decode(bytes) is not { } decoded)
            {
                Remove(id, null);
                return null;
            }

            var (source, chunks, links, exchanges) = read(decoded.Text);
            using var transaction = _connection.BeginTransaction();
            Remove(id, transaction);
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

    private void Remove(string id, SqliteTransaction? transaction)
    {
        _connection.Execute("DELETE FROM pages_fts WHERE rowid IN (SELECT id FROM chunks WHERE source = @id)", new { id }, transaction);
        _connection.Execute("DELETE FROM raw_fts WHERE rowid IN (SELECT id FROM chunks WHERE source = @id)", new { id }, transaction);
        _connection.Execute("DELETE FROM chunks WHERE source = @id", new { id }, transaction);
        _connection.Execute("DELETE FROM raw_exchanges WHERE source = @id", new { id }, transaction);
        _connection.Execute("DELETE FROM links WHERE source = @id", new { id }, transaction);
        _connection.Execute("DELETE FROM raw_sessions WHERE id = @id", new { id }, transaction);
        _connection.Execute("DELETE FROM sources WHERE id = @id", new { id }, transaction);
    }

    /// <summary>Whether <paramref name="bare"/> is a hex short-id prefix of length 6..64.</summary>
    public static bool IsShortHexPrefix(string bare)
    {
        if (bare.Length is < MinShortIdPrefixLength or > 64)
            return false;
        foreach (var c in bare)
        {
            if (!char.IsAsciiHexDigit(c))
                return false;
        }
        return true;
    }

    /// <summary>
    /// Resolves a raw transcript identifier: 4-segment canonical paths pass through without consulting the index,
    /// while hex prefixes of length >= 6 are matched against raw_sessions.id_hash.
    /// </summary>
    public RawIdResolution ResolveRawId(string input, TimeZoneInfo zone)
    {
        var bare = input.Trim();
        if (bare.StartsWith("raw:", StringComparison.Ordinal))
            bare = bare[4..];
        if (bare.Length == 0)
            return new RawIdResolution(RawIdResolutionKind.Invalid);

        if (bare.Contains('/', StringComparison.Ordinal))
            return ContextReads.IsSafeRawId(bare)
                ? new RawIdResolution(RawIdResolutionKind.Found, bare)
                : new RawIdResolution(RawIdResolutionKind.Invalid);

        if (!IsShortHexPrefix(bare))
            return new RawIdResolution(RawIdResolutionKind.Invalid);

        var prefix = bare.ToLowerInvariant();
        lock (_gate)
        {
            var matches = new List<(string Id, string IdHash, string Started, string Ended, string Title)>();
            using (var reader = _connection.ExecuteReader(
                "SELECT id, id_hash, started, ended, title FROM raw_sessions WHERE id_hash >= @lo AND id_hash <= @hi ORDER BY ended DESC, id ASC",
                new { lo = prefix, hi = prefix + "z" }))
            {
                while (reader.Read())
                {
                    matches.Add((
                        reader.GetString(0),
                        reader.GetString(1),
                        reader.GetString(2),
                        reader.GetString(3),
                        reader.GetString(4)));
                }
            }

            if (matches.Count == 0)
                return new RawIdResolution(RawIdResolutionKind.NotFound);
            if (matches.Count == 1)
                return new RawIdResolution(RawIdResolutionKind.Found, matches[0].Id);

            var hashes = matches.Select(m => m.IdHash).ToList();
            var candidates = matches
                .Select(m => new RawIdCandidate(
                    m.Id,
                    ShortestUniquePrefix(m.IdHash, hashes, DefaultShortIdLength),
                    RawTimeRange.FormatSessionDate(m.Started, m.Ended, zone),
                    m.Title.Length > 0 ? m.Title : null))
                .ToList();
            return new RawIdResolution(RawIdResolutionKind.Ambiguous, Candidates: candidates);
        }
    }

    public static string FormatAmbiguousIdMessage(string input, IReadOnlyList<RawIdCandidate> candidates)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"Ambiguous transcript prefix \"{input}\" matches {candidates.Count} sessions:\n");
        foreach (var candidate in candidates)
        {
            text.Append("  raw:").Append(candidate.ShortId);
            if (candidate.Date is { Length: > 0 } date)
                text.Append("  ").Append(date);
            if (candidate.Title is { Length: > 0 } title)
                text.Append("  ").Append(title);
            text.Append('\n');
        }
        text.Append("Use a longer prefix or the full canonical id.");
        return text.ToString();
    }

    /// <summary>Shortest unique lowercase hex prefix (>= 8 chars) for a single canonical transcript id.</summary>
    public string ShortIdOf(string canonicalId)
    {
        lock (_gate)
            return ShortIdOfLocked(canonicalId);
    }

    /// <summary>Shortest unique lowercase hex prefixes (>= 8 chars) for a batch of canonical transcript ids.</summary>
    public Dictionary<string, string> ShortIds(IReadOnlyCollection<string> canonicalIds)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (canonicalIds.Count == 0)
            return result;

        var unique = new List<(string Id, string Hash)>(canonicalIds.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in canonicalIds)
        {
            if (seen.Add(id))
                unique.Add((id, ContentHash.Of(id)));
        }

        lock (_gate)
        {
            if (unique.Count > 16)
            {
                // Single covering-index scan avoids N+1 SQLite round-trips when listing large transcript libraries.
                var allHashes = new List<string>();
                using (var reader = _connection.ExecuteReader("SELECT id_hash FROM raw_sessions ORDER BY id_hash"))
                {
                    while (reader.Read())
                        allHashes.Add(reader.GetString(0));
                }

                foreach (var (id, hash) in unique)
                    result[id] = ShortestUniquePrefixInSorted(hash, allHashes, DefaultShortIdLength);
                return result;
            }

            var buckets = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var (id, hash) in unique)
            {
                var p8 = hash[..DefaultShortIdLength];
                if (!buckets.TryGetValue(p8, out var peerHashes))
                {
                    peerHashes = QueryHashBucketLocked(p8);
                    buckets[p8] = peerHashes;
                }
                result[id] = ShortestUniquePrefix(hash, peerHashes, DefaultShortIdLength);
            }
            return result;
        }
    }

    private static string ShortestUniquePrefixInSorted(string hash, List<string> sortedHashes, int minLength)
    {
        if (sortedHashes.Count == 0)
            return hash[..Math.Min(hash.Length, minLength)];

        var idx = sortedHashes.BinarySearch(hash, StringComparer.Ordinal);
        var required = minLength;

        var left = idx >= 0 ? idx - 1 : (~idx) - 1;
        while (left >= 0 && string.Equals(sortedHashes[left], hash, StringComparison.Ordinal))
            left--;
        if (left >= 0)
            required = Math.Max(required, CommonPrefixLength(hash, sortedHashes[left]) + 1);

        var right = idx >= 0 ? idx + 1 : ~idx;
        while (right < sortedHashes.Count && string.Equals(sortedHashes[right], hash, StringComparison.Ordinal))
            right++;
        if (right < sortedHashes.Count)
            required = Math.Max(required, CommonPrefixLength(hash, sortedHashes[right]) + 1);

        return hash[..Math.Min(hash.Length, required)];
    }

    private static int CommonPrefixLength(string a, string b)
    {
        var max = Math.Min(a.Length, b.Length);
        var common = 0;
        while (common < max && a[common] == b[common])
            common++;
        return common;
    }

    private string ShortIdOfLocked(string canonicalId)
    {
        var hash = ContentHash.Of(canonicalId);
        var peerHashes = QueryHashBucketLocked(hash[..DefaultShortIdLength]);
        return ShortestUniquePrefix(hash, peerHashes, DefaultShortIdLength);
    }

    private List<string> QueryHashBucketLocked(string prefix8)
    {
        var list = new List<string>();
        using var reader = _connection.ExecuteReader(
            "SELECT id_hash FROM raw_sessions WHERE id_hash >= @lo AND id_hash <= @hi",
            new { lo = prefix8, hi = prefix8 + "z" });
        while (reader.Read())
            list.Add(reader.GetString(0));
        return list;
    }

    private static string ShortestUniquePrefix(string hash, IReadOnlyList<string> peers, int minLength)
    {
        var required = minLength;
        foreach (var other in peers)
        {
            if (string.Equals(other, hash, StringComparison.Ordinal))
                continue;
            var common = 0;
            var max = Math.Min(hash.Length, other.Length);
            while (common < max && hash[common] == other[common])
                common++;
            if (common + 1 > required)
                required = common + 1;
        }
        return hash[..Math.Min(hash.Length, required)];
    }

    /// <summary>
    /// Returns the cached outline from raw_sessions + raw_exchanges when the file content hash matches the indexed
    /// snapshot; otherwise returns null so the caller falls back to direct JSONL scanning.
    /// </summary>
    public RawOutline? TryGetRawOutline(string canonicalId, string contentHash)
    {
        lock (_gate)
        {
            var indexedHash = _connection.ExecuteScalar<string?>(
                "SELECT hash FROM sources WHERE id = @id AND layer = @layer",
                new { id = canonicalId, layer = Layers.Raw });
            if (!string.Equals(indexedHash, contentHash, StringComparison.Ordinal))
                return null;

            RawSessionRow? session = null;
            using (var reader = _connection.ExecuteReader(
                "SELECT id, id_hash, machine, client, cwd, title, started, ended, entries FROM raw_sessions WHERE id = @id",
                new { id = canonicalId }))
            {
                if (reader.Read())
                    session = ReadRawSessionRow(reader);
            }
            if (session is null)
                return null;

            var turns = new List<RawOutlineTurn>();
            using (var reader = _connection.ExecuteReader(
                """
                SELECT turn, line_from, line_to, ts, user_preview, assistant_preview, assistant_chars, tool_count
                FROM raw_exchanges
                WHERE source = @id
                ORDER BY turn ASC
                """,
                new { id = canonicalId }))
            {
                while (reader.Read())
                {
                    var ts = reader.GetString(3);
                    turns.Add(new RawOutlineTurn(
                        reader.GetInt32(0),
                        reader.GetInt32(1),
                        reader.GetInt32(2),
                        ts.Length > 0 ? ts : null,
                        reader.IsDBNull(4) ? null : reader.GetString(4),
                        reader.IsDBNull(5) ? null : reader.GetString(5),
                        reader.GetInt32(6),
                        reader.GetInt32(7)));
                }
            }

            return new RawOutline(
                canonicalId,
                session.Entries,
                turns.Count,
                session.Title.Length > 0 ? session.Title : null,
                session.Cwd.Length > 0 ? session.Cwd : null,
                turns,
                ShortIdOfLocked(canonicalId));
        }
    }

    /// <summary>
    /// Returns cached 1-based turn spans from raw_exchanges when the file content hash matches the indexed snapshot;
    /// otherwise returns null so the caller falls back to direct JSONL scanning.
    /// </summary>
    public IReadOnlyList<TurnSpan>? TryGetRawTurnBounds(string canonicalId, string contentHash)
    {
        lock (_gate)
        {
            var indexedHash = _connection.ExecuteScalar<string?>(
                "SELECT hash FROM sources WHERE id = @id AND layer = @layer",
                new { id = canonicalId, layer = Layers.Raw });
            if (!string.Equals(indexedHash, contentHash, StringComparison.Ordinal))
                return null;

            var spans = new List<TurnSpan>();
            using var reader = _connection.ExecuteReader(
                "SELECT line_from, line_to FROM raw_exchanges WHERE source = @id ORDER BY turn ASC",
                new { id = canonicalId });
            while (reader.Read())
                spans.Add(new TurnSpan(reader.GetInt32(0), reader.GetInt32(1)));
            return spans;
        }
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
    /// Full-text and vector search over one layer, fused by reciprocal rank (k = 60): each side gives its top
    /// <paramref name="candidates"/>. With no query vector (the embedding model is down), full-text order alone.
    /// </summary>
    public IReadOnlyList<ChunkHit> Search(string layer, string query, float[]? vector, int candidates = 30)
    {
        lock (_gate)
        {
            var fused = new Dictionary<long, double>();
            if (IndexText.ForQuery(query) is { } match)
            {
                var ftsTable = layer == Layers.Page ? "pages_fts" : "raw_fts";
                var bm25Expr = layer == Layers.Page ? PagesBm25 : RawBm25;
                var sql = $"""
                    SELECT c.id
                    FROM {ftsTable} f
                    JOIN chunks c ON c.id = f.rowid
                    WHERE {ftsTable} MATCH @match
                    ORDER BY {bm25Expr}, c.source, c.ordinal
                    LIMIT @candidates
                    """;
                var rank = 0;
                foreach (var id in _connection.Query<long>(sql, new { match, candidates }))
                    fused[id] = fused.GetValueOrDefault(id) + 1.0 / (RrfK + ++rank);
            }

            if (vector is not null)
            {
                var rank = 0;
                foreach (var id in Nearest(layer, vector, candidates))
                    fused[id] = fused.GetValueOrDefault(id) + 1.0 / (RrfK + ++rank);
            }

            return LoadRankedChunksLocked(fused);
        }
    }

    /// <summary>Whether any indexed raw transcript matches <paramref name="filter"/>; used to short-circuit before embedding.</summary>
    public bool HasRawSessions(RawFilter filter)
    {
        lock (_gate)
        {
            var (where, args) = BuildRawFilterSql(filter);
            var sql = where.Length == 0
                ? "SELECT 1 FROM raw_sessions r LIMIT 1"
                : $"SELECT 1 FROM raw_sessions r WHERE {where} LIMIT 1";
            return _connection.ExecuteScalar<int?>(sql, args).HasValue;
        }
    }

    /// <summary>
    /// Full-text and vector search over raw transcripts with SQL pre-filtering on raw_sessions and per-channel
    /// per-session caps, fused by RRF (k = 15) without mathematical time decay.
    /// </summary>
    public IReadOnlyList<ChunkHit> SearchRaw(
        string query,
        float[]? vector,
        RawFilter filter,
        int candidates = DefaultRawChannelCandidates,
        int maxPerSessionPerChannel = DefaultRawMaxPerSessionPerChannel)
    {
        lock (_gate)
        {
            var (where, args) = BuildRawFilterSql(filter);
            var fused = new Dictionary<long, double>();
            var sessionCap = maxPerSessionPerChannel > 0 ? maxPerSessionPerChannel : (int?)null;

            if (IndexText.ForQuery(query) is { } match)
            {
                args.Add("match", match);
                args.Add("candidates", candidates);
                var filterClause = where.Length == 0 ? "" : " AND " + where;
                string sql;
                if (sessionCap is { } cap)
                {
                    args.Add("maxPerSession", cap);
                    sql = $"""
                        WITH matched AS (
                            SELECT
                                c.id,
                                c.source,
                                c.ordinal,
                                {RawBm25} AS score
                            FROM raw_fts f
                            JOIN chunks c ON c.id = f.rowid
                            JOIN raw_sessions r ON r.id = c.source
                            WHERE raw_fts MATCH @match{filterClause}
                        ),
                        capped AS (
                            SELECT
                                id,
                                source,
                                ordinal,
                                score,
                                ROW_NUMBER() OVER (PARTITION BY source ORDER BY score ASC, ordinal ASC) AS rn
                            FROM matched
                        )
                        SELECT id
                        FROM capped
                        WHERE rn <= @maxPerSession
                        ORDER BY score ASC, source ASC, ordinal ASC
                        LIMIT @candidates
                        """;
                }
                else
                {
                    sql = $"""
                        SELECT c.id
                        FROM raw_fts f
                        JOIN chunks c ON c.id = f.rowid
                        JOIN raw_sessions r ON r.id = c.source
                        WHERE raw_fts MATCH @match{filterClause}
                        ORDER BY {RawBm25}, c.source, c.ordinal
                        LIMIT @candidates
                        """;
                }
                var rank = 0;
                foreach (var id in _connection.Query<long>(sql, args))
                    fused[id] = fused.GetValueOrDefault(id) + 1.0 / (RawRrfK + ++rank);
            }

            if (vector is not null)
            {
                var rank = 0;
                foreach (var id in NearestRaw(vector, filter, candidates, sessionCap))
                    fused[id] = fused.GetValueOrDefault(id) + 1.0 / (RawRrfK + ++rank);
            }

            return LoadRankedChunksLocked(fused);
        }
    }

    /// <summary>
    /// Pure-lexical FTS5 lookup over raw transcripts using column-weighted BM25 on raw_fts(header, dialogue, tools).
    /// Without <paramref name="session"/>, results are grouped per session in SQL via window functions (best weighted
    /// BM25 first, then newer ordinal) and carry per-session hit counts. With <paramref name="session"/>, all matching
    /// chunks in that session are returned in ordinal order (or BM25 order when <paramref name="sort"/> is
    /// <see cref="RawFindSort.Relevance"/>).
    /// </summary>
    public (IReadOnlyList<ChunkHit> Hits, int TotalMatches) FindRaw(
        FindQuery parsed, RawFilter filter, int limit, RawFindSort sort, string? session = null)
    {
        lock (_gate)
        {
            if (!string.IsNullOrWhiteSpace(session))
                return FindRawInSessionLocked(parsed, session, limit, sort);

            var (where, args) = BuildRawFilterSql(filter);
            args.Add("match", parsed.FtsMatch);
            args.Add("limit", limit);
            var filterClause = where.Length == 0 ? "" : " AND " + where;
            var outerOrder = sort == RawFindSort.Relevance
                ? "score ASC, CASE WHEN ended = '' THEN 1 ELSE 0 END ASC, ended DESC, source ASC"
                : "CASE WHEN ended = '' THEN 1 ELSE 0 END ASC, ended DESC, source ASC";
            var sql = $"""
                WITH hits AS (
                    SELECT
                        c.source,
                        c.ordinal,
                        c.text,
                        c.line_from,
                        c.line_to,
                        c.tool_text,
                        c.ts_from,
                        c.ts_to,
                        r.ended,
                        {RawBm25} AS score
                    FROM raw_fts f
                    JOIN chunks c ON c.id = f.rowid
                    JOIN raw_sessions r ON r.id = c.source
                    WHERE raw_fts MATCH @match{filterClause}
                ),
                ranked AS (
                    SELECT
                        source,
                        ordinal,
                        text,
                        line_from,
                        line_to,
                        tool_text,
                        ts_from,
                        ts_to,
                        ended,
                        score,
                        ROW_NUMBER() OVER (PARTITION BY source ORDER BY score ASC, ordinal DESC) AS rn,
                        COUNT(*) OVER (PARTITION BY source) AS session_hits
                    FROM hits
                ),
                deduped AS (
                    SELECT
                        source,
                        ordinal,
                        text,
                        line_from,
                        line_to,
                        tool_text,
                        ts_from,
                        ts_to,
                        ended,
                        score,
                        session_hits,
                        COUNT(*) OVER () AS total_matches
                    FROM ranked
                    WHERE rn = 1
                )
                SELECT source, ordinal, text, line_from, line_to, tool_text, ts_from, ts_to, score, total_matches, session_hits
                FROM deduped
                ORDER BY {outerOrder}
                LIMIT @limit
                """;
            var rows = new List<ChunkHit>();
            var total = 0;
            using var reader = _connection.ExecuteReader(sql, args);
            while (reader.Read())
            {
                if (rows.Count == 0)
                    total = reader.GetInt32(9);
                rows.Add(new ChunkHit(
                    reader.GetString(0),
                    reader.GetInt32(1),
                    reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetInt32(3),
                    reader.IsDBNull(4) ? null : reader.GetInt32(4),
                    -reader.GetDouble(8),
                    reader.GetInt32(10),
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6),
                    reader.IsDBNull(7) ? null : reader.GetString(7)));
            }
            return (rows, total);
        }
    }

    private (IReadOnlyList<ChunkHit> Hits, int TotalMatches) FindRawInSessionLocked(
        FindQuery parsed, string session, int limit, RawFindSort sort)
    {
        var args = new DynamicParameters();
        args.Add("match", parsed.FtsMatch);
        args.Add("session", session);
        args.Add("limit", limit);
        var order = sort == RawFindSort.Relevance
            ? "score ASC, ordinal ASC"
            : "ordinal ASC";
        var sql = $"""
            WITH hits AS (
                SELECT
                    c.source,
                    c.ordinal,
                    c.text,
                    c.line_from,
                    c.line_to,
                    c.tool_text,
                    c.ts_from,
                    c.ts_to,
                    {RawBm25} AS score
                FROM raw_fts f
                JOIN chunks c ON c.id = f.rowid
                JOIN raw_sessions r ON r.id = c.source
                WHERE raw_fts MATCH @match AND r.id = @session
            )
            SELECT
                source,
                ordinal,
                text,
                line_from,
                line_to,
                tool_text,
                ts_from,
                ts_to,
                score,
                COUNT(*) OVER () AS total_matches
            FROM hits
            ORDER BY {order}
            LIMIT @limit
            """;
        var rows = new List<ChunkHit>();
        var total = 0;
        using var reader = _connection.ExecuteReader(sql, args);
        while (reader.Read())
        {
            if (rows.Count == 0)
                total = reader.GetInt32(9);
            rows.Add(new ChunkHit(
                reader.GetString(0),
                reader.GetInt32(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetInt32(3),
                reader.IsDBNull(4) ? null : reader.GetInt32(4),
                -reader.GetDouble(8),
                SessionHits: null,
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7)));
        }
        return (rows, total);
    }

    /// <summary>Lists indexed raw sessions ordered by ended DESC, id ASC, applying SQL pre-filters and optional active month, along with the pre-limit total.</summary>
    public (IReadOnlyList<RawSessionRow> Sessions, int Total) ListRawSessions(RawFilter filter, string? month, int? limit)
    {
        lock (_gate)
        {
            var (where, args) = BuildRawFilterSql(filter);
            var sql = new StringBuilder("SELECT id, id_hash, machine, client, cwd, title, started, ended, entries");
            if (month is null)
                sql.Append(", COUNT(*) OVER () AS total_matches");
            sql.Append(" FROM raw_sessions r");
            if (where.Length > 0)
                sql.Append(" WHERE ").Append(where);
            sql.Append(" ORDER BY r.ended DESC, r.id ASC");
            if (month is null && limit is > 0)
            {
                sql.Append(" LIMIT @limit");
                args.Add("limit", limit.Value);
            }

            var list = new List<RawSessionRow>();
            var total = 0;
            using (var reader = _connection.ExecuteReader(sql.ToString(), args))
            {
                while (reader.Read())
                {
                    if (month is null && list.Count == 0)
                        total = reader.GetInt32(9);
                    list.Add(ReadRawSessionRow(reader));
                }
            }

            if (month is null)
                return (list, total);

            var filtered = list.Where(row => ActiveMonth(row) == month).ToList();
            var shown = limit is > 0 ? filtered.Take(limit.Value).ToList() : filtered;
            return (shown, filtered.Count);
        }
    }

    private static string ActiveMonth(RawSessionRow row)
    {
        if (row.Ended.Length >= 7)
            return row.Ended[..7];
        if (row.Started.Length >= 7)
            return row.Started[..7];
        var parts = row.Id.Split('/');
        return parts.Length >= 3 ? parts[2] : "";
    }

    /// <summary>Raw session metadata for the given transcript ids.</summary>
    public Dictionary<string, RawSessionRow> RawSessionsById(IReadOnlyCollection<string> ids)
    {
        if (ids.Count == 0)
            return [];
        lock (_gate)
        {
            var result = new Dictionary<string, RawSessionRow>(StringComparer.Ordinal);
            using var reader = _connection.ExecuteReader(
                "SELECT id, id_hash, machine, client, cwd, title, started, ended, entries FROM raw_sessions WHERE id IN @ids",
                new { ids = ids.ToArray() });
            while (reader.Read())
            {
                var row = ReadRawSessionRow(reader);
                result[row.Id] = row;
            }
            return result;
        }
    }

    private static RawSessionRow ReadRawSessionRow(System.Data.IDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.GetInt32(8));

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

    private static (string Where, DynamicParameters Args) BuildRawFilterSql(RawFilter filter)
    {
        var clauses = new List<string>();
        var args = new DynamicParameters();

        if (!string.IsNullOrWhiteSpace(filter.Machine))
        {
            clauses.Add("r.machine = @machine");
            args.Add("machine", filter.Machine.Trim());
        }

        if (!string.IsNullOrWhiteSpace(filter.Client))
        {
            clauses.Add("r.client = @client");
            args.Add("client", filter.Client.Trim());
        }

        if (!string.IsNullOrWhiteSpace(filter.Cwd))
        {
            clauses.Add("instr(lower(r.cwd), @cwdLower) > 0");
            args.Add("cwdLower", filter.Cwd.Trim().Replace('\\', '/').ToLowerInvariant());
        }

        if (filter.SinceUtc is not null || filter.UntilExclusiveUtc is not null)
        {
            // Session interval [started, ended] intersects [sinceUtc, untilExclusiveUtc); undated sessions are excluded.
            clauses.Add("r.started <> '' AND r.ended <> ''");
            if (filter.SinceUtc is not null)
            {
                clauses.Add("r.ended >= @sinceUtc");
                args.Add("sinceUtc", filter.SinceUtc);
            }

            if (filter.UntilExclusiveUtc is not null)
            {
                clauses.Add("r.started < @untilExclusiveUtc");
                args.Add("untilExclusiveUtc", filter.UntilExclusiveUtc);
            }
        }

        return (string.Join(" AND ", clauses), args);
    }

    private IEnumerable<long> Nearest(string layer, float[] query, int count) =>
        ReadNearestLocked(
            "SELECT c.id, c.source, c.ordinal, v.vector FROM chunks c JOIN sources s ON s.id = c.source JOIN vectors v ON v.hash = c.embed_hash WHERE s.layer = @layer",
            new { layer }, query, count);

    private IEnumerable<long> NearestRaw(float[] query, RawFilter filter, int count, int? maxPerSession = null)
    {
        var (where, args) = BuildRawFilterSql(filter);
        var sql = where.Length == 0
            ? "SELECT c.id, c.source, c.ordinal, v.vector FROM chunks c JOIN raw_sessions r ON r.id = c.source JOIN vectors v ON v.hash = c.embed_hash"
            : $"SELECT c.id, c.source, c.ordinal, v.vector FROM chunks c JOIN raw_sessions r ON r.id = c.source JOIN vectors v ON v.hash = c.embed_hash WHERE {where}";
        return ReadNearestLocked(sql, args, query, count, maxPerSession);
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
