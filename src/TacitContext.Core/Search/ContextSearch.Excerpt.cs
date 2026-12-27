using System.Text;
using System.Text.RegularExpressions;
using TacitContext.Core.Index;

namespace TacitContext.Core.Search;

/// <summary>Snippet anchoring and word-boundary truncation shared by page and raw search cards.</summary>
internal sealed partial class ContextSearch
{
    private readonly record struct ExcerptAnchor(int Start, int MustKeepStart, int MustKeepEnd);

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
}
