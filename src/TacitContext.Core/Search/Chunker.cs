using System.Text;
using System.Text.Json;
using TacitContext.Core.Documents;

namespace TacitContext.Core.Search;

/// <summary>
/// A piece of a page or transcript as it is searched and returned. Lines are 1-based source file lines.
/// For raw transcripts, <see cref="Text"/> carries folded tool placeholders for display/decision,
/// <see cref="EmbedText"/> holds pure dialogue for vector embeddings, and <see cref="FtsSuffix"/> holds
/// deduplicated, capped tool keywords appended only to FTS5.
/// </summary>
internal sealed record Chunk(
    string Text,
    int? LineFrom = null,
    int? LineTo = null,
    string? EmbedText = null,
    string? FtsSuffix = null);

/// <summary>
/// Cuts pages and transcripts into the pieces search returns whole. A short page is one piece; a long one is cut at its
/// sections, and a long section at paragraph or line boundaries while preserving 1-based original file line numbers. A
/// transcript is cut into windows of dialogue turns with one short dialogue turn of overlap, folding consecutive tools
/// into placeholders while keeping pure dialogue for embeddings and bounded tool summaries for FTS5.
/// </summary>
internal static class Chunker
{
    private const int WholePage = 2000;
    private const int MaxPiece = 1500;
    private const int TranscriptWindow = 1200;
    private const int OverlapTurn = 300;
    private const int MaxToolFtsLength = 250;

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

    private sealed record TranscriptItem(bool IsTool, int FirstLine, int LastLine, string DisplayText, List<string>? ToolSummaries);

    public static List<Chunk> Transcript(IReadOnlyList<string> jsonl)
    {
        var items = ParseTranscriptItems(jsonl);
        if (!items.Any(item => !item.IsTool))
            return [];

        var chunks = new List<Chunk>();
        var window = new List<TranscriptItem>();
        var hasDialogue = false;
        var length = 0;
        TranscriptItem? pendingLeadingTool = null;

        void Flush()
        {
            if (!hasDialogue || window.Count == 0)
                return;
            var display = string.Join('\n', window.Select(item => item.DisplayText));
            var embed = string.Join('\n', window.Where(item => !item.IsTool).Select(item => item.DisplayText));
            var ftsSuffix = BuildToolFtsSuffix(window);
            chunks.Add(new Chunk(display, window[0].FirstLine, window[^1].LastLine, embed, ftsSuffix));
        }

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.IsTool)
            {
                // Leading tools before the first dialogue or trailing tools at EOF attach to the adjacent dialogue chunk
                // so no pure-tool chunk is ever emitted.
                var hasLaterDialogue = false;
                for (var j = i + 1; j < items.Count; j++)
                {
                    if (!items[j].IsTool)
                    {
                        hasLaterDialogue = true;
                        break;
                    }
                }

                if (!hasDialogue)
                {
                    window.Add(item);
                    length += item.DisplayText.Length + 1;
                }
                else if (!hasLaterDialogue || length + item.DisplayText.Length + 1 <= TranscriptWindow)
                {
                    window.Add(item);
                    length += item.DisplayText.Length + 1;
                }
                else
                {
                    pendingLeadingTool = item;
                }

                continue;
            }

            if (hasDialogue && length + item.DisplayText.Length + 1 > TranscriptWindow)
            {
                var carry = window.LastOrDefault(entry => !entry.IsTool);
                Flush();
                window.Clear();
                hasDialogue = false;
                length = 0;

                if (carry is not null
                    && carry.DisplayText.Length <= OverlapTurn
                    && carry.DisplayText.Length + 1 + item.DisplayText.Length <= MaxPiece)
                {
                    window.Add(carry);
                    hasDialogue = true;
                    length = carry.DisplayText.Length + 1;
                }

                if (pendingLeadingTool is not null)
                {
                    window.Add(pendingLeadingTool);
                    length += pendingLeadingTool.DisplayText.Length + 1;
                    pendingLeadingTool = null;
                }
            }
            else if (pendingLeadingTool is not null)
            {
                window.Add(pendingLeadingTool);
                length += pendingLeadingTool.DisplayText.Length + 1;
                pendingLeadingTool = null;
            }

            window.Add(item);
            hasDialogue = true;
            length += item.DisplayText.Length + 1;
        }

        if (pendingLeadingTool is not null && hasDialogue)
            window.Add(pendingLeadingTool);
        Flush();
        return chunks;
    }

    private static List<TranscriptItem> ParseTranscriptItems(IReadOnlyList<string> jsonl)
    {
        var items = new List<TranscriptItem>();
        List<string>? toolRun = null;
        var toolFirstLine = 0;
        var toolLastLine = 0;

        void FlushTools()
        {
            if (toolRun is not { Count: > 0 })
                return;
            var label = toolRun.Count == 1 ? "[1 tool]" : $"[{toolRun.Count} tools]";
            items.Add(new TranscriptItem(IsTool: true, toolFirstLine, toolLastLine, label, toolRun));
            toolRun = null;
        }

        for (var i = 0; i < jsonl.Count; i++)
        {
            var lineNumber = i + 1;
            if (ParseLine(jsonl[i]) is not { } parsed)
                continue;
            if (parsed.IsTool)
            {
                if (toolRun is null)
                {
                    toolRun = [];
                    toolFirstLine = lineNumber;
                }
                toolRun.Add(parsed.Text);
                toolLastLine = lineNumber;
            }
            else
            {
                FlushTools();
                foreach (var piece in Split(parsed.Text, TranscriptWindow))
                    items.Add(new TranscriptItem(IsTool: false, lineNumber, lineNumber, piece, null));
            }
        }

        FlushTools();
        return items;
    }

    private static string? BuildToolFtsSuffix(List<TranscriptItem> window)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var builder = new StringBuilder();
        foreach (var item in window)
        {
            if (item.ToolSummaries is null)
                continue;
            foreach (var summary in item.ToolSummaries)
            {
                if (!seen.Add(summary))
                    continue;
                if (builder.Length > 0)
                    builder.Append(" | ");
                builder.Append(summary);
                if (builder.Length >= MaxToolFtsLength)
                    return Truncate(builder.ToString(), MaxToolFtsLength);
            }
        }

        return builder.Length == 0 ? null : builder.ToString();
    }

    private static string Truncate(string text, int max)
    {
        if (text.Length <= max)
            return text;
        var cut = max;
        if (char.IsHighSurrogate(text[cut - 1]))
            cut--;
        return text[..cut].TrimEnd();
    }

    private static (bool IsTool, string Text)? ParseLine(string line)
    {
        if (line.Trim().Length == 0)
            return null;
        try
        {
            using var document = JsonDocument.Parse(line);
            var record = document.RootElement;
            if (record.ValueKind != JsonValueKind.Object)
                return null;
            var role = record.TryGetProperty("role", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
            if (role == "meta")
                return null;
            if (role == "tool")
                return record.TryGetProperty("summary", out var summary) && summary.ValueKind == JsonValueKind.String
                    && summary.GetString() is { } text && !string.IsNullOrWhiteSpace(text)
                        ? (true, text.Trim())
                        : null;
            if (role is { Length: > 0 } && record.TryGetProperty("text", out var said) && said.ValueKind == JsonValueKind.String
                && said.GetString() is { } words && !string.IsNullOrWhiteSpace(words))
                return (false, $"{role}: {words.Trim()}");
            return null;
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
