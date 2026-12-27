using System.Globalization;
using System.Text;
using System.Text.Json;
using TacitContext.Core.Service;
using TacitContext.Core.Transcripts;

namespace TacitContext.Cli;

internal sealed partial class ContextCommands
{
    internal const int DefaultShowCharBudget = 12_000;
    internal const int SingleMessageTruncateThreshold = 3_500;
    internal const int SingleMessageHeadChars = 2_400;
    internal const int SingleMessageTailChars = 800;
    private const int MaxFoldedToolPreviews = 3;
    private const int MaxToolPreviewLength = 56;
    private const int OutlineMaxDefaultTurns = 40;
    private const int OutlineHeadTurns = 10;
    private const int OutlineTailTurns = 20;

    private readonly record struct ParsedShowLine(int LineNumber, string Raw, string? Role, DateTimeOffset? LocalTime, string? Content);

    private readonly record struct ShowBlock(string Rendered, int PlainLength, int EndLine);

    internal static string FormatRawShow(
        RawLines lines,
        bool expandTools,
        TimeZoneInfo zone,
        TerminalStyle? style = null,
        bool full = false,
        bool singleLineExplicit = false)
    {
        var styled = style is { Interactive: true };
        var handle = lines.ShortId is { Length: > 0 } shortId ? shortId : lines.Id;
        if (lines.Lines.Count == 0)
        {
            var canonicalSuffix = lines.ShortId is { Length: > 0 } ? $"  ({lines.Id})" : "";
            return styled
                ? $"{style!.Accent($"raw:{handle}")}{style.Dim(canonicalSuffix)}  {style.Dim($"no lines at L{lines.From} (total {lines.Total})")}"
                : $"raw:{handle}{canonicalSuffix}  no lines at L{lines.From} (total {lines.Total})";
        }

        var parsed = new List<ParsedShowLine>(lines.Lines.Count);
        var days = new HashSet<DateOnly>();
        for (var i = 0; i < lines.Lines.Count; i++)
        {
            var entry = ParseShowLine(lines.From + i, lines.Lines[i], zone);
            parsed.Add(entry);
            if (entry.Role != "meta" && entry.LocalTime is { } local)
                days.Add(DateOnly.FromDateTime(local.DateTime));
        }

        var timeFormat = days.Count > 1 ? "MM-dd HH:mm" : "HH:mm";
        var allBlocks = new List<ShowBlock>();
        var toolStart = 0;
        var toolEnd = 0;
        var toolCount = 0;
        var toolPreviews = new List<string>(MaxFoldedToolPreviews);
        var seenToolPreviews = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void FlushTools()
        {
            if (toolCount == 0)
                return;
            var foldedPlain = BuildFoldedToolSummary(toolStart, toolEnd, toolCount, toolPreviews, " · ");
            var foldedRendered = styled
                ? style!.Dim(BuildFoldedToolSummary(toolStart, toolEnd, toolCount, toolPreviews, style.Dot))
                : foldedPlain;
            allBlocks.Add(new ShowBlock(foldedRendered, foldedPlain.Length, toolEnd));
            toolCount = 0;
            toolPreviews.Clear();
            seenToolPreviews.Clear();
        }

        foreach (var entry in parsed)
        {
            if (entry.Role == "meta")
                continue;

            var timePart = entry.LocalTime is { } local
                ? $" [{local.ToString(timeFormat, CultureInfo.InvariantCulture)}]"
                : "";

            if (entry.Role == "tool")
            {
                if (expandTools)
                {
                    var content = entry.Content ?? "";
                    var plainHead = $"L{entry.LineNumber}{timePart} tool:";
                    var toolHead = styled
                        ? $"{style!.Dim($"L{entry.LineNumber}{timePart}")} {style.Yellow("tool:")}"
                        : plainHead;
                    allBlocks.Add(new ShowBlock($"{toolHead} {content}", plainHead.Length + 1 + content.Length, entry.LineNumber));
                }
                else
                {
                    if (toolCount == 0)
                        toolStart = entry.LineNumber;
                    toolEnd = entry.LineNumber;
                    toolCount++;
                    if (toolPreviews.Count < MaxFoldedToolPreviews
                        && TranscriptScanner.PreviewFirstLine(entry.Content, MaxToolPreviewLength) is { } preview
                        && seenToolPreviews.Add(preview))
                    {
                        toolPreviews.Add(preview);
                    }
                }
                continue;
            }

            FlushTools();

            if (entry.Role is "user" or "assistant" && entry.Content is not null)
            {
                var plainHead = $"L{entry.LineNumber}{timePart} {entry.Role}:";
                var roleHead = styled
                    ? $"{style!.Dim($"L{entry.LineNumber}{timePart}")} {(entry.Role == "user" ? style.Green("user:") : style.Accent("assistant:"))}"
                    : plainHead;
                var (renderedBody, plainBodyLength) = FormatMessageBody(
                    entry.Content, handle, entry.LineNumber, truncate: !full && !singleLineExplicit, styled, style);
                allBlocks.Add(new ShowBlock($"{roleHead}\n{renderedBody}", plainHead.Length + 1 + plainBodyLength, entry.LineNumber));
            }
            else
            {
                var plainHead = $"L{entry.LineNumber}:";
                var rawHead = styled ? style!.Dim(plainHead) : plainHead;
                allBlocks.Add(new ShowBlock($"{rawHead} {entry.Raw}", plainHead.Length + 1 + entry.Raw.Length, entry.LineNumber));
            }
        }

        FlushTools();

        var project = TranscriptFiles.ProjectName(lines.Cwd);
        var plainHeaderEstimate = BuildShowHeader(lines.Id, lines.ShortId, lines.From, lines.To, lines.Total, project, lines.Title, styled: false, style: null).Length;

        var emitted = new List<string>(allBlocks.Count);
        var usedChars = plainHeaderEstimate;
        var lastEmittedLine = lines.To;
        var budgetTruncated = false;

        if (full)
        {
            foreach (var block in allBlocks)
                emitted.Add(block.Rendered);
        }
        else
        {
            foreach (var block in allBlocks)
            {
                var separator = emitted.Count > 0 ? 2 : 0;
                if (emitted.Count > 0 && usedChars + separator + block.PlainLength > DefaultShowCharBudget)
                {
                    budgetTruncated = true;
                    break;
                }
                emitted.Add(block.Rendered);
                usedChars += separator + block.PlainLength;
                lastEmittedLine = block.EndLine;
            }
        }

        var shownTo = budgetTruncated ? lastEmittedLine : lines.To;
        var header = BuildShowHeader(lines.Id, lines.ShortId, lines.From, shownTo, lines.Total, project, lines.Title, styled, style);

        if (budgetTruncated)
        {
            var hint = FormatBudgetTruncatedHint(handle, lastEmittedLine, lines.Total);
            emitted.Add(styled ? style!.Dim(hint) : hint);
        }
        else if (FormatMoreLinesHint(handle, lines) is { } moreHint)
        {
            emitted.Add(styled ? style!.Dim(moreHint) : moreHint);
        }

        if (emitted.Count == 0)
            return header;

        var output = new StringBuilder();
        output.Append(header).Append("\n\n");
        output.Append(string.Join("\n\n", emitted));
        return output.ToString();
    }

