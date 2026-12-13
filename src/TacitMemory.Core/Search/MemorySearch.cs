using System.Globalization;
using System.Text;

namespace TacitMemory.Core.Search;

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
            text.Append(MemorySearch.NoMemory).Append('\n');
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

internal sealed record RawSearchItem(ChunkHit Chunk, string? RawTitle, double? Probability);

internal sealed record RawSearchAnswer(IReadOnlyList<RawSearchItem> Items, IReadOnlyList<string> Notes)
{
    public string Render()
    {
        var text = new StringBuilder();
        if (Items.Count == 0)
            text.Append(MemorySearch.NoMemory).Append('\n');
        foreach (var item in Items)
        {
            if (text.Length > 0)
                text.Append('\n');
            var month = item.Chunk.Source.Split('/')[2];
            var suffix = item.RawTitle is { Length: > 0 } title ? $" — {title}" : "";
            text.Append(CultureInfo.InvariantCulture, $"[raw transcript, {month}] raw:{item.Chunk.Source}#L{item.Chunk.LineFrom}-{item.Chunk.LineTo}{suffix}\n");
            text.Append(item.Chunk.Text.TrimEnd()).Append('\n');
        }

        if (Notes.Count > 0)
            text.Append('\n').Append(string.Join('\n', Notes)).Append('\n');
        return text.ToString();
    }
}

/// <summary>
/// Independent search pipelines for pages and raw transcripts. Each runs FTS5 + embedding RRF recall over its own layer,
/// keeps the best chunk per source (up to 16 candidates), and asks the decision model in one choice question with "none".
/// Without the embedding model it searches full text only; without the decision model it returns the RRF order unranked.
/// </summary>
internal sealed class MemorySearch(SearchIndex index, Embed embed, Decide decide, double abstainThreshold = MemorySearch.DefaultAbstain)
{
    public const double DefaultAbstain = 0.85;
    private const double MinOption = 0.01;
    private const int PoolSize = 16;
    private const int Candidates = 30;
    private const int MatchLength = 240;
    private const int MatchLead = 80;

    public const string NoMemory = "No relevant memory.";
    public const string Unranked = "Note: unranked (decision model unavailable).";
    public const string FullTextOnly = "Note: full-text only (embedding model unavailable).";

    private const string Instructions =
        "The state is a question to a personal memory. Each option is a stored excerpt. Choose the excerpt that best helps "
        + "answer the question. If no excerpt helps, choose none.";

    private const string NoneText = "None of the excerpts helps answer the question.";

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
        if (await decide(query, Instructions, options, cancellationToken) is not { } probabilities)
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

    public async Task<RawSearchAnswer> SearchRawAsync(string query, int limit, CancellationToken cancellationToken)
    {
        if (ValidateQuery(query, limit) is { } problem)
            throw new ArgumentException(problem, nameof(query));

        var notes = new List<string>();
        var vector = await EmbedQueryAsync(query, notes, cancellationToken);
        var pool = BestPerSource(index.Search(Layers.Raw, query, vector, Candidates)).Take(PoolSize).ToList();
        if (pool.Count == 0)
            return new RawSearchAnswer([], notes);

        var rawTitles = index.RawTitles(pool.Select(hit => hit.Source).Distinct(StringComparer.Ordinal).ToList());
        var items = pool.Select(hit => new RawSearchItem(hit, rawTitles.GetValueOrDefault(hit.Source), null)).ToList();
        var options = BuildOptions(items, RawOption);
        if (await decide(query, Instructions, options, cancellationToken) is not { } probabilities)
        {
            notes.Add(Unranked);
            return new RawSearchAnswer(items.Take(limit).ToList(), notes);
        }

        if (probabilities.GetValueOrDefault("none") >= abstainThreshold)
            return new RawSearchAnswer([], notes);

        var kept = items
            .Select((item, i) => item with { Probability = probabilities.GetValueOrDefault(Key(i)) })
            .Where(item => item.Probability >= MinOption)
            .OrderByDescending(item => item.Probability)
            .Take(limit)
            .ToList();
        return new RawSearchAnswer(kept, notes);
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

    private static string RawOption(RawSearchItem item) =>
        item.RawTitle is { Length: > 0 } title ? $"[raw {item.Chunk.Source}] {title}\n{item.Chunk.Text}"
        : $"[raw {item.Chunk.Source}]\n{item.Chunk.Text}";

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
                MatchExcerpt(hit.Text, query),
                linked,
                null,
                hit.Text);
        }).ToList();
    }

    internal static string MatchExcerpt(string chunkText, string query)
    {
        var folded = CollapseWhitespace(chunkText);
        if (folded.Length <= MatchLength)
            return folded;

        var hit = FindQueryHit(folded, query);
        int start;
        int end;
        if (hit >= 0)
        {
            start = Math.Max(0, hit - MatchLead);
            end = Math.Min(folded.Length, start + MatchLength);
            if (end == folded.Length)
                start = Math.Max(0, end - MatchLength);
            if (start > 0)
                start = SnapStart(folded, start, hit);
            if (end < folded.Length)
                end = SnapEnd(folded, end, hit + 1);
        }
        else
        {
            start = 0;
            end = SnapEnd(folded, MatchLength, 1);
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
            if (IsCjk(c))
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

    private static bool IsCjk(char c) =>
        CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.OtherLetter
        && c is (>= '\u3040' and <= '\u30FF') or (>= '\u3400' and <= '\u4DBF') or (>= '\u4E00' and <= '\u9FFF')
            or (>= '\uAC00' and <= '\uD7AF') or (>= '\uF900' and <= '\uFAFF');
}
