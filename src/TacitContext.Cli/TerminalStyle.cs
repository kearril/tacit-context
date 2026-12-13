using System.Text;

namespace TacitContext.Cli;

/// <summary>
/// Minimal ANSI styling and column-aligned text wrapping. When <see cref="Color"/> is false (non-TTY, pipes,
/// agent calls, or NO_COLOR), every style helper returns the plain text unchanged so no escape codes leak.
/// </summary>
internal sealed class TerminalStyle(bool color, int width = TerminalStyle.DefaultWidth)
{
    public const int DefaultWidth = 88;
    public const int MinWidth = 60;
    public const int MaxWidth = 100;

    public bool Color { get; } = color;

    public int Width { get; } = Math.Clamp(width, MinWidth, MaxWidth);

    public string Bold(string text) => WrapAnsi("1", text);

    public string Heading(string text) => WrapAnsi("1;33", text);

    public string Accent(string text) => WrapAnsi("36", text);

    public string Dim(string text) => WrapAnsi("2", text);

    public string Green(string text) => WrapAnsi("32", text);

    public string Yellow(string text) => WrapAnsi("33", text);

    public string Red(string text) => WrapAnsi("31", text);

    public static bool AllowsColor(bool isTerminal) =>
        isTerminal
        && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR"))
        && !string.Equals(Environment.GetEnvironmentVariable("TERM"), "dumb", StringComparison.OrdinalIgnoreCase);

    public static int TerminalWidth()
    {
        try
        {
            var width = Console.WindowWidth;
            return width > 0 ? Math.Clamp(width, MinWidth, MaxWidth) : DefaultWidth;
        }
        catch (IOException)
        {
            return DefaultWidth;
        }
    }

    /// <summary>
    /// Appends a paragraph wrapped to <see cref="Width"/> with <paramref name="indent"/> leading spaces on every line.
    /// </summary>
    public void AppendWrapped(StringBuilder target, string text, int indent = 0)
    {
        var prefix = new string(' ', indent);
        foreach (var line in WrapWords(text, Math.Max(20, Width - indent)))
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

        var leftWidth = Math.Clamp(rows.Max(row => row.PlainLeft.Length), minLeftWidth, maxLeftWidth);
        var rightColumn = indent + leftWidth + gap;
        var rightWidth = Math.Max(24, Width - rightColumn);
        var lead = new string(' ', indent);
        var continuation = new string(' ', rightColumn);

        foreach (var row in rows)
        {
            var lines = WrapWords(row.Right, rightWidth);
            if (row.PlainLeft.Length <= leftWidth)
            {
                target.Append(lead)
                    .Append(row.StyledLeft)
                    .Append(' ', leftWidth - row.PlainLeft.Length + gap);
                AppendRightLines(target, lines, continuation, rightWidth, row.PlainSuffix, row.StyledSuffix, firstAlreadyIndented: true);
            }
            else
            {
                target.Append(lead).Append(row.StyledLeft).Append('\n');
                AppendRightLines(target, lines, continuation, rightWidth, row.PlainSuffix, row.StyledSuffix, firstAlreadyIndented: false);
            }
        }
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
                if (lines[i].Length + 2 + plainSuffix.Length <= rightWidth)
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
            if (paragraph.Length <= maxWidth)
            {
                result.Add(paragraph);
                continue;
            }

            var current = new StringBuilder();
            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (current.Length == 0)
                {
                    current.Append(word);
                }
                else if (current.Length + 1 + word.Length <= maxWidth)
                {
                    current.Append(' ').Append(word);
                }
                else
                {
                    result.Add(current.ToString());
                    current.Clear();
                    current.Append(word);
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