    internal static string FormatRawOutline(RawOutline outline, bool full, TimeZoneInfo zone, TerminalStyle? style = null)
    {
        var styled = style is { Interactive: true };
        var handle = outline.ShortId is { Length: > 0 } shortId ? shortId : outline.Id;
        var canonicalSuffix = outline.ShortId is { Length: > 0 } ? $"  ({outline.Id})" : "";
        var project = TranscriptFiles.ProjectName(outline.Cwd);
        var header = new StringBuilder();
        var counts = string.Create(CultureInfo.InvariantCulture,
            $"{outline.TotalTurns} {(outline.TotalTurns == 1 ? "turn" : "turns")} · {outline.TotalLines} {(outline.TotalLines == 1 ? "line" : "lines")}");
        if (styled)
        {
            header.Append(style!.Accent($"raw:{handle}"))
                .Append(style.Dim(canonicalSuffix))
                .Append("  ")
                .Append(style.Dim(counts));
            if (project is { Length: > 0 })
                header.Append("  ").Append(style.Accent($"({project})"));
            if (outline.Title is { Length: > 0 })
                header.Append("  ").Append(style.Bold(outline.Title));
        }
        else
        {
            header.Append(CultureInfo.InvariantCulture, $"raw:{handle}{canonicalSuffix}  {counts}");
            if (project is { Length: > 0 })
                header.Append("  (").Append(project).Append(')');
            if (outline.Title is { Length: > 0 })
                header.Append("  ").Append(outline.Title);
        }

        if (outline.Turns.Count == 0)
            return header + "\n\n" + (styled ? style!.Dim("No conversation turns.") : "No conversation turns.");

        var localTimes = new DateTimeOffset?[outline.Turns.Count];
        var days = new HashSet<DateOnly>();
        for (var i = 0; i < outline.Turns.Count; i++)
        {
            var ts = outline.Turns[i].Timestamp;
            if (ts is not null && DateTimeOffset.TryParse(ts, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsedTs))
            {
                var local = TimeZoneInfo.ConvertTime(parsedTs, zone);
                localTimes[i] = local;
                days.Add(DateOnly.FromDateTime(local.DateTime));
            }
        }
        var timeFormat = days.Count > 1 ? "MM-dd HH:mm" : "HH:mm";

        var lines = new List<string>();

        void AppendTurn(int index)
        {
            var turn = outline.Turns[index];
            var turnTag = string.Create(CultureInfo.InvariantCulture, $"T{turn.Turn}");
            var range = string.Create(CultureInfo.InvariantCulture, $"L{turn.LineFrom}-{turn.LineTo}");
            var timePart = localTimes[index] is { } local
                ? $" [{local.ToString(timeFormat, CultureInfo.InvariantCulture)}]"
                : "";
            var userText = turn.UserPreview ?? "(no user text)";

            var firstLine = styled
                ? $"{style!.Bold(turnTag)}  {style.Accent(range)}{style.Dim(timePart)}  {style.Green("user:")} {userText}"
                : $"{turnTag}  {range}{timePart}  user: {userText}";

            var metaParts = new List<string>(2);
            if (turn.AssistantChars > 0)
                metaParts.Add(FormatCharMagnitude(turn.AssistantChars));
            if (turn.ToolCount > 0)
                metaParts.Add(string.Create(CultureInfo.InvariantCulture, $"{turn.ToolCount} {(turn.ToolCount == 1 ? "tool" : "tools")}"));

            if (turn.AssistantPreview is { Length: > 0 } assistantPreview)
            {
                var meta = metaParts.Count > 0 ? $" ({string.Join(styled ? style!.Dot : " · ", metaParts)})" : "";
                var secondLine = styled
                    ? $"    {style!.Accent("assistant")}{style.Dim(meta + ":")} {assistantPreview}"
                    : $"    assistant{meta}: {assistantPreview}";
                lines.Add($"{firstLine}\n{secondLine}");
            }
            else if (turn.ToolCount > 0)
            {
                var toolText = string.Create(CultureInfo.InvariantCulture, $"{turn.ToolCount} {(turn.ToolCount == 1 ? "tool" : "tools")}");
                var secondLine = styled
                    ? $"    {style!.Yellow("tools:")} {style.Dim(toolText)}"
                    : $"    tools: {toolText}";
                lines.Add($"{firstLine}\n{secondLine}");
            }
            else
            {
                lines.Add(firstLine);
            }
        }

        if (!full && outline.Turns.Count > OutlineMaxDefaultTurns)
        {
            for (var i = 0; i < OutlineHeadTurns; i++)
                AppendTurn(i);

            var omitted = outline.Turns.Count - OutlineHeadTurns - OutlineTailTurns;
            var firstOmitted = OutlineHeadTurns + 1;
            var lastOmitted = outline.Turns.Count - OutlineTailTurns;
            var omittedText = string.Create(CultureInfo.InvariantCulture,
                $"... ({omitted} turns omitted: T{firstOmitted}-T{lastOmitted} — pass --full to show all {outline.Turns.Count} turns)");
            lines.Add(styled ? style!.Dim(omittedText) : omittedText);

            for (var i = outline.Turns.Count - OutlineTailTurns; i < outline.Turns.Count; i++)
                AppendTurn(i);
        }
        else
        {
            for (var i = 0; i < outline.Turns.Count; i++)
                AppendTurn(i);
        }

        var footer = $"[Read a range with 'tacit raw show raw:{handle}#L<from>-<to>' — add --around 1 for neighboring turns]";
        lines.Add(styled ? style!.Dim(footer) : footer);

        var output = new StringBuilder();
        output.Append(header).Append("\n\n");
        output.Append(string.Join('\n', lines));
        return output.ToString();
    }

