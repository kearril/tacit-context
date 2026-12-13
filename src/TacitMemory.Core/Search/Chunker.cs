using System.Text.Json;
using TacitMemory.Core.Documents;

namespace TacitMemory.Core.Search;

/// <summary>A piece of a page or transcript as it is searched and returned. Lines are 1-based source file lines.</summary>
internal sealed record Chunk(string Text, int? LineFrom = null, int? LineTo = null);

/// <summary>
/// Cuts pages and transcripts into the pieces search returns whole. A short page is one piece; a long one is cut at its
/// sections, and a long section at paragraph or line boundaries while preserving 1-based original file line numbers. A
/// transcript is cut into windows of whole turns with one short turn of overlap; a long turn is cut at natural boundaries.
/// </summary>
internal static class Chunker
{
    private const int WholePage = 2000;
    private const int MaxPiece = 1500;
    private const int TranscriptWindow = 1200;
    private const int OverlapTurn = 300;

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

    public static List<Chunk> Transcript(IReadOnlyList<string> jsonl)
    {
        var turns = new List<(string Text, int Line)>();
        for (var i = 0; i < jsonl.Count; i++)
        {
            if (Turn(jsonl[i]) is not { } turn)
                continue;
            turns.AddRange(Split(turn, TranscriptWindow).Select(piece => (piece, i + 1)));
        }

        var chunks = new List<Chunk>();
        var window = new List<(string Text, int Line)>();
        var length = 0;

        void Flush()
        {
            if (window.Count > 0)
                chunks.Add(new Chunk(string.Join('\n', window.Select(turn => turn.Text)), window[0].Line, window[^1].Line));
        }

        foreach (var turn in turns)
        {
            if (window.Count > 0 && length + turn.Text.Length + 1 > TranscriptWindow)
            {
                Flush();
                var carry = window[^1];
                window.Clear();
                length = 0;
                if (carry.Text.Length <= OverlapTurn && carry.Text.Length + 1 + turn.Text.Length <= MaxPiece)
                {
                    window.Add(carry);
                    length = carry.Text.Length + 1;
                }
            }

            window.Add(turn);
            length += turn.Text.Length + 1;
        }

        Flush();
        return chunks;
    }

    private static string? Turn(string line)
    {
        if (line.Trim().Length == 0)
            return null;
        try
        {
            using var document = JsonDocument.Parse(line);
            var record = document.RootElement;
            var role = record.TryGetProperty("role", out var r) ? r.GetString() : null;
            if (role == "meta")
                return null;
            if (role == "tool")
                return record.TryGetProperty("summary", out var summary) && summary.GetString() is { Length: > 0 } text ? "[tool] " + text : null;
            return record.TryGetProperty("text", out var said) && said.GetString() is { Length: > 0 } words ? $"{role}: {words}" : null;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return null;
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
