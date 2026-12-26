using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TacitContext.Core.Index;
using TacitContext.Core.Transcripts;

namespace TacitContext.Core.Search;

internal enum RawFindSort
{
    Recent,
    Relevance,
}

internal enum RawLocateSort
{
    Lines,
    Relevance,
}

internal sealed record PageSearchItem(
    string Slug,
    string Path,
    int? LineFrom,
    int? LineTo,
    string Title,
    string Summary,
    DateOnly? Updated,
    string Match,
    IReadOnlyList<string> Links,
    double? Probability,
    string ChunkText);

internal sealed record PageSearchAnswer(IReadOnlyList<PageSearchItem> Items, int TotalMatches, IReadOnlyList<string> Notes)
{
    public string Render()
    {
        var text = new StringBuilder();
        if (Items.Count == 0)
            text.Append(ContextSearch.NoContext).Append('\n');
        for (var i = 0; i < Items.Count; i++)
        {
            if (i > 0)
                text.Append('\n');
            var item = Items[i];
            var location = item.LineFrom is { } from && item.LineTo is { } to
                ? $"{item.Path}#L{from}-{to}"
                : item.Path;
            var date = item.Updated is { } day ? $"  ({day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)})" : "";
            text.Append(CultureInfo.InvariantCulture, $"{i + 1}. {location}{date}  {item.Title}\n");
            if (item.Summary.Length > 0)
                text.Append(CultureInfo.InvariantCulture, $"   Summary: {item.Summary}\n");
            text.Append(CultureInfo.InvariantCulture, $"   Match: {item.Match}\n");
            if (item.Links.Count > 0)
                text.Append(CultureInfo.InvariantCulture, $"   Links: {string.Join(", ", item.Links)}\n");
        }

        var footer = new List<string>();
        if (Items.Count > 0 && TotalMatches > Items.Count)
            footer.Add(string.Format(CultureInfo.InvariantCulture, "Showing {0} of {1} matches (use --limit to see more).", Items.Count, TotalMatches));
        footer.AddRange(Notes);
        if (footer.Count > 0)
            text.Append('\n').Append(string.Join('\n', footer)).Append('\n');
        return text.ToString();
    }
}

/// <summary>Optional metadata pre-filters for semantic raw transcript search.</summary>
internal sealed record RawSearchOptions(
    string? Machine = null,
    string? Client = null,
    string? Cwd = null,
    string? Since = null,
    string? Until = null);

/// <summary>Optional pre-filters, match mode and sort order for cross-session lexical raw transcript lookup.</summary>
internal sealed record RawFindOptions(
    string? Machine = null,
    string? Client = null,
    string? Cwd = null,
    string? Since = null,
    string? Until = null,
    bool Any = false,
    string? Sort = null);

internal sealed record RawLineRange(int LineFrom, int LineTo);

internal sealed record RawSearchItem(
    string Source,
    int? LineFrom,
    int? LineTo,
    string? Date,
    string? Project,
    string? Title,
    string Match,
    double? Probability,
    string ChunkText,
    string Machine,
    string Client,
    int? SessionHits = null,
    string? ShortId = null,
    string? MatchedTool = null,
    RawLineRange? SecondaryRange = null,
    string? ToolText = null);

internal sealed record RawSearchAnswer(
    IReadOnlyList<RawSearchItem> Items,
    int TotalMatches,
    IReadOnlyList<string> Notes,
    string EmptyMessage = ContextSearch.NoContext)
{
    public string Render()
    {
        var text = new StringBuilder();
        if (Items.Count == 0)
            text.Append(EmptyMessage).Append('\n');
        for (var i = 0; i < Items.Count; i++)
        {
            if (i > 0)
                text.Append('\n');
            var item = Items[i];
            var handle = item.ShortId is { Length: > 0 } shortId ? shortId : item.Source;
            var location = item.LineFrom is { } from && item.LineTo is { } to
                ? $"raw:{handle}#L{from}-{to}"
                : $"raw:{handle}";
            var contextParts = new List<string>(5);
            if (ContextSearch.FormatConfidencePercent(item.Probability) is { } confidence)
                contextParts.Add(confidence);
            if (item.Date is { Length: > 0 } date)
                contextParts.Add(date);
            if (item.Machine.Length > 0 && item.Client.Length > 0)
                contextParts.Add($"{item.Machine}/{item.Client}");
            if (item.Project is { Length: > 0 } project)
                contextParts.Add(project);
            if (item.SessionHits is > 1)
                contextParts.Add(string.Create(CultureInfo.InvariantCulture, $"+{item.SessionHits.Value - 1} more in session"));
            var context = contextParts.Count > 0 ? $"  ({string.Join(" · ", contextParts)})" : "";
            var title = item.Title is { Length: > 0 } t ? $"  {t}" : "";
            text.Append(CultureInfo.InvariantCulture, $"{i + 1}. {location}{context}{title}\n");
            text.Append(CultureInfo.InvariantCulture, $"   Match: {item.Match}\n");
            if (item.MatchedTool is { Length: > 0 } matchedTool)
                text.Append(CultureInfo.InvariantCulture, $"   Tool: {matchedTool}\n");
            if (item.SecondaryRange is { } secondary)
                text.Append(CultureInfo.InvariantCulture, $"   Also: {ContextSearch.FormatLineRange(secondary)}\n");
        }

        var footer = new List<string>();
        if (Items.Count > 0 && TotalMatches > Items.Count)
            footer.Add(string.Format(CultureInfo.InvariantCulture, "Showing {0} of {1} matches (use --limit to see more).", Items.Count, TotalMatches));
        footer.AddRange(Notes);
        if (footer.Count > 0)
            text.Append('\n').Append(string.Join('\n', footer)).Append('\n');
        return text.ToString();
    }
}

