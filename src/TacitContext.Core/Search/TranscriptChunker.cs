namespace TacitContext.Core.Search;

/// <summary>
/// A piece of a transcript as it is indexed, searched and returned. Lines are 1-based source file lines.
/// <see cref="Text"/> carries the chunk's own dialogue and folded tool placeholders (never synthetic context prefixes),
/// <see cref="ContextPrefix"/> carries any synthetic carry-tail or continuation user anchor,
/// <see cref="EmbedText"/> holds pure dialogue with role labels for vector embeddings,
/// <see cref="DialogueFtsText"/> holds pure dialogue with standard <c>user:</c>/<c>assistant:</c> prefixes stripped for
/// FTS5 <c>dialogue</c> indexing (preserving non-standard speaker names),
/// <see cref="ToolText"/> holds deduplicated, bounded tool summaries for FTS5 and inline tool-hit display, and
/// <see cref="TsFrom"/>/<see cref="TsTo"/> record exact chunk-level UTC timestamps.
/// </summary>
internal sealed record Chunk(
    string Text,
    int? LineFrom = null,
    int? LineTo = null,
    string? EmbedText = null,
    string? ToolText = null,
    string? TsFrom = null,
    string? TsTo = null,
    string? ContextPrefix = null,
    string? DialogueFtsText = null);

/// <summary>One deterministic logical conversation exchange (user -> tools -> assistant) stored in raw_exchanges.</summary>
internal sealed record RawExchange(
    int Turn,
    int LineFrom,
    int LineTo,
    string Ts,
    string? UserPreview,
    string? AssistantPreview,
    int AssistantChars,
    int ToolCount);

/// <summary>Chunks and deterministic exchange metadata produced from one transcript.</summary>
internal sealed record TranscriptChunkResult(
    List<Chunk> Chunks,
    List<RawExchange> Exchanges);

/// <summary>
/// Shared text-splitting helpers for <see cref="TranscriptChunker"/>; exchange-aware transcript chunking lives in
/// <c>TranscriptChunker.Exchanges.cs</c>.
/// </summary>
internal static partial class TranscriptChunker
{
    /// <summary>Packs paragraphs, then lines, into pieces of at most <paramref name="max"/> characters; cuts a longer line.</summary>
    private static IEnumerable<string> Split(string text, int max)
    {
        if (text.Length <= max)
        {
            yield return text;
            yield break;
        }

        var current = new List<string>();
        var length = 0;
        foreach (var unit in Units(text, max))
        {
            var separator = current.Count == 0 ? 0 : unit.Separator.Length;
            if (current.Count > 0 && length + separator + unit.Text.Length > max)
            {
                yield return string.Concat(current).Trim();
                current.Clear();
                length = 0;
                separator = 0;
            }

            current.Add(current.Count == 0 ? unit.Text : unit.Separator + unit.Text);
            length += separator + unit.Text.Length;
        }

        if (current.Count > 0)
            yield return string.Concat(current).Trim();
    }

    private static IEnumerable<(string Text, string Separator)> Units(string text, int max)
    {
        foreach (var paragraph in text.Split("\n\n"))
        {
            if (paragraph.Length <= max)
            {
                yield return (paragraph, "\n\n");
                continue;
            }

            var first = true;
            foreach (var line in paragraph.Split('\n'))
            {
                foreach (var piece in Cut(line, max))
                {
                    yield return (piece, first ? "\n\n" : "\n");
                    first = false;
                }
            }
        }
    }

    internal static bool IsCjkSentenceEnd(char c) => c is '。' or '！' or '？' or '；';

    internal static bool IsCjkPause(char c) => c is '，' or '、' or '：';

    internal static bool IsCjkBreakPunctuation(char c) => IsCjkSentenceEnd(c) || IsCjkPause(c);

    internal static bool IsClosingQuoteOrBracket(char c) => c is '”' or '’' or '」' or '』' or '）' or '】' or '》';

    internal static bool IsSentenceClosingQuote(char c) => c is '"' or '\'' or ')' or ']' || IsClosingQuoteOrBracket(c);

