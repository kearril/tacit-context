using TacitContext.Core.Documents;

namespace TacitContext.Core.Search;

/// <summary>
/// A piece of a page or transcript as it is searched and returned. Lines are 1-based source file lines.
/// For raw transcripts, <see cref="Text"/> carries folded tool placeholders for display/decision,
/// <see cref="EmbedText"/> holds pure dialogue for vector embeddings, <see cref="ToolText"/> holds
/// deduplicated, bounded tool summaries for FTS5 and inline tool-hit display, and <see cref="TsFrom"/>/<see cref="TsTo"/>
/// record exact chunk-level UTC timestamps.
/// </summary>
internal sealed record Chunk(
    string Text,
    int? LineFrom = null,
    int? LineTo = null,
    string? EmbedText = null,
    string? ToolText = null,
    string? TsFrom = null,
    string? TsTo = null);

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
/// Cuts pages and transcripts into the pieces search returns whole. A short page is one piece; a long one is cut at its
/// sections, and a long section at paragraph or line boundaries while preserving 1-based original file line numbers.
/// Raw transcript chunking lives in <c>Chunker.Raw.cs</c>.
/// </summary>
internal static partial class Chunker
{
    private const int WholePage = 2000;
    private const int MaxPiece = 1500;

    public static List<Chunk> Page(string text)
    {
        var lines = Markdown.Lines(text);
        var lineCount = Markdown.LineCount(lines);
        var start = Markdown.ReadFrontMatter(lines).BodyStart;
        if (TrimRange(lines, start, lineCount) is not { } whole)
            return [];

        var body = JoinSlice(lines, whole.From, whole.To);
        if (body.Length <= WholePage)
            return [new Chunk(body, whole.From + 1, whole.To)];

        var sections = Markdown.Sections(lines, start, lineCount, level: 2);
        var chunks = new List<Chunk>();
        var preambleEnd = sections.Count > 0 ? sections[0].Line : lineCount;
        AppendSegment(chunks, lines, start, preambleEnd);
        foreach (var section in sections)
            AppendSegment(chunks, lines, section.Line, section.To);
        return chunks;
    }

    private static void AppendSegment(List<Chunk> chunks, string[] lines, int from, int to)
    {
        if (TrimRange(lines, from, to) is not { } range)
            return;
        var text = JoinSlice(lines, range.From, range.To);
        if (text.Length <= MaxPiece)
        {
            chunks.Add(new Chunk(text, range.From + 1, range.To));
            return;
        }

        chunks.AddRange(SplitWithLines(lines, range.From, range.To, MaxPiece));
    }

    private static (int From, int To)? TrimRange(IReadOnlyList<string> lines, int from, int to)
    {
        while (from < to && lines[from].Trim().Length == 0)
            from++;
        while (to > from && lines[to - 1].Trim().Length == 0)
            to--;
        return from < to ? (from, to) : null;
    }

    private static string JoinSlice(IReadOnlyList<string> lines, int from, int to) =>
        string.Join('\n', lines.Skip(from).Take(to - from).Select(line => line.TrimEnd())).Trim();

    private static IEnumerable<Chunk> SplitWithLines(IReadOnlyList<string> lines, int from, int to, int max)
    {
        var current = new List<string>();
        var length = 0;
        var lineFrom = 0;
        var lineTo = 0;

        foreach (var unit in LineUnits(lines, from, to, max))
        {
            var separator = current.Count == 0 ? 0 : unit.Separator.Length;
            if (current.Count > 0 && length + separator + unit.Text.Length > max)
            {
                yield return new Chunk(string.Concat(current).Trim(), lineFrom, lineTo);
                current.Clear();
                length = 0;
                separator = 0;
            }

            if (current.Count == 0)
                lineFrom = unit.LineFrom;
            lineTo = unit.LineTo;
            current.Add(current.Count == 0 ? unit.Text : unit.Separator + unit.Text);
            length += separator + unit.Text.Length;
        }

        if (current.Count > 0)
            yield return new Chunk(string.Concat(current).Trim(), lineFrom, lineTo);
    }

    private static IEnumerable<(string Text, string Separator, int LineFrom, int LineTo)> LineUnits(
        IReadOnlyList<string> lines, int from, int to, int max)
    {
        var i = from;
        while (i < to)
        {
            while (i < to && lines[i].Trim().Length == 0)
                i++;
            if (i >= to)
                break;
            var pFrom = i;
            while (i < to && lines[i].Trim().Length > 0)
                i++;
            var pTo = i;

            var paragraph = string.Join('\n', lines.Skip(pFrom).Take(pTo - pFrom).Select(line => line.TrimEnd()));
            if (paragraph.Length <= max)
            {
                yield return (paragraph, "\n\n", pFrom + 1, pTo);
                continue;
            }

            var first = true;
            for (var lineIndex = pFrom; lineIndex < pTo; lineIndex++)
            {
                foreach (var piece in Cut(lines[lineIndex].TrimEnd(), max))
                {
                    yield return (piece, first ? "\n\n" : "\n", lineIndex + 1, lineIndex + 1);
                    first = false;
                }
            }
        }
    }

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

    // A line longer than a piece is cut into near-equal parts, so no tiny tail is left alone: each cut goes at the last
    // space before its target, or at the target, moved back off a surrogate pair.
    private static IEnumerable<string> Cut(string line, int max)
    {
        var start = 0;
        while (line.Length - start > max)
        {
            var remaining = line.Length - start;
            var target = start + (int)Math.Ceiling(remaining / Math.Ceiling(remaining / (double)max));
            var space = line.LastIndexOf(' ', target - 1, Math.Min(max / 4, target - start));
            var end = space > start ? space : target;
            if (char.IsHighSurrogate(line[end - 1]))
                end--;
            yield return line[start..end];
            start = end;
            while (start < line.Length && line[start] == ' ')
                start++;
        }

        if (start < line.Length)
            yield return line[start..];
    }
}