    private static string BuildShowHeader(string id, string? shortId, int from, int to, int total, string? project, string? title, bool styled, TerminalStyle? style)
    {
        var handle = shortId is { Length: > 0 } sid ? sid : id;
        var canonicalSuffix = shortId is { Length: > 0 } ? $"  ({id})" : "";
        var header = new StringBuilder();
        if (styled)
        {
            header.Append(style!.Accent($"raw:{handle}"))
                .Append(style.Dim(canonicalSuffix))
                .Append("  ")
                .Append(style.Dim(string.Create(CultureInfo.InvariantCulture, $"lines {from}-{to} of {total}")));
            if (project is { Length: > 0 })
                header.Append("  ").Append(style.Accent($"({project})"));
            if (title is { Length: > 0 })
                header.Append("  ").Append(style.Bold(title));
        }
        else
        {
            header.Append(CultureInfo.InvariantCulture, $"raw:{handle}{canonicalSuffix}  lines {from}-{to} of {total}");
            if (project is { Length: > 0 })
                header.Append("  (").Append(project).Append(')');
            if (title is { Length: > 0 })
                header.Append("  ").Append(title);
        }
        return header.ToString();
    }

    private static string BuildFoldedToolSummary(int start, int end, int count, List<string> previews, string separator)
    {
        var location = count == 1
            ? string.Create(CultureInfo.InvariantCulture, $"L{start}: 1 tool")
            : string.Create(CultureInfo.InvariantCulture, $"L{start}-L{end}: {count} tools");

        if (previews.Count == 0)
            return $"[{location} — pass --tools to expand]";

        var hidden = count - previews.Count;
        var previewText = hidden > 0
            ? string.Join(separator, previews) + string.Create(CultureInfo.InvariantCulture, $"{separator}+{hidden} more")
            : string.Join(separator, previews);
        return $"[{location} ({previewText}) — pass --tools to expand]";
    }

