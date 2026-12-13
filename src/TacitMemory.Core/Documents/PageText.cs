using System.Globalization;
using TacitMemory.Core.Formats;

namespace TacitMemory.Core.Documents;

/// <summary>
/// pages/&lt;slug&gt;.md. Frontmatter carries title, summary and updated; Links are the wikilink targets of the body
/// outside code.
/// </summary>
internal sealed record PageText(
    string? Title,
    string? Summary,
    DateOnly? Updated,
    IReadOnlyList<MarkdownSection> Sections,
    IReadOnlyList<string> Links,
    bool HasBody,
    IReadOnlyList<FormatIssue> Problems)
{
    private static readonly IReadOnlyList<string> HeaderKeys = ["title", "summary", "updated"];

    public static PageText Parse(string text)
    {
        var lines = Markdown.Lines(text);
        var lineCount = Markdown.LineCount(lines);
        var header = Markdown.ReadFrontMatter(lines);
        var problems = HeaderProblems.Of(header, HeaderKeys);
        var known = header.Root is not null;

        var title = header.Scalar("title")?.Trim();
        if (known && string.IsNullOrEmpty(title))
            problems.Add(HeaderProblems.Issue("title", "The page has no title."));
        else if (title is not null && IsMultiline(title))
            problems.Add(HeaderProblems.Issue("title", "The title must be a single line."));

        var summary = header.Scalar("summary")?.Trim();
        if (known && string.IsNullOrEmpty(summary))
            problems.Add(HeaderProblems.Issue("summary", "The page has no summary."));
        else if (summary is not null && IsMultiline(summary))
            problems.Add(HeaderProblems.Issue("summary", "The summary must be a single line."));

        DateOnly? updated = null;
        if (header.Node("updated") is not null)
        {
            var day = header.Scalar("updated");
            if (day is not null && DateOnly.TryParseExact(day.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                updated = parsed;
            else
                problems.Add(HeaderProblems.Issue("updated", $"Updated date \"{day ?? ""}\" must be YYYY-MM-DD."));
        }

        var sections = Markdown.Sections(lines, header.BodyStart, lineCount, level: 2);
        var hasBody = Markdown.Join(lines, header.BodyStart, lineCount).Trim().Length > 0;
        var links = Markdown.WikilinkTargets(lines, header.BodyStart, lineCount);

        return new PageText(title, summary, updated, sections, links, hasBody, problems);
    }

    private static bool IsMultiline(string value) => value.Contains('\n') || value.Contains('\r');
}
