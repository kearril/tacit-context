using System.Globalization;
using System.Text;

namespace TacitContext.Cli;

/// <summary>
/// Minimal ANSI styling, Unicode/ASCII glyphs, CJK-aware display width, and borderless table/progress formatting.
/// When <see cref="Color"/> is false (non-TTY, pipes, agent calls, or NO_COLOR), every color helper returns plain text
/// unchanged; when <see cref="Interactive"/> is false, callers keep compact plain output without glyphs or padding.
/// </summary>
internal sealed class TerminalStyle(
    bool color,
    int width = TerminalStyle.DefaultWidth,
    bool interactive = false,
    bool unicode = true)
{
    public const int DefaultWidth = 88;
    public const int MinWidth = 60;
    public const int MaxWidth = 100;

    public bool Color { get; } = color;

    public bool Interactive { get; } = interactive || color;

    public bool Unicode { get; } = unicode;

    /// <summary>Actual terminal width (clamped at <see cref="MinWidth"/>, uncapped for wide tables).</summary>
    public int Width { get; } = Math.Max(MinWidth, width);

    /// <summary>Comfortable prose wrap width (clamped to 60..100 for help and guides).</summary>
    public int WrapWidth { get; } = Math.Clamp(width, MinWidth, MaxWidth);

    public string Bold(string text) => WrapAnsi("1", text);

    public string Heading(string text) => WrapAnsi("1;33", text);

    public string Accent(string text) => WrapAnsi("36", text);

    public string Dim(string text) => WrapAnsi("2", text);

    public string Green(string text) => WrapAnsi("32", text);

    public string Yellow(string text) => WrapAnsi("33", text);

    public string Red(string text) => WrapAnsi("31", text);

    public string OkIcon => Green(Unicode ? "✓" : "[ok]");

    public string WarnIcon => Yellow(Unicode ? "!" : "[!]");

    public string FailIcon => Red(Unicode ? "✗" : "[x]");

    public string IdleIcon => Dim(Unicode ? "○" : "o");

    public string Branch => Unicode ? "╰─" : "\\-";

    public string Dot => Unicode ? " · " : " - ";

    public string Ok(string message) => Interactive ? $"{OkIcon} {message}" : message;

    public string ErrorPrefix => Interactive ? $"{FailIcon} {Red("Error:")}" : Red("Error:");

    public static bool IsInteractive(bool isTerminal) =>
        isTerminal && !IsDumbTerminal();

    public static bool AllowsColor(bool isTerminal) =>
        IsInteractive(isTerminal)
        && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR"));

    public static bool SupportsUnicode() =>
        Console.OutputEncoding.CodePage == Encoding.UTF8.CodePage
        && !IsDumbTerminal();

    private static bool IsDumbTerminal() =>
        string.Equals(Environment.GetEnvironmentVariable("TERM"), "dumb", StringComparison.OrdinalIgnoreCase);

    public static int TerminalWidth()
    {
        try
        {
            var width = Console.WindowWidth;
            return width > 0 ? Math.Max(MinWidth, width) : DefaultWidth;
        }
        catch (IOException)
        {
            return DefaultWidth;
        }
    }

    /// <summary>
    /// Renders a thin progress bar with percentage (e.g. <c>━━━━━━━━── 82%</c>). Keeps incomplete progress below 100%
    /// and leaves at least one unfilled slot so partial work never looks finished.
    /// </summary>
    public string ProgressBar(int current, int total)
    {
        const int barWidth = 10;
        if (total <= 0)
            return "";

        var clamped = Math.Clamp(current, 0, total);
        var complete = clamped >= total;
        var ratio = (double)clamped / total;
        var percent = complete
            ? 100
            : Math.Min(99, (int)Math.Round(ratio * 100, MidpointRounding.AwayFromZero));
        var filled = complete
            ? barWidth
            : clamped == 0
                ? 0
                : Math.Clamp((int)Math.Round(ratio * barWidth, MidpointRounding.AwayFromZero), 1, barWidth - 1);

        var fillChar = Unicode ? '━' : '#';
        var emptyChar = Unicode ? '─' : '-';
        var filledPart = filled > 0
            ? (complete ? Green(new string(fillChar, filled)) : Accent(new string(fillChar, filled)))
            : "";
        var emptyPart = filled < barWidth ? Dim(new string(emptyChar, barWidth - filled)) : "";
        var pctText = complete ? Green("100%") : Dim(string.Create(CultureInfo.InvariantCulture, $"{percent}%"));
        return $"{filledPart}{emptyPart} {pctText}";
    }

    /// <summary>
    /// Appends a paragraph wrapped to <see cref="WrapWidth"/> with <paramref name="indent"/> leading spaces on every line.
    /// </summary>
    public void AppendWrapped(StringBuilder target, string text, int indent = 0)
    {
        var prefix = new string(' ', indent);
        foreach (var line in WrapWords(text, Math.Max(20, WrapWidth - indent)))
            target.Append(prefix).Append(line).Append('\n');
    }

    /// <summary>
    /// Appends two-column rows: a styled left label padded to a shared column width and a word-wrapped right
    /// description (with an optional dim/styled suffix appended to the last line).
    /// </summary>
    public void AppendRows(
        StringBuilder target,
        IReadOnlyList<(string PlainLeft, string StyledLeft, string Right, string? PlainSuffix, string? StyledSuffix)> rows,
        int indent = 2,
        int minLeftWidth = 12,
        int maxLeftWidth = 26,
        int gap = 2)
    {
        if (rows.Count == 0)
            return;

        var leftWidth = Math.Clamp(rows.Max(row => DisplayWidth(row.PlainLeft)), minLeftWidth, maxLeftWidth);
        var rightColumn = indent + leftWidth + gap;
        var rightWidth = Math.Max(24, WrapWidth - rightColumn);
        var lead = new string(' ', indent);
        var continuation = new string(' ', rightColumn);

        foreach (var row in rows)
        {
            var lines = WrapWords(row.Right, rightWidth);
            var plainLeftWidth = DisplayWidth(row.PlainLeft);
            if (plainLeftWidth <= leftWidth)
            {
                target.Append(lead)
                    .Append(row.StyledLeft)
                    .Append(' ', leftWidth - plainLeftWidth + gap);
                AppendRightLines(target, lines, continuation, rightWidth, row.PlainSuffix, row.StyledSuffix, firstAlreadyIndented: true);
            }
            else
            {
                target.Append(lead).Append(row.StyledLeft).Append('\n');
                AppendRightLines(target, lines, continuation, rightWidth, row.PlainSuffix, row.StyledSuffix, firstAlreadyIndented: false);
            }
        }
    }

    /// <summary>
    /// Appends a borderless column-aligned table with a dim header row. The trailing column may be marked
    /// <see cref="TableColumn.Flex"/> so its plain text truncates cleanly with an ellipsis to fit <see cref="Width"/>
    /// before styling is applied.
    /// </summary>
    public void AppendTable(
        StringBuilder target,
        IReadOnlyList<TableColumn> columns,
        IReadOnlyList<TableRow> rows,
        int indent = 0)
    {
        const int gap = 2;
        if (columns.Count == 0 || rows.Count == 0)
            return;

        var lastColumn = columns.Count - 1;
        var hasFlex = columns[lastColumn].Flex;
        var widths = new int[columns.Count];
        for (var c = 0; c < columns.Count; c++)
            widths[c] = DisplayWidth(columns[c].Header);

        foreach (var row in rows)
        {
            for (var c = 0; c < Math.Min(columns.Count, row.Cells.Count); c++)
            {
                if (!(hasFlex && c == lastColumn))
                    widths[c] = Math.Max(widths[c], row.Cells[c].MeasureWidth());
            }
        }

        var flexBudget = 0;
        if (hasFlex)
        {
            var fixedWidth = indent + gap * lastColumn;
            for (var c = 0; c < lastColumn; c++)
                fixedWidth += widths[c];
            flexBudget = Math.Max(16, Width - fixedWidth);
        }

        var lead = new string(' ', indent);
        target.Append(lead);
        for (var c = 0; c < columns.Count; c++)
        {
            if (c > 0)
                target.Append(' ', gap);
            var header = columns[c].Header;
            var headerWidth = DisplayWidth(header);
            if (c == lastColumn && !columns[c].RightAlign)
                target.Append(Dim(header));
            else if (columns[c].RightAlign)
                target.Append(' ', Math.Max(0, widths[c] - headerWidth)).Append(Dim(header));
            else
                target.Append(Dim(header)).Append(' ', Math.Max(0, widths[c] - headerWidth));
        }
        target.Append('\n');

        foreach (var row in rows)
        {
            var rowStart = target.Length;
            target.Append(lead);
            for (var c = 0; c < columns.Count; c++)
            {
                if (c > 0)
                    target.Append(' ', gap);
                var cell = c < row.Cells.Count ? row.Cells[c] : TableCell.Empty;
                var isLast = c == lastColumn;
                if (hasFlex && isLast)
                {
                    target.Append(cell.RenderTruncated(flexBudget, Unicode));
                    continue;
                }

                var renderedCell = cell.Render();
                var cellWidth = DisplayWidth(renderedCell);
                if (columns[c].RightAlign)
                    target.Append(' ', Math.Max(0, widths[c] - cellWidth)).Append(renderedCell);
                else if (isLast)
                    target.Append(renderedCell);
                else
                    target.Append(renderedCell).Append(' ', Math.Max(0, widths[c] - cellWidth));
            }
            while (target.Length > rowStart && target[^1] == ' ')
                target.Length--;
            target.Append('\n');
            if (row.SubLine is { Length: > 0 } subLine)
                target.Append(lead).Append(subLine).Append('\n');
        }
    }

    /// <summary>Computes terminal cell width of <paramref name="text"/>, skipping ANSI CSI sequences and counting wide East Asian runes as 2 cells.</summary>
    public static int DisplayWidth(string text)
    {
        var width = 0;
        var i = 0;
        while (i < text.Length)
        {
            if (text[i] == '\x1b' && i + 1 < text.Length && text[i + 1] == '[')
            {
                i += 2;
                while (i < text.Length && text[i] is not (>= '@' and <= '~'))
                    i++;
                if (i < text.Length)
                    i++;
                continue;
            }

            if (Rune.DecodeFromUtf16(text.AsSpan(i), out var rune, out var consumed) != System.Buffers.OperationStatus.Done)
            {
                i++;
                width++;
                continue;
            }

            i += consumed;
            width += RuneWidth(rune);
        }
        return width;
    }

    /// <summary>Truncates plain (non-ANSI) text to fit within <paramref name="maxWidth"/> terminal cells, appending an ellipsis when clipped.</summary>
    public static string Truncate(string text, int maxWidth, bool unicode = true)
    {
        if (maxWidth <= 0 || text.Length == 0)
            return "";
        if (DisplayWidth(text) <= maxWidth)
            return text;

        var ellipsis = unicode ? "…" : ".";
        if (maxWidth <= 1)
            return ellipsis;

        return TakeWidth(text, maxWidth - 1).TrimEnd(' ') + ellipsis;
    }

    internal static string TakeWidth(string text, int maxWidth)
    {
        if (maxWidth <= 0 || text.Length == 0)
            return "";

        var used = 0;
        var sb = new StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length)
        {
            if (Rune.DecodeFromUtf16(text.AsSpan(i), out var rune, out var consumed) != System.Buffers.OperationStatus.Done)
                break;
            var w = RuneWidth(rune);
            if (used + w > maxWidth)
                break;
            sb.Append(text, i, consumed);
            used += w;
            i += consumed;
        }
        return sb.ToString();
    }

    private static int RuneWidth(Rune rune)
    {
        var value = rune.Value;
        if (value < 0x20 || value == 0x7F || value is >= 0x80 and <= 0x9F)
            return 0;

        var category = Rune.GetUnicodeCategory(rune);
        if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format)
            return 0;

        // SIMPLIFIED: covers common East Asian Wide/Fullwidth blocks and emoji planes; rare Unicode EAW symbols default to 1 cell.
        if (value >= 0x1100 && (
            value <= 0x115F
            || value is 0x2329 or 0x232A
            || value is >= 0x2E80 and <= 0x303E
            || value is >= 0x3040 and <= 0xA4CF
            || value is >= 0xAC00 and <= 0xD7A3
            || value is >= 0xF900 and <= 0xFAFF
            || value is >= 0xFE10 and <= 0xFE19
            || value is >= 0xFE30 and <= 0xFE6F
            || value is >= 0xFF01 and <= 0xFF60
            || value is >= 0xFFE0 and <= 0xFFE6
            || value is >= 0x1F300 and <= 0x1FAFF
            || value is >= 0x20000 and <= 0x3FFFD))
            return 2;

        return 1;
    }

    private static void AppendRightLines(
        StringBuilder target,
        List<string> lines,
        string continuation,
        int rightWidth,
        string? plainSuffix,
        string? styledSuffix,
        bool firstAlreadyIndented)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            if (i > 0 || !firstAlreadyIndented)
                target.Append(continuation);
            target.Append(lines[i]);
            if (i == lines.Count - 1 && plainSuffix is { Length: > 0 } && styledSuffix is not null)
            {
                if (DisplayWidth(lines[i]) + 2 + DisplayWidth(plainSuffix) <= rightWidth)
                    target.Append("  ").Append(styledSuffix);
                else
                    target.Append('\n').Append(continuation).Append(styledSuffix);
            }
            target.Append('\n');
        }
    }

    private static List<string> WrapWords(string text, int maxWidth)
    {
        var result = new List<string>();
        foreach (var paragraph in text.Split('\n'))
        {
            if (DisplayWidth(paragraph) <= maxWidth)
            {
                result.Add(paragraph);
                continue;
            }

            var current = new StringBuilder();
            var currentWidth = 0;
            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var wordWidth = DisplayWidth(word);
                if (current.Length == 0)
                {
                    current.Append(word);
                    currentWidth = wordWidth;
                }
                else if (currentWidth + 1 + wordWidth <= maxWidth)
                {
                    current.Append(' ').Append(word);
                    currentWidth += 1 + wordWidth;
                }
                else
                {
                    result.Add(current.ToString());
                    current.Clear();
                    current.Append(word);
                    currentWidth = wordWidth;
                }
            }
            if (current.Length > 0)
                result.Add(current.ToString());
        }
        return result.Count == 0 ? [""] : result;
    }

    private string WrapAnsi(string code, string text) =>
        Color && text.Length > 0 ? $"\x1b[{code}m{text}\x1b[0m" : text;
}

