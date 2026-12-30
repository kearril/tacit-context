namespace TacitContext.Core.Search;

/// <summary>
/// A piece of a transcript as it is indexed, searched and returned. Lines are 1-based source file lines.
/// <see cref="Text"/> carries folded tool placeholders for display/decision,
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
