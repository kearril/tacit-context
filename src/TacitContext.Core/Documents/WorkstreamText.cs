using System.Text.RegularExpressions;
using TacitContext.Core.Formats;

namespace TacitContext.Core.Documents;

/// <summary>
/// workstreams/&lt;slug&gt;.md. Sections are free-form; <see cref="Summary"/> falls back to the first sentence of State,
/// then Now, then the first non-empty section when the header has none.
/// </summary>
internal sealed partial record WorkstreamText(string? Status, string Summary, IReadOnlyList<MarkdownSection> Sections, IReadOnlyList<FormatIssue> Problems)
{
    public static readonly IReadOnlyList<string> Statuses = ["active", "paused", "done"];
    private static readonly IReadOnlyList<string> HeaderKeys = ["status", "summary"];

    public MarkdownSection? Section(string name) =>
        Sections.FirstOrDefault(section => string.Equals(section.Name, name, StringComparison.OrdinalIgnoreCase));

    public static WorkstreamText Parse(string text)
    {
        var lines = Markdown.Lines(text);
        var header = Markdown.ReadFrontMatter(lines);
        var sections = Markdown.Sections(lines, header.BodyStart, lines.Length, level: 2);
        var problems = HeaderProblems.Of(header, HeaderKeys);

        var status = header.Scalar("status")?.Trim();
        if (header.Root is not null && string.IsNullOrEmpty(status))
            problems.Add(HeaderProblems.Issue("status", $"The workstream has no status; it must be one of: {string.Join(", ", Statuses)}."));
        else if (header.Root is not null && !Statuses.Contains(status))
            problems.Add(HeaderProblems.Issue("status", $"Status \"{status}\" is not one of: {string.Join(", ", Statuses)}."));

        var summary = header.Scalar("summary")?.Trim();
        if (summary is not null && summary.Contains('\n'))
            problems.Add(HeaderProblems.Issue("summary", "The summary must be a single line."));

        var result = new WorkstreamText(status, "", sections, problems);
        return result with { Summary = string.IsNullOrEmpty(summary) ? result.FallbackSummary(lines) : summary };
    }

    private string FallbackSummary(string[] lines)
    {
        var source = Section("State") is { Body.Length: > 0 } state ? state
            : Section("Now") is { Body.Length: > 0 } now ? now
            : Sections.FirstOrDefault(section => section.Body.Length > 0);
        if (source is null)
            return "";
        var first = Markdown.OutsideFences(lines, source.From, source.To).Select(i => lines[i].Trim()).FirstOrDefault(line => line.Length > 0);
        if (first is null)
            return "";
        var line = ListMarker().Replace(first, "");
        return FirstSentence().Match(line) is { Success: true } sentence ? sentence.Value : line;
    }

    [GeneratedRegex(@"^(?:[-*+]|\d+[.)])\s+")]
    private static partial Regex ListMarker();

    [GeneratedRegex(@"^.+?(?:[.!?](?=\s|$)|[。！？])")]
    private static partial Regex FirstSentence();
}