internal readonly record struct TableColumn(string Header, bool RightAlign = false, bool Flex = false);

internal readonly record struct TableRow(IReadOnlyList<TableCell> Cells, string? SubLine = null);

/// <summary>
/// A cell whose plain text can be measured and truncated before styling so ANSI reset sequences are never clipped.
/// Supports an optional styled secondary tail (e.g. a dim summary after a title) that truncates cleanly together.
/// </summary>
internal readonly record struct TableCell(
    string Text,
    Func<string, string>? Style = null,
    string? Tail = null,
    Func<string, string>? TailStyle = null)
{
    public static readonly TableCell Empty = new("");

    public static TableCell Styled(string preStyled) => new(preStyled);

    public int MeasureWidth() =>
        TerminalStyle.DisplayWidth(Text) + (Tail is { Length: > 0 } ? TerminalStyle.DisplayWidth(Tail) : 0);

    public string Render()
    {
        var head = Style is not null ? Style(Text) : Text;
        if (Tail is not { Length: > 0 })
            return head;
        var tail = TailStyle is not null ? TailStyle(Tail) : Tail;
        return head + tail;
    }

    public string RenderTruncated(int maxWidth, bool unicode)
    {
        if (Tail is not { Length: > 0 })
        {
            var clipped = TerminalStyle.Truncate(Text, maxWidth, unicode);
            return Style is not null ? Style(clipped) : clipped;
        }

        if (maxWidth <= 0)
            return "";

        var headWidth = TerminalStyle.DisplayWidth(Text);
        var tailWidth = TerminalStyle.DisplayWidth(Tail);
        if (headWidth + tailWidth <= maxWidth)
            return Render();

        var ellipsis = unicode ? "…" : ".";
        if (maxWidth == 1)
            return Style is not null ? Style(ellipsis) : ellipsis;

        if (headWidth >= maxWidth)
        {
            var clippedHead = TerminalStyle.TakeWidth(Text, maxWidth - 1).TrimEnd(' ') + ellipsis;
            return Style is not null ? Style(clippedHead) : clippedHead;
        }

        var head = Style is not null ? Style(Text) : Text;
        var remaining = maxWidth - headWidth;
        if (remaining == 1)
            return head + (TailStyle is not null ? TailStyle(ellipsis) : ellipsis);

        var clippedTail = TerminalStyle.Truncate(Tail, remaining, unicode);
        var styledTail = TailStyle is not null ? TailStyle(clippedTail) : clippedTail;
        return head + styledTail;
    }
}
