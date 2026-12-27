using System.Globalization;
using System.Text;

namespace TacitContext.Cli;

/// <summary>Reading and writing context through the running service: pages, workstreams, persona and transcripts.</summary>
internal sealed partial class ContextCommands(CommandRunner run)
{
    private static void AppendSearchFooter(StringBuilder text, int shown, int totalMatches, IReadOnlyList<string> notes, TerminalStyle style)
    {
        var hasMore = shown > 0 && totalMatches > shown;
        if (!hasMore && notes.Count == 0)
            return;

        text.Append('\n');
        if (hasMore)
            text.Append(style.Dim(string.Format(CultureInfo.InvariantCulture, "Showing {0} of {1} matches (use --limit to see more).", shown, totalMatches))).Append('\n');
        foreach (var note in notes)
            text.Append(style.WarnIcon).Append(' ').Append(style.Yellow(note)).Append('\n');
    }

    private static string FirstLine(string text)
    {
        var end = text.IndexOf('\n');
        return (end >= 0 ? text[..end] : text).TrimEnd('\r');
    }

    private static string JoinBody(IReadOnlyList<string> lines, int from, int to)
    {
        while (from < to && string.IsNullOrWhiteSpace(lines[from]))
            from++;
        while (to > from && string.IsNullOrWhiteSpace(lines[to - 1]))
            to--;
        var kept = new List<string>(to - from);
        for (var i = from; i < to; i++)
            kept.Add(lines[i]);
        return string.Join('\n', kept);
    }

    private static void Require(params (string Option, string? Value)[] options)
    {
        var missing = options.Where(option => string.IsNullOrWhiteSpace(option.Value)).Select(option => option.Option).ToList();
        if (missing.Count > 0)
            throw new UsageException($"Missing {string.Join(", ", missing)}.");
    }

    // Blank segments, "." and ".." would resolve to the parent collection endpoint (e.g. GET /api/persona).
    private static string Segment(string value) =>
        string.IsNullOrWhiteSpace(value) || value is "." or ".." ? throw new UsageException($"'{value}' is not a name.") : Uri.EscapeDataString(value);

    private static string? Number(int? value) => value?.ToString(CultureInfo.InvariantCulture);

    private static string Query(params (string Name, string? Value)[] parameters)
    {
        var given = new List<string>();
        foreach (var (name, value) in parameters)
        {
            if (value is not null)
                given.Add($"{name}={Uri.EscapeDataString(value)}");
        }
        return given.Count == 0 ? "" : "?" + string.Join('&', given);
    }
}
