using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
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
/// Raw pool/merge/tool helpers live in <c>ContextSearch.Raw.cs</c>; snippet excerpting lives in <c>ContextSearch.Excerpt.cs</c>.
/// </summary>
internal sealed partial class ContextSearch(
    SearchIndex index,
    Embed embed,
    Decide decide,
    double abstainThreshold = ContextSearch.DefaultAbstain,
    TimeProvider? time = null,
    string? queryPrefix = null,
    bool hasEmbedding = true,
    bool hasDecision = true)
{
    public const double DefaultAbstain = 0.85;
    public const int DefaultFindLimit = 10;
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
    public const string UnrankedNotConfigured = "Note: unranked (decision model not configured).";
    public const string FullTextOnly = "Note: full-text only (embedding model unavailable).";
    public const string FullTextOnlyNotConfigured = "Note: full-text only (embedding model not configured).";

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
        var pool = BestPerSource(index.SearchPages(query, vector, Candidates)).Take(PoolSize).ToList();
        if (pool.Count == 0)
            return new PageSearchAnswer([], 0, notes);

        var items = DescribePages(pool, query);
        IReadOnlyDictionary<string, double>? probabilities = null;
        if (!hasDecision)
        {
            notes.Add(UnrankedNotConfigured);
        }
        else
        {
            var options = BuildOptions(items, PageOption);
            probabilities = await decide(query, PageInstructions, options, cancellationToken);
            if (probabilities is null)
                notes.Add(Unranked);
        }

        if (probabilities is null)
            return new PageSearchAnswer(items.Take(limit).ToList(), items.Count, notes);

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
        IReadOnlyDictionary<string, double>? probabilities = null;
        if (!hasDecision)
        {
            notes.Add(UnrankedNotConfigured);
        }
        else
        {
            var choiceOptions = BuildOptions(items, RawOption);
            probabilities = await decide(query, RawInstructions, choiceOptions, cancellationToken);
            if (probabilities is null)
                notes.Add(Unranked);
        }

        if (probabilities is null)
        {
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
        if (!hasEmbedding)
        {
            notes.Add(FullTextOnlyNotConfigured);
            return null;
        }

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

    // Hits come best first; a source keeps its best chunk.
    private static List<ChunkHit> BestPerSource(IReadOnlyList<ChunkHit> hits)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return hits.Where(hit => seen.Add(hit.Source)).ToList();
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
}