/// <summary>
/// Independent search pipelines for pages and raw transcripts. Pages run FTS5 + embedding RRF recall and Decision
/// reranking. Raw transcripts support SQL pre-filtering with full semantic search (<see cref="SearchRawAsync"/>),
/// zero-model cross-session lexical lookup (<see cref="FindRaw"/>), and single-session chunk lookup (<see cref="LocateRaw"/>).
/// </summary>
internal sealed partial class ContextSearch(
    SearchIndex index,
    Embed embed,
    Decide decide,
    double abstainThreshold = ContextSearch.DefaultAbstain,
    TimeProvider? time = null,
    string? queryPrefix = null)
{
    public const double DefaultAbstain = 0.85;
    public const int DefaultFindLimit = 10;
    internal const int RawPoolSize = 24;
    internal const int RawReserveSessions = 16;
    internal const int RawMaxChunksPerSession = 2;
    internal const double SecondaryChunkMinProbability = 0.05;
    internal const int MaxToolDigestLength = 160;
    private const double MinOption = 0.01;
    private const int PoolSize = 16;
    private const int Candidates = 30;
    private const int PageMatchLength = 240;
    private const int PageMatchLead = 80;
    private const int RawMatchLength = 320;
    private const int RawMatchLead = 100;

    public const string NoContext = "No relevant context.";
    public const string NoMatchingTranscripts = "No matching transcripts.";
    public const string NoMatchingChunks = "No matching chunks in this transcript.";
    public const string FindNoIndexableTermsHint = "Hint: no indexable keywords in query. Try plain words or 'tacit raw search'.";
    public const string FindZeroMatchesAndHint = "Hint: raw find matches exact terms in one chunk (AND). Try 'tacit raw search' for natural-language queries, fewer keywords, or --any.";
    public const string FindZeroMatchesAnyHint = "Hint: raw find matches exact terms only. Try 'tacit raw search' for natural-language queries, or broader keywords.";
    public const string LocateNoIndexableTermsHint = "Hint: no indexable keywords in query. Try plain words or 'tacit raw outline <id>'.";
    public const string LocateZeroMatchesAndHint = "Hint: raw locate matches exact terms in one chunk (AND). Try fewer keywords, --any, or 'tacit raw outline <id>'.";
    public const string LocateZeroMatchesAnyHint = "Hint: raw locate matches exact terms only. Try broader keywords or 'tacit raw outline <id>'.";
    public const string Unranked = "Note: unranked (decision model unavailable).";
    public const string FullTextOnly = "Note: full-text only (embedding model unavailable).";

    private const string PageInstructions =
        "The state is a question to a personal context. Each option is a stored excerpt. Choose the excerpt that best helps "
        + "answer the question. If no excerpt helps, choose none.";

    private const string RawInstructions =
        "The state is a question to a personal context. Each option is a dated excerpt from a past session transcript. "
        + "Choose the excerpt that best helps answer the question. When multiple excerpts discuss the same topic and a newer "
        + "date updates or supersedes an earlier conclusion, prefer the newer date. If no excerpt helps, choose none.";

    private const string NoneText = "None of the excerpts helps answer the question.";

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public static string? ValidateQuery(string query, int limit) =>
        query.Trim().Length == 0 ? "The query is empty."
        : limit < 1 ? "The limit must be at least 1."
        : null;

    public static bool TryParseFindSort(string? value, out RawFindSort sort, out string? error)
    {
        if (value is null)
        {
            sort = RawFindSort.Recent;
            error = null;
            return true;
        }

        switch (value.Trim().ToLowerInvariant())
        {
            case "recent":
                sort = RawFindSort.Recent;
                error = null;
                return true;
            case "relevance":
                sort = RawFindSort.Relevance;
                error = null;
                return true;
            default:
                sort = RawFindSort.Recent;
                error = $"Invalid sort '{value}'. Valid values: recent, relevance.";
                return false;
        }
    }

    public static bool TryParseLocateSort(string? value, out RawLocateSort sort, out string? error)
    {
        if (value is null)
        {
            sort = RawLocateSort.Lines;
            error = null;
            return true;
        }

        switch (value.Trim().ToLowerInvariant())
        {
            case "lines":
                sort = RawLocateSort.Lines;
                error = null;
                return true;
            case "relevance":
                sort = RawLocateSort.Relevance;
                error = null;
                return true;
            default:
                sort = RawLocateSort.Lines;
                error = $"Invalid sort '{value}'. Valid values: lines, relevance.";
                return false;
        }
    }

    public async Task<PageSearchAnswer> SearchPagesAsync(string query, int limit, CancellationToken cancellationToken)
    {
        if (ValidateQuery(query, limit) is { } problem)
            throw new ArgumentException(problem, nameof(query));

        var notes = new List<string>();
        var vector = await EmbedQueryAsync(query, notes, cancellationToken);
        var pool = BestPerSource(index.Search(Layers.Page, query, vector, Candidates)).Take(PoolSize).ToList();
        if (pool.Count == 0)
            return new PageSearchAnswer([], 0, notes);

        var items = DescribePages(pool, query);
        var options = BuildOptions(items, PageOption);
        if (await decide(query, PageInstructions, options, cancellationToken) is not { } probabilities)
        {
            notes.Add(Unranked);
            return new PageSearchAnswer(items.Take(limit).ToList(), items.Count, notes);
        }

        if (probabilities.GetValueOrDefault("none") >= abstainThreshold)
            return new PageSearchAnswer([], 0, notes);

        var matched = items
            .Select((item, i) => item with { Probability = probabilities.GetValueOrDefault(Key(i)) })
            .Where(item => item.Probability >= MinOption)
            .OrderByDescending(item => item.Probability)
            .ToList();
        return new PageSearchAnswer(matched.Take(limit).ToList(), matched.Count, notes);
    }

    public Task<RawSearchAnswer> SearchRawAsync(string query, int limit, CancellationToken cancellationToken) =>
        SearchRawAsync(query, limit, options: null, cancellationToken);

    public async Task<RawSearchAnswer> SearchRawAsync(
        string query, int limit, RawSearchOptions? options, CancellationToken cancellationToken)
    {
        if (ValidateQuery(query, limit) is { } problem)
            throw new ArgumentException(problem, nameof(query));

        var filter = RawTimeRange.BuildFilter(options?.Machine, options?.Client, options?.Cwd, options?.Since, options?.Until, _time);

        // Short-circuit before calling embedding/decision models when SQL pre-filtering matches zero sessions.
        if (!index.HasRawSessions(filter))
            return new RawSearchAnswer([], 0, []);

        var notes = new List<string>();
        var vector = await EmbedQueryAsync(query, notes, cancellationToken);
        var pool = SelectRawPool(index.SearchRaw(query, vector, filter), RawPoolSize, RawReserveSessions, RawMaxChunksPerSession);
        if (pool.Count == 0)
            return new RawSearchAnswer([], 0, notes);

        var items = DescribeRaw(pool, query, findClauses: null);
        var choiceOptions = BuildOptions(items, RawOption);
        if (await decide(query, RawInstructions, choiceOptions, cancellationToken) is not { } probabilities)
        {
            notes.Add(Unranked);
            var deduped = BestItemPerSession(items);
            return new RawSearchAnswer(deduped.Take(limit).ToList(), deduped.Count, notes);
        }

        if (probabilities.GetValueOrDefault("none") >= abstainThreshold)
            return new RawSearchAnswer([], 0, notes);

        var matched = MergeRawDecisions(items, probabilities);
        return new RawSearchAnswer(matched.Take(limit).ToList(), matched.Count, notes);
    }

    public static string? FormatConfidencePercent(double? probability)
    {
        if (probability is not { } p || double.IsNaN(p) || double.IsInfinity(p))
            return null;
        var pct = Math.Clamp((int)Math.Round(p * 100.0, MidpointRounding.AwayFromZero), 1, 100);
        return string.Create(CultureInfo.InvariantCulture, $"{pct}%");
    }

    public static string FormatLineRange(RawLineRange range) =>
        range.LineFrom == range.LineTo
            ? string.Create(CultureInfo.InvariantCulture, $"#L{range.LineFrom}")
            : string.Create(CultureInfo.InvariantCulture, $"#L{range.LineFrom}-{range.LineTo}");

    public static bool TryNormalizeSessionId(
        string id,
        [NotNullWhen(true)] out string? normalized,
        [NotNullWhen(false)] out string? error)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            normalized = null;
            error = "The transcript id is empty.";
            return false;
        }

        var bare = id.Trim();
        if (bare.StartsWith("raw:", StringComparison.Ordinal))
            bare = bare[4..];
        if (bare.Length == 0 || (!Service.ContextReads.IsSafeRawId(bare) && !SearchIndex.IsShortHexPrefix(bare)))
        {
            normalized = null;
            error = $"\"{id}\" is not a valid transcript id (expected [raw:]machine/client/YYYY-MM/session or a hex prefix of at least 6 characters).";
            return false;
        }

        normalized = bare;
        error = null;
        return true;
    }

    /// <summary>Zero-model cross-session lexical lookup over raw transcripts with SQL pre-filtering, AND/OR matching and sort control.</summary>
    public RawSearchAnswer FindRaw(string query, int limit = DefaultFindLimit, RawFindOptions? options = null)
    {
        if (ValidateQuery(query, limit) is { } problem)
            throw new ArgumentException(problem, nameof(query));
        if (!TryParseFindSort(options?.Sort, out var sort, out var sortError))
            throw new TacitException(TacitError.RequestInvalid, sortError!);

        var filter = RawTimeRange.BuildFilter(options?.Machine, options?.Client, options?.Cwd, options?.Since, options?.Until, _time);
        var any = options?.Any == true;
        var parsed = IndexText.ForFind(query, any);
        if (parsed is null)
            return new RawSearchAnswer([], 0, [FindNoIndexableTermsHint], NoMatchingTranscripts);

        var (hits, total) = index.FindRaw(parsed, filter, limit, sort);
        if (hits.Count == 0)
            return new RawSearchAnswer([], 0, [any ? FindZeroMatchesAnyHint : FindZeroMatchesAndHint], NoMatchingTranscripts);

        return new RawSearchAnswer(DescribeRaw(hits, query, parsed.Clauses), total, [], NoMatchingTranscripts);
    }

    /// <summary>Zero-model lexical chunk lookup inside a single transcript, sorted by line order or BM25 relevance.</summary>
    public RawSearchAnswer LocateRaw(string id, string query, int limit = DefaultFindLimit, bool any = false, string? sort = null)
    {
        if (ValidateQuery(query, limit) is { } problem)
            throw new ArgumentException(problem, nameof(query));
        if (!TryParseLocateSort(sort, out var parsedSort, out var sortError))
            throw new TacitException(TacitError.RequestInvalid, sortError!);
        if (!TryNormalizeSessionId(id, out var normalized, out var sessionError))
            throw new TacitException(TacitError.RequestInvalid, sessionError);

        var resolution = index.ResolveRawId(normalized, _time.LocalTimeZone);
        var resolvedSession = resolution.Kind switch
        {
            RawIdResolutionKind.Found => index.RawSessionExists(resolution.CanonicalId!)
                ? resolution.CanonicalId!
                : throw new TacitException(TacitError.ContextNotFound, $"There is no transcript {id}."),
            RawIdResolutionKind.NotFound => throw new TacitException(TacitError.ContextNotFound, $"There is no transcript {id}."),
            RawIdResolutionKind.Ambiguous => throw new TacitException(TacitError.RawIdAmbiguous, SearchIndex.FormatAmbiguousIdMessage(id, resolution.Candidates!)),
            _ => throw new TacitException(TacitError.RequestInvalid, $"\"{id}\" is not a valid transcript id."),
        };

        var parsed = IndexText.ForFind(query, any);
        if (parsed is null)
            return new RawSearchAnswer([], 0, [LocateNoIndexableTermsHint], NoMatchingChunks);

        var (hits, total) = index.LocateRaw(parsed, resolvedSession, limit, parsedSort);
        if (hits.Count == 0)
            return new RawSearchAnswer([], 0, [any ? LocateZeroMatchesAnyHint : LocateZeroMatchesAndHint], NoMatchingChunks);

        return new RawSearchAnswer(DescribeRaw(hits, query, parsed.Clauses), total, [], NoMatchingChunks);
    }

    private async Task<float[]?> EmbedQueryAsync(string query, List<string> notes, CancellationToken cancellationToken)
    {
        var input = string.IsNullOrEmpty(queryPrefix) ? query : queryPrefix + query;
        // A vector of another length than the stored ones (the model changed, vectors not refilled yet) matches nothing.
        var vector = await embed([input], cancellationToken) is [{ Length: > 0 } first] && (index.Dimensions ?? first.Length) == first.Length
            ? first
            : null;
        if (vector is null)
            notes.Add(FullTextOnly);
        return vector;
    }

    private static Dictionary<string, string> BuildOptions<T>(IReadOnlyList<T> items, Func<T, string> format)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < items.Count; i++)
            options[Key(i)] = format(items[i]);
        options["none"] = NoneText;
        return options;
    }

    private static string Key(int i) => "o" + (i + 1).ToString(CultureInfo.InvariantCulture);

    private static string PageOption(PageSearchItem item)
    {
        var header = item.Summary.Length > 0
            ? $"[page {item.Slug}] {item.Title}\n{item.Summary}"
            : $"[page {item.Slug}] {item.Title}";
        return $"{header}\n{item.ChunkText}";
    }

    private static string RawOption(RawSearchItem item)
    {
        var meta = new List<string>(3);
        if (item.Date is { Length: > 0 } date)
            meta.Add(date);
        meta.Add($"{item.Machine}/{item.Client}");
        if (item.Project is { Length: > 0 } project)
            meta.Add(project);
        var title = item.Title is { Length: > 0 } t ? $" {t}" : "";
        var body = FormatOptionChunkText(item.ChunkText, item.ToolText);
        return $"[raw {string.Join(" | ", meta)}]{title}\n{body}";
    }

    /// <summary>
    /// Enriches a decision-option body with a compact tool digest (&lt;= 160 chars) built from <paramref name="toolText"/>.
    /// Replaces only the first standalone <c>[N tools]</c> line so multi-turn chunks do not bloat and inline dialogue mentions
    /// stay intact; appends a line when absent.
    /// </summary>
    internal static string FormatOptionChunkText(string chunkText, string? toolText)
    {
        var digest = BuildCompactToolDigest(toolText);
        if (digest is null)
            return chunkText;

        var match = StandaloneToolPlaceholder().Match(chunkText);
        if (match.Success)
            return string.Concat(chunkText.AsSpan(0, match.Index), digest, chunkText.AsSpan(match.Index + match.Length));

        return chunkText.Length == 0 ? digest : $"{chunkText}\n{digest}";
    }

    private static string? BuildCompactToolDigest(string? toolText)
    {
        if (string.IsNullOrWhiteSpace(toolText))
            return null;

        var entries = new List<string>();
        foreach (var rawLine in toolText.Split('\n'))
        {
            var line = IndexText.CollapseWhitespace(rawLine);
            if (line.Length > 0)
                entries.Add(line);
        }

        if (entries.Count == 0)
            return null;

        const string prefix = "[tools: ";
        const string suffix = "]";
        var included = new List<string>();
        var bodyLength = 0;

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var remainingAfter = entries.Count - i - 1;
            var moreTail = remainingAfter > 0
                ? string.Create(CultureInfo.InvariantCulture, $" (+{remainingAfter} more)")
                : "";
            var sep = included.Count > 0 ? 2 : 0; // "; "
            var candidateTotal = prefix.Length + bodyLength + sep + entry.Length + moreTail.Length + suffix.Length;
            if (candidateTotal <= MaxToolDigestLength)
            {
                included.Add(entry);
                bodyLength += sep + entry.Length;
                continue;
            }

            if (included.Count == 0)
            {
                var maxFirstLen = MaxToolDigestLength - prefix.Length - moreTail.Length - suffix.Length;
                included.Add(TruncateWithEllipsis(entry, maxFirstLen));
            }
            break;
        }

        var remaining = entries.Count - included.Count;
        var joined = string.Join("; ", included);
        return remaining > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{prefix}{joined} (+{remaining} more){suffix}")
            : $"{prefix}{joined}{suffix}";
    }

    private static string TruncateWithEllipsis(string text, int maxLength)
    {
        if (maxLength <= 0)
            return "";
        if (text.Length <= maxLength)
            return text;
        if (maxLength == 1)
            return "…";

        var cut = maxLength - 1;
        if (char.IsHighSurrogate(text[cut - 1]))
            cut--;
        return cut > 0 ? text[..cut].TrimEnd() + "…" : "…";
    }

    // Hits come best first; a source keeps its best chunk.
    private static List<ChunkHit> BestPerSource(IReadOnlyList<ChunkHit> hits)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return hits.Where(hit => seen.Add(hit.Source)).ToList();
    }

    private static List<RawSearchItem> BestItemPerSession(IReadOnlyList<RawSearchItem> items)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return items.Where(item => seen.Add(item.Source)).ToList();
    }

    /// <summary>
    /// Reserve-then-Expand controlled multi-chunk pool selection for raw search:
    /// Phase A reserves up to <paramref name="reserveSessions"/> distinct sessions (top-1 chunk each);
    /// Phase B expands remaining slots with non-strongly-overlapping second chunks of reserved sessions (up to
    /// <paramref name="maxPerSession"/> per session);
    /// Phase C fills any remaining slots with additional distinct sessions.
    /// Selected hits are returned in their original RRF order.
    /// </summary>
    internal static List<ChunkHit> SelectRawPool(
        IReadOnlyList<ChunkHit> hits,
        int poolSize = RawPoolSize,
        int reserveSessions = RawReserveSessions,
        int maxPerSession = RawMaxChunksPerSession)
    {
        if (hits.Count == 0 || poolSize <= 0)
            return [];

        var reserveTarget = Math.Min(Math.Max(0, reserveSessions), poolSize);
        var selectedIndices = new List<int>(Math.Min(poolSize, hits.Count));
        var chosen = new HashSet<int>();
        var perSession = new Dictionary<string, List<ChunkHit>>(StringComparer.Ordinal);

        // Phase A: distinct-session reserve (top-1 chunk per session).
        for (var i = 0; i < hits.Count && selectedIndices.Count < reserveTarget; i++)
        {
            var hit = hits[i];
            if (perSession.ContainsKey(hit.Source))
                continue;
            perSession[hit.Source] = [hit];
            selectedIndices.Add(i);
            chosen.Add(i);
        }

        // Phase B: controlled second-chunk expansion for already-reserved sessions.
        if (selectedIndices.Count < poolSize && maxPerSession > 1)
        {
            for (var i = 0; i < hits.Count && selectedIndices.Count < poolSize; i++)
            {
                if (chosen.Contains(i))
                    continue;
                var hit = hits[i];
                if (!perSession.TryGetValue(hit.Source, out var existing) || existing.Count >= maxPerSession)
                    continue;
                if (existing.Any(prev => IsStronglyOverlapping(prev, hit)))
                    continue;
                existing.Add(hit);
                selectedIndices.Add(i);
                chosen.Add(i);
            }
        }

        // Phase C: backfill any remaining slots with additional distinct sessions.
        if (selectedIndices.Count < poolSize)
        {
            for (var i = 0; i < hits.Count && selectedIndices.Count < poolSize; i++)
            {
                if (chosen.Contains(i))
                    continue;
                var hit = hits[i];
                if (perSession.ContainsKey(hit.Source))
                    continue;
                perSession[hit.Source] = [hit];
                selectedIndices.Add(i);
                chosen.Add(i);
            }
        }

        selectedIndices.Sort();
        return selectedIndices.Select(i => hits[i]).ToList();
    }

    /// <summary>
    /// Returns true when two chunks of the same session overlap by at least 50% of the shorter chunk's line span.
    /// Under exchange-aware chunking this also prevents multiple continuations split from a single oversized line
    /// (sharing the same <c>[L, L]</c> span) from consuming both decision slots of a session, reserving the second slot
    /// for a distinct turn.
    /// </summary>
    internal static bool IsStronglyOverlapping(ChunkHit a, ChunkHit b)
    {
        if (a.LineFrom is not { } aFrom || a.LineTo is not { } aTo || b.LineFrom is not { } bFrom || b.LineTo is not { } bTo)
            return a.Ordinal == b.Ordinal;

        var overlapStart = Math.Max(aFrom, bFrom);
        var overlapEnd = Math.Min(aTo, bTo);
        if (overlapEnd < overlapStart)
            return false;

        var overlapLines = overlapEnd - overlapStart + 1;
        var minSpan = Math.Min(Math.Max(1, aTo - aFrom + 1), Math.Max(1, bTo - bFrom + 1));
        return overlapLines * 2 >= minSpan;
    }

    /// <summary>
    /// Aggregates mutually-exclusive Softmax probabilities across chunks of the same session by summing them,
    /// selects the highest-probability chunk as the card's primary anchor, and attaches a secondary line range when
    /// the runner-up chunk scores at least <see cref="SecondaryChunkMinProbability"/> on a distinct line span.
    /// </summary>
    internal static List<RawSearchItem> MergeRawDecisions(
        IReadOnlyList<RawSearchItem> items,
        IReadOnlyDictionary<string, double> probabilities)
    {
        var merged = new List<(RawSearchItem Item, double TotalProb, int PrimaryRrfIndex)>();

        foreach (var group in items.Select((item, index) => (Item: item, Prob: probabilities.GetValueOrDefault(Key(index)), RrfIndex: index))
            .GroupBy(entry => entry.Item.Source, StringComparer.Ordinal))
        {
            var ordered = group
                .OrderByDescending(entry => entry.Prob)
                .ThenBy(entry => entry.RrfIndex)
                .ToList();
            var totalProb = ordered.Sum(entry => entry.Prob);
            if (!double.IsFinite(totalProb) || totalProb < MinOption)
                continue;

            var primary = ordered[0];
            RawLineRange? secondaryRange = null;
            if (ordered.Count > 1)
            {
                var second = ordered[1];
                if (second.Prob >= SecondaryChunkMinProbability
                    && second.Item.LineFrom is { } sFrom
                    && second.Item.LineTo is { } sTo
                    && (sFrom != primary.Item.LineFrom || sTo != primary.Item.LineTo))
                {
                    secondaryRange = new RawLineRange(sFrom, sTo);
                }
            }

            merged.Add((primary.Item with { Probability = totalProb, SecondaryRange = secondaryRange }, totalProb, primary.RrfIndex));
        }

        return merged
            .OrderByDescending(entry => entry.TotalProb)
            .ThenBy(entry => entry.PrimaryRrfIndex)
            .Select(entry => entry.Item)
            .ToList();
    }

    private List<PageSearchItem> DescribePages(List<ChunkHit> pool, string query)
    {
        var pages = index.Pages(pool.Select(hit => hit.Source).ToList()).ToDictionary(page => page.Slug, StringComparer.Ordinal);
        var links = index.Links(pages.Keys).Where(link => link.To != link.From).ToList();
        var existing = index.Pages(links.Select(link => link.To).Distinct(StringComparer.Ordinal).ToList())
            .Select(page => page.Slug)
            .ToHashSet(StringComparer.Ordinal);

        return pool.Select(hit =>
        {
            var page = pages.GetValueOrDefault(hit.Source);
            var slug = page?.Slug ?? hit.Source;
            var linked = links
                .Where(link => link.From == slug && existing.Contains(link.To))
                .Select(link => $"pages/{link.To}.md")
                .Distinct(StringComparer.Ordinal)
                .ToList();
            return new PageSearchItem(
                slug,
                $"pages/{slug}.md",
                hit.LineFrom,
                hit.LineTo,
                page?.Title ?? slug,
                page?.Summary ?? "",
                page?.Updated,
                MatchExcerpt(hit.Text, query, PageMatchLength, PageMatchLead),
                linked,
                null,
                hit.Text);
        }).ToList();
    }

    private List<RawSearchItem> DescribeRaw(IReadOnlyList<ChunkHit> pool, string query, IReadOnlyList<FindClause>? findClauses)
    {
        var sourceIds = pool.Select(hit => hit.Source).Distinct(StringComparer.Ordinal).ToList();
        var sessions = index.RawSessionsById(sourceIds);
        var shortIds = index.ShortIds(sourceIds);
        var zone = _time.LocalTimeZone;

        return pool.Select(hit =>
        {
            var row = sessions.GetValueOrDefault(hit.Source);
            var parts = hit.Source.Split('/');
            var machine = row?.Machine ?? (parts.Length >= 1 ? parts[0] : "");
            var client = row?.Client ?? (parts.Length >= 2 ? parts[1] : "");
            var date = RawTimeRange.FormatSessionDate(hit.TsFrom ?? "", hit.TsTo ?? "", zone)
                ?? (row is null ? null : RawTimeRange.FormatSessionDate(row.Started, row.Ended, zone));
            var project = row is { Cwd.Length: > 0 } ? TranscriptFiles.ProjectName(row.Cwd) : null;
            var title = row is { Title.Length: > 0 } ? row.Title : null;
            var headerText = hit.Ordinal == 0
                ? SearchIndex.RawEmbedPrefix(title ?? "", project)
                : project;
            var matchedTool = findClauses is { Count: > 0 }
                ? FindMatchedToolLine(hit.ToolText, headerText, hit.Text, findClauses)
                : null;
            return new RawSearchItem(
                hit.Source,
                hit.LineFrom,
                hit.LineTo,
                date,
                project,
                title,
                MatchExcerpt(hit.Text, query, RawMatchLength, RawMatchLead, findClauses),
                null,
                hit.Text,
                machine,
                client,
                hit.SessionHits,
                shortIds.GetValueOrDefault(hit.Source),
                matchedTool,
                SecondaryRange: null,
                ToolText: hit.ToolText);
        }).ToList();
    }

    private static string? FindMatchedToolLine(
        string? toolText, string? headerText, string dialogueText, IReadOnlyList<FindClause> clauses)
    {
        if (string.IsNullOrWhiteSpace(toolText) || clauses.Count == 0)
            return null;

        var hasHeader = !string.IsNullOrWhiteSpace(headerText);
        var hasDialogue = !string.IsNullOrWhiteSpace(dialogueText);
        var headerTokens = hasHeader ? IndexText.ExtractUnicode61Tokens(headerText!) : [];
        var dialogueTokens = hasDialogue ? IndexText.ExtractUnicode61Tokens(dialogueText) : [];

        var missingFromBody = new List<int>();
        for (var i = 0; i < clauses.Count; i++)
        {
            var inHeader = hasHeader && ClauseMatchesText(clauses[i], headerText!, headerTokens);
            var inDialogue = hasDialogue && ClauseMatchesText(clauses[i], dialogueText, dialogueTokens);
            if (!inHeader && !inDialogue)
                missingFromBody.Add(i);
        }

        string? bestLine = null;
        var bestMissing = 0;
        var bestClauses = 0;
        var bestExact = 0;

        foreach (var rawLine in toolText.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
                continue;
            var lineTokens = IndexText.ExtractUnicode61Tokens(line);
            var matchedMissing = 0;
            var matchedClauses = 0;
            var exactMatches = 0;
            for (var i = 0; i < clauses.Count; i++)
            {
                var clause = clauses[i];
                if (!ClauseMatchesText(clause, line, lineTokens))
                    continue;
                matchedClauses++;
                if (missingFromBody.Contains(i))
                    matchedMissing++;
                if (clause.ExcerptTerms.Count > 0 && line.Contains(clause.ExcerptTerms[0], StringComparison.OrdinalIgnoreCase))
                    exactMatches++;
            }

            // Only surface a tool line when it satisfies all clauses or supplies a clause absent from header/dialogue.
            if (matchedClauses < clauses.Count && matchedMissing == 0)
                continue;

            if (matchedMissing > bestMissing
                || (matchedMissing == bestMissing && matchedClauses > bestClauses)
                || (matchedMissing == bestMissing && matchedClauses == bestClauses && exactMatches > bestExact))
            {
                bestMissing = matchedMissing;
                bestClauses = matchedClauses;
                bestExact = exactMatches;
                bestLine = line;
            }
        }

        return bestLine is null ? null : IndexText.CollapseWhitespace(bestLine);
    }

    private static bool ClauseMatchesText(FindClause clause, string line, IReadOnlyList<string> lineTokens)
    {
        if (clause.BodyTerms.Count == 0)
            return false;

        // Quoted phrases (single FTS5 phrase without AND) with multiple non-CJK tokens must match consecutively.
        var isSinglePhrase = !clause.NeedsParensInOr && !clause.FtsExpression.Contains(" AND ", StringComparison.Ordinal);
        var isTrailingPrefix = clause.FtsExpression.EndsWith("\"*", StringComparison.Ordinal);

        if (isSinglePhrase && clause.BodyTerms.Count > 1 && clause.BodyTerms.All(t => !ContainsCjk(t)))
            return ContainsConsecutiveTokens(lineTokens, clause.BodyTerms, trailingPrefix: isTrailingPrefix);

        for (var i = 0; i < clause.BodyTerms.Count; i++)
        {
            var term = clause.BodyTerms[i];
            if (ContainsCjk(term))
            {
                if (!line.Contains(term, StringComparison.OrdinalIgnoreCase))
                    return false;
                continue;
            }

            var allowPrefix = isTrailingPrefix && i == clause.BodyTerms.Count - 1;
            var found = false;
            for (var j = 0; j < lineTokens.Count; j++)
            {
                if (allowPrefix
                    ? lineTokens[j].StartsWith(term, StringComparison.OrdinalIgnoreCase)
                    : lineTokens[j].Equals(term, StringComparison.OrdinalIgnoreCase))
                {
                    found = true;
                    break;
                }
            }
            if (!found)
                return false;
        }

        return true;
    }

    private static bool ContainsConsecutiveTokens(IReadOnlyList<string> lineTokens, IReadOnlyList<string> phraseTokens, bool trailingPrefix)
    {
        var count = phraseTokens.Count;
        if (count == 0 || lineTokens.Count < count)
            return false;
        for (var start = 0; start <= lineTokens.Count - count; start++)
        {
            var matched = true;
            for (var k = 0; k < count; k++)
            {
                var allowPrefix = trailingPrefix && k == count - 1;
                var ok = allowPrefix
                    ? lineTokens[start + k].StartsWith(phraseTokens[k], StringComparison.OrdinalIgnoreCase)
                    : lineTokens[start + k].Equals(phraseTokens[k], StringComparison.OrdinalIgnoreCase);
                if (!ok)
                {
                    matched = false;
                    break;
                }
            }
            if (matched)
                return true;
        }
        return false;
    }

    private static bool ContainsCjk(string text)
    {
        foreach (var c in text)
        {
            if (c is (>= '\u3400' and <= '\u9FFF') or (>= '\uF900' and <= '\uFAFF') or (>= '\u3040' and <= '\u30FF') or (>= '\uAC00' and <= '\uD7AF'))
                return true;
        }
        return false;
    }

    internal static string MatchExcerpt(
        string chunkText,
        string query,
        int maxLength = PageMatchLength,
        int lead = PageMatchLead,
        IReadOnlyList<FindClause>? findClauses = null)
    {
        var folded = IndexText.CollapseWhitespace(chunkText);
        if (folded.Length <= maxLength)
            return folded;

        var anchor = FindBestAnchor(folded, query, maxLength, lead, findClauses);
        int start;
        int end;
        if (anchor is { } hit)
        {
            start = Math.Max(0, hit.Start);
            end = Math.Min(folded.Length, start + maxLength);
            if (end == folded.Length)
                start = Math.Max(0, end - maxLength);
            if (start > 0)
                start = SnapStart(folded, start, hit.MustKeepStart);
            if (end < folded.Length)
                end = SnapEnd(folded, end, hit.MustKeepEnd);
        }
        else
        {
            start = 0;
            end = SnapEnd(folded, maxLength, 1);
        }

        var snippet = folded[start..end].Trim();
        var prefix = start > 0 ? "..." : "";
        var suffix = end < folded.Length ? "..." : "";
        return prefix + snippet + suffix;
    }

    private readonly record struct ExcerptAnchor(int Start, int MustKeepStart, int MustKeepEnd);

    private static ExcerptAnchor? FindBestAnchor(
        string folded,
        string query,
        int maxLength,
        int lead,
        IReadOnlyList<FindClause>? findClauses)
    {
        if (findClauses is { Count: >= 1 })
        {
            if (FindMultiClauseWindow(folded, findClauses, maxLength, lead) is { } multi)
                return multi;
        }

        var hit = FindQueryHit(folded, query);
        if (hit >= 0)
            return new ExcerptAnchor(hit - lead, hit, hit + 1);

        // When a transcript chunk matched only via folded tool summaries, anchor to the first `[N tools]` placeholder.
        var toolPlaceholder = ToolPlaceholder().Match(folded);
        if (toolPlaceholder.Success)
            return new ExcerptAnchor(toolPlaceholder.Index - lead, toolPlaceholder.Index, toolPlaceholder.Index + toolPlaceholder.Length);

        return null;
    }

    private static ExcerptAnchor? FindMultiClauseWindow(
        string folded,
        IReadOnlyList<FindClause> clauses,
        int maxLength,
        int lead)
    {
        // Collect occurrences per clause (preferring its highest-specificity matching term), then pick the window
        // covering the most distinct clauses with the tightest span.
        var events = new List<(int Pos, int End, int ClauseIndex)>();
        for (var c = 0; c < clauses.Count; c++)
        {
            var foundAny = false;
            foreach (var term in clauses[c].ExcerptTerms)
            {
                var pos = 0;
                var count = 0;
                while (count < 32 && (pos = folded.IndexOf(term, pos, StringComparison.OrdinalIgnoreCase)) >= 0)
                {
                    events.Add((pos, pos + term.Length, c));
                    pos += Math.Max(1, term.Length);
                    count++;
                    foundAny = true;
                }

                if (foundAny)
                    break;
            }
        }

        if (events.Count == 0)
            return null;

        events.Sort((a, b) => a.Pos != b.Pos ? a.Pos.CompareTo(b.Pos) : a.ClauseIndex.CompareTo(b.ClauseIndex));

        var counts = new int[clauses.Count];
        var distinct = 0;
        var bestDistinct = 0;
        var bestSpan = int.MaxValue;
        var bestFirstPos = 0;
        var bestLastEnd = 0;

        var left = 0;
        for (var right = 0; right < events.Count; right++)
        {
            if (counts[events[right].ClauseIndex]++ == 0)
                distinct++;

            while (left < right && events[right].End - events[left].Pos > maxLength)
            {
                if (--counts[events[left].ClauseIndex] == 0)
                    distinct--;
                left++;
            }

            // Trim redundant duplicate clause hits from the left to tighten the span inside the window.
            while (left < right && counts[events[left].ClauseIndex] > 1)
            {
                counts[events[left].ClauseIndex]--;
                left++;
            }

            var span = events[right].End - events[left].Pos;
            if (distinct > bestDistinct || (distinct == bestDistinct && span < bestSpan))
            {
                bestDistinct = distinct;
                bestSpan = span;
                bestFirstPos = events[left].Pos;
                bestLastEnd = events[right].End;
            }
        }

        var margin = Math.Max(0, (maxLength - bestSpan) / 2);
        var windowStart = bestDistinct >= 2
            ? bestFirstPos - Math.Min(lead, margin)
            : bestFirstPos - lead;
        return new ExcerptAnchor(windowStart, bestFirstPos, Math.Min(folded.Length, bestLastEnd));
    }

    private static int FindQueryHit(string folded, string query)
    {
        var trimmed = IndexText.CollapseWhitespace(query);
        if (trimmed.Length >= 2)
        {
            var direct = folded.IndexOf(trimmed, StringComparison.OrdinalIgnoreCase);
            if (direct >= 0)
                return direct;
        }

        var primary = new List<string>();
        var secondary = new List<string>();
        var token = new StringBuilder();
        var cjkRun = new StringBuilder();

        void FlushToken()
        {
            if (token.Length >= 2)
            {
                var full = token.ToString();
                primary.Add(full);
                if (full.IndexOfAny(['-', '_', '.', '/']) >= 0)
                {
                    foreach (var sub in IndexText.ExtractUnicode61Tokens(full))
                        if (sub.Length >= 2)
                            secondary.Add(sub);
                }
            }
            else if (token.Length == 1)
            {
                secondary.Add(token.ToString());
            }
            token.Clear();
        }

        void FlushCjk()
        {
            if (cjkRun.Length == 0)
                return;
            var run = cjkRun.ToString();
            if (run.Length >= 2)
            {
                primary.Add(run);
                for (var i = 0; i + 1 < run.Length; i++)
                    secondary.Add(run.Substring(i, 2));
            }
            else
            {
                secondary.Add(run);
            }
            cjkRun.Clear();
        }

        foreach (var c in trimmed)
        {
            if (IndexText.IsCjk(c))
            {
                FlushToken();
                cjkRun.Append(c);
            }
            else if (char.IsLetterOrDigit(c) || c is '-' or '_' or '.' or '/')
            {
                FlushCjk();
                token.Append(c);
            }
            else
            {
                FlushToken();
                FlushCjk();
            }
        }
        FlushToken();
        FlushCjk();

        foreach (var term in primary.Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(t => t.Length))
        {
            var index = folded.IndexOf(term, StringComparison.OrdinalIgnoreCase);
            if (index >= 0)
                return index;
        }

        foreach (var term in secondary.Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(t => t.Length))
        {
            var index = folded.IndexOf(term, StringComparison.OrdinalIgnoreCase);
            if (index >= 0)
                return index;
        }

        return -1;
    }

    private static int SnapStart(string text, int start, int maxStart)
    {
        if (char.IsLowSurrogate(text[start]))
            start++;
        if (start > 0 && IsAsciiWord(text[start]) && IsAsciiWord(text[start - 1]))
        {
            var space = text.IndexOf(' ', start, Math.Min(15, text.Length - start));
            if (space > start && space + 1 <= maxStart)
                return space + 1;
        }
        return start;
    }

    private static int SnapEnd(string text, int end, int minEnd)
    {
        if (end < text.Length && char.IsHighSurrogate(text[end - 1]))
            end--;
        if (end < text.Length && IsAsciiWord(text[end - 1]) && IsAsciiWord(text[end]))
        {
            var lookback = Math.Min(15, end - minEnd);
            if (lookback > 0)
            {
                var space = text.LastIndexOf(' ', end - 1, lookback);
                if (space >= minEnd)
                    return space;
            }
        }
        return end;
    }

    private static bool IsAsciiWord(char c) => char.IsAsciiLetterOrDigit(c);

    [GeneratedRegex(@"\[\d+ tools?\]", RegexOptions.CultureInvariant)]
    private static partial Regex ToolPlaceholder();

    [GeneratedRegex(@"^\[\d+ tools?\]$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex StandaloneToolPlaceholder();
}
