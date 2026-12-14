using System.Globalization;
using System.Text;
using TacitContext.Core.Index;
using TacitContext.Core.Transcripts;

namespace TacitContext.Core.Search;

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

/// <summary>Optional pre-filters and mode flags for searching raw transcripts.</summary>
internal sealed record RawSearchOptions(
    string? Machine = null,
    string? Client = null,
    string? Cwd = null,
    string? Since = null,
    string? Until = null,
    bool Fast = false);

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
    string Client);

internal sealed record RawSearchAnswer(IReadOnlyList<RawSearchItem> Items, int TotalMatches, IReadOnlyList<string> Notes)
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
                ? $"raw:{item.Source}#L{from}-{to}"
                : $"raw:{item.Source}";
            var contextParts = new List<string>(2);
            if (item.Date is { Length: > 0 } date)
                contextParts.Add(date);
            if (item.Project is { Length: > 0 } project)
                contextParts.Add(project);
            var context = contextParts.Count > 0 ? $"  ({string.Join(" · ", contextParts)})" : "";
            var title = item.Title is { Length: > 0 } t ? $"  {t}" : "";
            text.Append(CultureInfo.InvariantCulture, $"{i + 1}. {location}{context}{title}\n");
            text.Append(CultureInfo.InvariantCulture, $"   Match: {item.Match}\n");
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
/// reranking. Raw transcripts support SQL pre-filtering, a pure-lexical --fast mode (zero model calls), and the full
/// pipeline with dated transcript excerpts and temporal-preference Decision instructions.
/// </summary>
internal sealed class ContextSearch(
    SearchIndex index,
    Embed embed,
    Decide decide,
    double abstainThreshold = ContextSearch.DefaultAbstain,
    TimeProvider? time = null)
{
    public const double DefaultAbstain = 0.85;
    private const double MinOption = 0.01;
    private const int PoolSize = 16;
    private const int Candidates = 30;
    private const int PageMatchLength = 240;
    private const int PageMatchLead = 80;
    private const int RawMatchLength = 320;
    private const int RawMatchLead = 100;

    public const string NoContext = "No relevant context.";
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

        if (options?.Fast == true)
        {
            var (fastHits, fastTotal) = index.SearchRawFast(query, filter, limit);
            if (fastHits.Count == 0)
                return new RawSearchAnswer([], 0, []);
            return new RawSearchAnswer(DescribeRaw(fastHits, query), fastTotal, []);
        }

        var notes = new List<string>();
        var vector = await EmbedQueryAsync(query, notes, cancellationToken);
        var pool = BestPerSource(index.SearchRaw(query, vector, filter, Candidates)).Take(PoolSize).ToList();
        if (pool.Count == 0)
            return new RawSearchAnswer([], 0, notes);

        var items = DescribeRaw(pool, query);
        var choiceOptions = BuildOptions(items, RawOption);
        if (await decide(query, RawInstructions, choiceOptions, cancellationToken) is not { } probabilities)
        {
            notes.Add(Unranked);
            return new RawSearchAnswer(items.Take(limit).ToList(), items.Count, notes);
        }

        if (probabilities.GetValueOrDefault("none") >= abstainThreshold)
            return new RawSearchAnswer([], 0, notes);

        var matched = items
            .Select((item, i) => item with { Probability = probabilities.GetValueOrDefault(Key(i)) })
            .Where(item => item.Probability >= MinOption)
            .OrderByDescending(item => item.Probability)
            .ToList();
        return new RawSearchAnswer(matched.Take(limit).ToList(), matched.Count, notes);
    }

    private async Task<float[]?> EmbedQueryAsync(string query, List<string> notes, CancellationToken cancellationToken)
    {
        // A vector of another length than the stored ones (the model changed, vectors not refilled yet) matches nothing.
        var vector = await embed([query], cancellationToken) is [{ Length: > 0 } first] && (index.Dimensions ?? first.Length) == first.Length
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
        return $"[raw {string.Join(" | ", meta)}]{title}\n{item.ChunkText}";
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

    private List<RawSearchItem> DescribeRaw(IReadOnlyList<ChunkHit> pool, string query)
    {
        var sessions = index.RawSessionsById(pool.Select(hit => hit.Source).Distinct(StringComparer.Ordinal).ToList());
        var zone = _time.LocalTimeZone;

        return pool.Select(hit =>
        {
            var row = sessions.GetValueOrDefault(hit.Source);
            var parts = hit.Source.Split('/');
            var machine = row?.Machine ?? (parts.Length >= 1 ? parts[0] : "");
            var client = row?.Client ?? (parts.Length >= 2 ? parts[1] : "");
            var date = row is null ? null : RawTimeRange.FormatSessionDate(row.Started, row.Ended, zone);
            var project = row is { Cwd.Length: > 0 } ? TranscriptFiles.ProjectName(row.Cwd) : null;
            var title = row is { Title.Length: > 0 } ? row.Title : null;
            return new RawSearchItem(
                hit.Source,
                hit.LineFrom,
                hit.LineTo,
                date,
                project,
                title,
                MatchExcerpt(hit.Text, query, RawMatchLength, RawMatchLead),
                null,
                hit.Text,
                machine,
                client);
        }).ToList();
    }

    internal static string MatchExcerpt(string chunkText, string query, int maxLength = PageMatchLength, int lead = PageMatchLead)
    {
        var folded = CollapseWhitespace(chunkText);
        if (folded.Length <= maxLength)
            return folded;

        var hit = FindQueryHit(folded, query);
        int start;
        int end;
        if (hit >= 0)
        {
            start = Math.Max(0, hit - lead);
            end = Math.Min(folded.Length, start + maxLength);
            if (end == folded.Length)
                start = Math.Max(0, end - maxLength);
            if (start > 0)
                start = SnapStart(folded, start, hit);
            if (end < folded.Length)
                end = SnapEnd(folded, end, hit + 1);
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

    private static string CollapseWhitespace(string text)
    {
        var output = new StringBuilder(text.Length);
        var inSpace = true;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                if (!inSpace)
                {
                    output.Append(' ');
                    inSpace = true;
                }
            }
            else
            {
                output.Append(c);
                inSpace = false;
            }
        }

        if (output.Length > 0 && output[^1] == ' ')
            output.Length--;
        return output.ToString();
    }

    private static int FindQueryHit(string folded, string query)
    {
        var trimmed = CollapseWhitespace(query);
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
                primary.Add(token.ToString());
            else if (token.Length == 1)
                secondary.Add(token.ToString());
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

        foreach (var term in secondary.Distinct(StringComparer.OrdinalIgnoreCase))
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
}
