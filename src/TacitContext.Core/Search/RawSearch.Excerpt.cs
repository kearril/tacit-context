using System.Text.RegularExpressions;
using TacitContext.Core.Index;

namespace TacitContext.Core.Search;

/// <summary>Snippet anchoring and word-boundary truncation for raw search cards.</summary>
internal sealed partial class RawSearch
{
    private readonly record struct ExcerptAnchor(int Start, int MustKeepStart, int MustKeepEnd);

    private readonly record struct ExcerptTerm(string Text, bool RequireAsciiWordBounds);

    private static readonly HashSet<string> NaturalExcerptStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "about", "an", "and", "are", "as", "at", "be", "been", "being", "but", "by",
        "can", "could", "did", "do", "does", "for", "from", "had", "has", "have", "he",
        "her", "here", "him", "his", "how", "i", "if", "in", "into", "is", "it", "its",
        "me", "my", "no", "not", "of", "on", "or", "our", "she", "should", "so", "that",
        "the", "their", "them", "then", "there", "these", "they", "this", "to", "us",
        "was", "we", "were", "what", "when", "where", "which", "who", "why", "will",
        "with", "would", "you", "your",
    };

    internal static string MatchExcerpt(
        string chunkText,
        string query,
        int maxLength = RawMatchLength,
        int lead = RawMatchLead,
        IReadOnlyList<FindClause>? findClauses = null,
        bool allowToolPlaceholder = false)
    {
        var folded = IndexText.CollapseWhitespace(chunkText);
        if (folded.Length <= maxLength)
            return folded;

        var anchor = FindBestAnchor(folded, query, maxLength, lead, findClauses, allowToolPlaceholder);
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
        IReadOnlyList<FindClause>? findClauses,
        bool allowToolPlaceholder)
    {
        if (findClauses is { Count: >= 1 })
        {
            if (FindMultiClauseWindow(folded, findClauses, maxLength, lead) is { } multi)
                return multi;

            // Lexical queries never fall back to natural-language tokenization; only anchor to `[N tools]`
            // when a tool summary line actually matched.
            if (allowToolPlaceholder)
            {
                var toolPlaceholder = ToolPlaceholder().Match(folded);
                if (toolPlaceholder.Success)
                    return new ExcerptAnchor(toolPlaceholder.Index - lead, toolPlaceholder.Index, toolPlaceholder.Index + toolPlaceholder.Length);
            }

            return null;
        }

        var trimmed = IndexText.CollapseWhitespace(query);
        if (trimmed.Length >= 2 && !IsPureAsciiWord(trimmed) && FindDirectMatch(folded, trimmed) is { } direct)
            return new ExcerptAnchor(direct - lead, direct, Math.Min(folded.Length, direct + trimmed.Length));

        var terms = ExtractNaturalExcerptTerms(trimmed);
        if (terms.Count > 0 && FindNaturalTermWindow(folded, terms, maxLength, lead) is { } natural)
            return natural;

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
        var events = new List<(int Pos, int End, int GroupIndex)>();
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

        return SelectDensestWindow(folded.Length, events, clauses.Count, maxLength, lead);
    }

    private static List<ExcerptTerm> ExtractNaturalExcerptTerms(string query)
    {
        var kept = new List<ExcerptTerm>();
        var keptSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var all = new List<ExcerptTerm>();
        var allSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        static void AddTerm(List<ExcerptTerm> list, HashSet<string> seen, string text, bool requireAsciiBounds)
        {
            if (text.Length > 0 && seen.Add(text))
                list.Add(new ExcerptTerm(text, requireAsciiBounds));
        }

        foreach (var (run, isCjk) in IndexText.Runs(query))
        {
            if (isCjk)
            {
                foreach (var item in IndexText.Bigrams(run))
                {
                    AddTerm(kept, keptSeen, item, requireAsciiBounds: false);
                    AddTerm(all, allSeen, item, requireAsciiBounds: false);
                }
                continue;
            }

            foreach (var token in IndexText.ExtractUnicode61Tokens(run))
            {
                var asciiWord = IsPureAsciiWord(token);
                AddTerm(all, allSeen, token, asciiWord);
                if (asciiWord && (token.Length == 1 || NaturalExcerptStopWords.Contains(token)))
                    continue;
                AddTerm(kept, keptSeen, token, asciiWord);
            }
        }

        return kept.Count > 0 ? kept : all;
    }

    private static ExcerptAnchor? FindNaturalTermWindow(
        string folded,
        IReadOnlyList<ExcerptTerm> terms,
        int maxLength,
        int lead)
    {
        var events = new List<(int Pos, int End, int GroupIndex)>();
        for (var i = 0; i < terms.Count; i++)
        {
            var term = terms[i];
            var pos = 0;
            var count = 0;
            while (count < 32 && (pos = folded.IndexOf(term.Text, pos, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                var end = pos + term.Text.Length;
                if (!term.RequireAsciiWordBounds || HasAsciiWordBoundaries(folded, pos, end))
                {
                    events.Add((pos, end, i));
                    count++;
                }
                pos += Math.Max(1, term.Text.Length);
            }
        }

        return SelectDensestWindow(folded.Length, events, terms.Count, maxLength, lead);
    }

    private static ExcerptAnchor? SelectDensestWindow(
        int textLength,
        List<(int Pos, int End, int GroupIndex)> events,
        int groupCount,
        int maxLength,
        int lead)
    {
        if (events.Count == 0)
            return null;

        events.Sort((a, b) => a.Pos != b.Pos ? a.Pos.CompareTo(b.Pos) : a.GroupIndex.CompareTo(b.GroupIndex));

        var counts = new int[groupCount];
        var distinct = 0;
        var bestDistinct = 0;
        var bestSpan = int.MaxValue;
        var bestFirstPos = 0;
        var bestLastEnd = 0;

        var left = 0;
        for (var right = 0; right < events.Count; right++)
        {
            if (counts[events[right].GroupIndex]++ == 0)
                distinct++;

            while (left < right && events[right].End - events[left].Pos > maxLength)
            {
                if (--counts[events[left].GroupIndex] == 0)
                    distinct--;
                left++;
            }

            // Trim redundant duplicate hits from the left to tighten the span inside the window.
            while (left < right && counts[events[left].GroupIndex] > 1)
            {
                counts[events[left].GroupIndex]--;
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
        return new ExcerptAnchor(windowStart, bestFirstPos, Math.Min(textLength, bestLastEnd));
    }

    private static int? FindDirectMatch(string folded, string phrase)
    {
        var needStartBound = IsAsciiWord(phrase[0]);
        var needEndBound = IsAsciiWord(phrase[^1]);
        var pos = 0;
        while ((pos = folded.IndexOf(phrase, pos, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            var end = pos + phrase.Length;
            var startOk = !needStartBound || pos == 0 || !IsAsciiWord(folded[pos - 1]);
            var endOk = !needEndBound || end >= folded.Length || !IsAsciiWord(folded[end]);
            if (startOk && endOk)
                return pos;
            pos++;
        }
        return null;
    }

    private static bool HasAsciiWordBoundaries(string text, int start, int end) =>
        (start == 0 || !IsAsciiWord(text[start - 1]))
        && (end >= text.Length || !IsAsciiWord(text[end]));

    private static bool IsPureAsciiWord(string text)
    {
        if (text.Length == 0)
            return false;
        foreach (var c in text)
        {
            if (!IsAsciiWord(c))
                return false;
        }
        return true;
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