    private static (string Rendered, int PlainLength) FormatMessageBody(
        string content, string id, int lineNumber, bool truncate, bool styled, TerminalStyle? style)
    {
        if (!truncate || content.Length <= SingleMessageTruncateThreshold)
            return (content, content.Length);

        var headLen = SingleMessageHeadChars;
        if (headLen > 0 && char.IsHighSurrogate(content[headLen - 1]))
            headLen--;

        var tailStart = content.Length - SingleMessageTailChars;
        if (tailStart < content.Length && char.IsLowSurrogate(content[tailStart]))
            tailStart++;

        var omitted = tailStart - headLen;
        if (omitted <= 0)
            return (content, content.Length);

        var head = content[..headLen];
        var tail = content[tailStart..];
        var marker = string.Create(CultureInfo.InvariantCulture,
            $"[... {omitted} chars omitted — pass raw:{id}#L{lineNumber} --full to read full message ...]");
        var renderedMarker = styled ? style!.Dim(marker) : marker;
        return ($"{head}\n{renderedMarker}\n{tail}", head.Length + 1 + marker.Length + 1 + tail.Length);
    }

    private static string FormatBudgetTruncatedHint(string handle, int lastLine, int total)
    {
        var remaining = Math.Max(0, total - lastLine);
        var nextFrom = lastLine + 1;
        var nextTo = Math.Min(total, lastLine + ContextReads.DefaultRawLimit);
        var range = nextFrom == nextTo
            ? string.Create(CultureInfo.InvariantCulture, $"#L{nextFrom}")
            : string.Create(CultureInfo.InvariantCulture, $"#L{nextFrom}-{nextTo}");
        var unit = remaining == 1 ? "line" : "lines";
        return string.Create(CultureInfo.InvariantCulture,
            $"[truncated at L{lastLine} ({DefaultShowCharBudget:N0}-char budget; {remaining} more {unit} of {total}) — pass {range} or --full, or run 'tacit raw outline raw:{handle}']");
    }

    private static string FormatCharMagnitude(int chars) =>
        chars >= 1000
            ? string.Create(CultureInfo.InvariantCulture, $"{chars / 1000.0:0.0}k")
            : string.Create(CultureInfo.InvariantCulture, $"{chars}c");

    private static string? FormatMoreLinesHint(string handle, RawLines lines)
    {
        var remaining = lines.Total - lines.To;
        if (remaining <= 0)
            return null;
        var nextFrom = lines.To + 1;
        var nextTo = Math.Min(lines.Total, lines.To + ContextReads.DefaultRawLimit);
        var tail = Math.Min(remaining, ContextReads.DefaultRawLimit);
        var unit = remaining == 1 ? "line" : "lines";
        var range = nextFrom == nextTo ? $"#L{nextFrom}" : $"#L{nextFrom}-{nextTo}";
        return string.Create(CultureInfo.InvariantCulture,
            $"[{remaining} more {unit} after L{lines.To} (total {lines.Total}) — pass {range} or --tail {tail}, or run 'tacit raw outline raw:{handle}']");
    }

    private static ParsedShowLine ParseShowLine(int lineNumber, string raw, TimeZoneInfo zone)
    {
        try
        {
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new ParsedShowLine(lineNumber, raw, null, null, null);
            var role = root.TryGetProperty("role", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
            DateTimeOffset? local = null;
            if (root.TryGetProperty("ts", out var tsProp) && tsProp.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(tsProp.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsedTs))
                local = TimeZoneInfo.ConvertTime(parsedTs, zone);

            if (role == "meta")
                return new ParsedShowLine(lineNumber, raw, "meta", local, null);
            if (role == "tool")
            {
                var summary = root.TryGetProperty("summary", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
                return new ParsedShowLine(lineNumber, raw, "tool", local, summary);
            }
            if (role is "user" or "assistant")
            {
                var text = root.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                return new ParsedShowLine(lineNumber, raw, role, local, text);
            }

            return new ParsedShowLine(lineNumber, raw, null, local, null);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return new ParsedShowLine(lineNumber, raw, null, null, null);
        }
    }
}
