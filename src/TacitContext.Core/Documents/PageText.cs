using System.Globalization;
using TacitContext.Core.Formats;

namespace TacitContext.Core.Documents;

/// <summary>
/// pages/&lt;slug&gt;.md. Frontmatter carries title, summary and updated; Links are the wikilink targets of the body
/// outside code.
/// </summary>
internal sealed record PageText(
    string? Title,
    string? Summary,
    DateOnly? Updated,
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

        var rawTitle = header.Scalar("title")?.Trim();
        var title = string.IsNullOrEmpty(rawTitle) ? null : rawTitle;
        if (known && title is null)
            problems.Add(HeaderProblems.Issue("title", "The page has no title."));
        else if (title is not null && IsMultiline(title))
            problems.Add(HeaderProblems.Issue("title", "The title must be a single line."));

        var rawSummary = header.Scalar("summary")?.Trim();
        var summary = string.IsNullOrEmpty(rawSummary) ? null : rawSummary;
        if (known && summary is null)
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

        var hasBody = Markdown.Join(lines, header.BodyStart, lineCount).Trim().Length > 0;
        var links = Markdown.WikilinkTargets(lines, header.BodyStart, lineCount);

        return new PageText(title, summary, updated, links, hasBody, problems);
    }

    private static bool IsMultiline(string value) => value.Contains('\n') || value.Contains('\r');
}
