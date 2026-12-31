namespace TacitContext.Core.Search;

/// <summary>
/// A piece of a transcript as it is indexed, searched and returned. Lines are 1-based source file lines.
/// <see cref="Text"/> carries the chunk's own dialogue and folded tool placeholders (never synthetic context prefixes),
/// <see cref="ContextPrefix"/> carries any synthetic carry-tail or continuation user anchor,
/// <see cref="EmbedText"/> holds pure dialogue for vector embeddings and FTS5 <c>dialogue</c> indexing,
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
    string? ContextPrefix = null);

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

    // A line longer than a piece is cut into near-equal parts so no tiny tail is left alone.
    // Within the lookback window before the target cut, prefer CJK sentence-end punctuation > CJK pause punctuation >
    // ASCII space; cut after CJK punctuation (absorbing trailing closing quotes/brackets within max) and keep UTF-16
    // surrogate pairs intact.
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
                if (IsCjkSentenceEnd(c))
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
            var cutAtSpace = false;
            var cjkBreak = sentenceEnd >= 0 ? sentenceEnd : pause;
            if (cjkBreak >= 0)
            {
                end = cjkBreak + 1;
                while (end < hardCap && IsClosingQuoteOrBracket(line[end]))
                    end++;
            }
            else if (space > start)
            {
                end = space;
                cutAtSpace = true;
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
            if (cutAtSpace)
            {
                while (start < line.Length && line[start] == ' ')
                    start++;
            }
        }

        if (start < line.Length)
            yield return line[start..];
    }
}