    /// <summary>
    /// Returns true when <paramref name="text"/>[<paramref name="index"/>] is a CJK or English sentence-ending
    /// punctuation mark, rejecting decimal/identifier dots, ellipses (<c>...</c>), line/space-prefixed Markdown
    /// numbered list markers (<c>1. </c>), and common abbreviations (<c>e.g.</c>, <c>i.e.</c>, <c>vs.</c>).
    /// </summary>
    internal static bool IsSentenceEndAt(string text, int index)
    {
        var c = text[index];
        if (IsCjkSentenceEnd(c))
            return true;
        if (c is not ('.' or '?' or '!'))
            return false;

        if (c == '.' && ((index > 0 && text[index - 1] == '.') || (index + 1 < text.Length && text[index + 1] == '.')))
            return false;

        var after = index + 1;
        while (after < text.Length && IsSentenceClosingQuote(text[after]))
            after++;
        if (after < text.Length && !char.IsWhiteSpace(text[after]))
            return false;

        if (c == '.' && (IsNumberedListMarker(text, index) || IsCommonAbbreviation(text, index)))
            return false;

        return true;
    }

    private static bool IsNumberedListMarker(string text, int dotIndex)
    {
        var d = dotIndex - 1;
        while (d >= 0 && char.IsAsciiDigit(text[d]))
            d--;
        // At least one digit immediately before '.', preceded by start-of-string or whitespace (so "HTTP/2. Next" is not treated as a list).
        return d < dotIndex - 1 && (d < 0 || char.IsWhiteSpace(text[d]));
    }

    private static bool IsCommonAbbreviation(string text, int dotIndex) =>
        MatchesAbbreviation(text, dotIndex, "e.g")
        || MatchesAbbreviation(text, dotIndex, "i.e")
        || MatchesAbbreviation(text, dotIndex, "vs");

    private static bool MatchesAbbreviation(string text, int dotIndex, string abbr)
    {
        var start = dotIndex - abbr.Length;
        if (start < 0)
            return false;
        if (start > 0 && char.IsAsciiLetter(text[start - 1]))
            return false;
        return text.AsSpan(start, abbr.Length).Equals(abbr.AsSpan(), StringComparison.OrdinalIgnoreCase);
    }

    // A line longer than a piece is cut into near-equal parts so no tiny tail is left alone.
    // Within the lookback window before the target cut, prefer CJK/English sentence-end punctuation > CJK pause
    // punctuation > ASCII space; absorb trailing closing quotes/brackets within max, skip trailing spaces after
    // English sentence ends or space cuts, and keep UTF-16 surrogate pairs intact.
    internal static IEnumerable<string> Cut(string line, int max)
    {
        var start = 0;
        while (line.Length - start > max)
        {
            var remaining = line.Length - start;
            var target = start + (int)Math.Ceiling(remaining / Math.Ceiling(remaining / (double)max));
            var lookback = Math.Min(max / 4, target - start);
            var windowStart = target - lookback;

            var sentenceEnd = -1;
            var pause = -1;
            var space = -1;
            for (var i = target - 1; i >= windowStart; i--)
            {
                var c = line[i];
                if (IsSentenceEndAt(line, i))
                {
                    sentenceEnd = i;
                    break;
                }
                if (pause < 0 && IsCjkPause(c))
                    pause = i;
                else if (space < 0 && c == ' ' && i > start)
                    space = i;
            }

            var hardCap = Math.Min(line.Length, start + max);
            int end;
            var skipTrailingSpaces = false;
            if (sentenceEnd >= 0)
            {
                var isCjkEnd = IsCjkSentenceEnd(line[sentenceEnd]);
                end = sentenceEnd + 1;
                while (end < hardCap && (isCjkEnd ? IsClosingQuoteOrBracket(line[end]) : IsSentenceClosingQuote(line[end])))
                    end++;
                skipTrailingSpaces = !isCjkEnd;
            }
            else if (pause >= 0)
            {
                end = pause + 1;
                while (end < hardCap && IsClosingQuoteOrBracket(line[end]))
                    end++;
            }
            else if (space > start)
            {
                end = space;
                skipTrailingSpaces = true;
            }
            else
            {
                end = target;
            }

            if (end > start && char.IsHighSurrogate(line[end - 1]))
                end--;
            if (end <= start)
                end = Math.Min(line.Length, start + (char.IsHighSurrogate(line[start]) && start + 1 < line.Length ? 2 : 1));

            yield return line[start..end];
            start = end;
            if (skipTrailingSpaces)
            {
                while (start < line.Length && line[start] == ' ')
                    start++;
            }
        }

        if (start < line.Length)
            yield return line[start..];
    }
}
