using System.Text;
using System.Text.Json;
using Dapper;
using TacitContext.Core.Configuration;
using TacitContext.Core.Index;
using TacitContext.Core.Transcripts;

namespace TacitContext.Core.Search;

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

/// <summary>Raw transcript indexing, SQL pre-filtering, semantic search, lexical find/locate and session listing.</summary>
internal sealed partial class SearchIndex
{
    internal const int DefaultRawChannelCandidates = 80;
    internal const int DefaultRawMaxPerSessionPerChannel = 3;
    // Steeper RRF smoothing for raw's 80-candidate channels so deep dual-channel tail noise (rank 35-80) cannot outrank a top single-channel semantic hit.
    private const int RawRrfK = 15;
    private const string RawBm25 = "bm25(raw_fts, 0.35, 1.0, 0.55)";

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
            var lines = TranscriptScanner.SplitPhysicalLines(text);
            var (row, parsedLines) = ParseRawSession(id, parts[0], parts[1], lines);
            var project = TranscriptFiles.ProjectName(row.Cwd.Length > 0 ? row.Cwd : null);
            var firstChunkHeader = RawEmbedPrefix(row.Title, project);
            var chunked = Chunker.TranscriptWithExchanges(parsedLines);
            return (
                new SourceFields(row.Title, "", null, firstChunkHeader, project, row),
                chunked.Chunks,
                [],
                chunked.Exchanges);
        });
    }

    // Parses each transcript line once for both raw_sessions metadata and exchange chunking.
    private static (RawSessionRow Row, List<Chunker.ParsedTranscriptLine> ParsedLines) ParseRawSession(
        string id, string machine, string client, string[] lines)
    {
        string? started = null;
        string? ended = null;
        string? metaTitle = null;
        string? firstUser = null;
        string? cwd = null;
        var entries = 0;
        var parsedLines = new List<Chunker.ParsedTranscriptLine>();

        foreach (var rawLine in lines)
        {
            entries++;
            if (rawLine.Trim().Length == 0)
                continue;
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
                if (Chunker.ToParsedLine(root, entries, role, normalizedTs) is { } parsedLine)
                    parsedLines.Add(parsedLine);
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException)
            {
                // Keep counting non-empty lines so entries matches 1-based #L line numbers.
            }
        }

        var finalStarted = started ?? "";
        var finalEnded = ended ?? finalStarted;
        var row = new RawSessionRow(id, ContentHash.Of(id), machine, client, cwd ?? "", metaTitle ?? firstUser ?? "", finalStarted, finalEnded, entries);
        return (row, parsedLines);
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

    internal static string? RawEmbedPrefix(string title, string? project)
    {
        if (title.Length > 0 && project is { Length: > 0 } && !title.Contains(project, StringComparison.OrdinalIgnoreCase))
            return $"{title} ({project})";
        return title.Length > 0 ? title : project;
    }

    public bool RawSessionExists(string canonicalId)
    {
        lock (_gate)
            return _connection.ExecuteScalar<int?>("SELECT 1 FROM raw_sessions WHERE id = @id LIMIT 1", new { id = canonicalId }) is 1;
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
    /// per-session caps (<see cref="DefaultRawMaxPerSessionPerChannel"/>), fused by RRF (k = 15) without mathematical
    /// time decay.
    /// </summary>
    public IReadOnlyList<ChunkHit> SearchRaw(
        string query,
        float[]? vector,
        RawFilter filter,
        int candidates = DefaultRawChannelCandidates)
    {
        lock (_gate)
        {
            var (where, args) = BuildRawFilterSql(filter);
            var fused = new Dictionary<long, double>();

            if (IndexText.ForQuery(query) is { } match)
            {
                args.Add("match", match);
                args.Add("candidates", candidates);
                args.Add("maxPerSession", DefaultRawMaxPerSessionPerChannel);
                var filterClause = where.Length == 0 ? "" : " AND " + where;
                var sql = $"""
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
                var rank = 0;
                foreach (var id in _connection.Query<long>(sql, args))
                    fused[id] = fused.GetValueOrDefault(id) + 1.0 / (RawRrfK + ++rank);
            }

            if (vector is not null)
            {
                var rank = 0;
                foreach (var id in NearestRaw(vector, filter, candidates, DefaultRawMaxPerSessionPerChannel))
                    fused[id] = fused.GetValueOrDefault(id) + 1.0 / (RawRrfK + ++rank);
            }

            return LoadRankedChunksLocked(fused);
        }
    }

    /// <summary>
    /// Pure-lexical FTS5 lookup over raw transcripts using column-weighted BM25 on raw_fts(header, dialogue, tools).
    /// Results are grouped per session in SQL via window functions (best weighted BM25 first, then newer ordinal) and
    /// carry per-session hit counts.
    /// </summary>
    public (IReadOnlyList<ChunkHit> Hits, int TotalMatches) FindRaw(
        FindQuery parsed, RawFilter filter, int limit, RawFindSort sort)
    {
        lock (_gate)
        {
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

    /// <summary>
    /// Zero-model lexical lookup inside one canonical transcript, returning un-deduped matching chunks in line order
    /// (or BM25 order when <paramref name="sort"/> is <see cref="RawLocateSort.Relevance"/>).
    /// </summary>
    public (IReadOnlyList<ChunkHit> Hits, int TotalMatches) LocateRaw(
        FindQuery parsed, string session, int limit, RawLocateSort sort)
    {
        lock (_gate)
        {
            var args = new DynamicParameters();
            args.Add("match", parsed.FtsMatch);
            args.Add("session", session);
            args.Add("limit", limit);
            var order = sort == RawLocateSort.Relevance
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

    private IEnumerable<long> NearestRaw(float[] query, RawFilter filter, int count, int? maxPerSession = null)
    {
        var (where, args) = BuildRawFilterSql(filter);
        var sql = where.Length == 0
            ? "SELECT c.id, c.source, c.ordinal, v.vector FROM chunks c JOIN raw_sessions r ON r.id = c.source JOIN vectors v ON v.hash = c.embed_hash"
            : $"SELECT c.id, c.source, c.ordinal, v.vector FROM chunks c JOIN raw_sessions r ON r.id = c.source JOIN vectors v ON v.hash = c.embed_hash WHERE {where}";
        return ReadNearestLocked(sql, args, query, count, maxPerSession);
    }
}
