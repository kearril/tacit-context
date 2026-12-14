using System.Globalization;
using TacitContext.Core.Documents;

namespace TacitContext.Core.Writing;

internal static class WorkstreamEdit
{
    public const string BackgroundSection = "Background";
    public const string ConventionsSection = "Conventions";
    public const string StateSection = "State";
    public const string LogSection = "Log";
    public const int KeptLogLines = 4;

    public static readonly IReadOnlyList<string> Template = [BackgroundSection, ConventionsSection, StateSection, LogSection];

    public static string Skeleton() =>
        MarkdownEdit.Join(["---", "status: active", "---", "", .. Template.SelectMany((name, i) => i == 0 ? ["## " + name] : (string[])["", "## " + name])]);

    public static string Compose(string status, string? summary, IReadOnlyList<string> body)
    {
        List<string> lines = ["---", "status: " + status];
        if (!string.IsNullOrEmpty(summary))
            lines.Add("summary: " + MarkdownEdit.Scalar(summary));
        lines.Add("---");
        var content = body.SkipWhile(line => line.Trim().Length == 0).ToList();
        if (content.Count > 0)
            lines.Add("");
        lines.AddRange(content);
        return MarkdownEdit.Join(lines);
    }

    /// <summary>Appends one line per non-empty line of text, each as "- YYYY-MM-DD (machine): ...", keeping the latest four.</summary>
    public static List<string> AppendLog(List<string> body, string text, DateOnly day, string machine)
    {
        var section = Markdown.Sections(body, 0, body.Count, level: 2)
            .FirstOrDefault(found => string.Equals(found.Name, LogSection, StringComparison.OrdinalIgnoreCase));
        var existing = section is null ? [] : MarkdownEdit.Lines(section.Body).Where(line => line.Trim().Length > 0);
        var prefix = $"- {day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} ({machine}): ";
        var added = MarkdownEdit.Lines(text).Select(line => line.Trim()).Where(line => line.Length > 0).Select(line => prefix + line);
        var kept = existing.Concat(added).TakeLast(KeptLogLines);
        return MarkdownEdit.SetSection(body, section?.Name ?? LogSection, string.Join('\n', kept));
    }
}
