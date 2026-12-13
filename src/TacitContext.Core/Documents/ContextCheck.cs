using System.Text.RegularExpressions;
using TacitContext.Core.Decisions;
using TacitContext.Core.Formats;
using TacitContext.Core.Injection;

namespace TacitContext.Core.Documents;

/// <summary>
/// Reads a context repository and lists format problems of persona.md, workstreams and pages, wikilinks to pages that
/// do not exist, invalid apply-tag prefixes, misplaced files and high-confidence secrets. It only reads.
/// </summary>
internal static partial class ContextCheck
{
    // Hidden entries (.obsidian, .DS_Store) and links are skipped: the service reads neither, and a link may loop. Only
    // Unix counts a leading dot as hidden; Windows goes by the attribute, so dot names are also skipped by name below.
    private static readonly EnumerationOptions Nested = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
    };

    /// <summary>One line per problem, as <c>path: what</c>, sorted by path; empty when the repository is clean.</summary>
    public static IReadOnlyList<string> Run(string contextPath)
    {
        if (!Directory.Exists(contextPath))
            return [$"{contextPath}: " + (File.Exists(contextPath) ? "a file, not a folder." : "the folder does not exist.")];

        var problems = new List<string>();
        if (Read(contextPath, "persona.md", problems, PersonaText.Parse, persona => persona.Problems) is { } personaText)
        {
            problems.AddRange(InvalidApplyTags(personaText.Text));
            CheckSecrets("persona.md", personaText.Text, problems);
        }

        var workstreams = new List<(string Relative, IReadOnlyList<string> Links)>();
        foreach (var relative in Documents(contextPath, "workstreams", "a workstream is workstreams/<name>.md", problems))
        {
            if (Read(contextPath, relative, problems, WorkstreamText.Parse, workstream => workstream.Problems) is not { } read)
                continue;
            CheckSecrets(relative, read.Text, problems);
            var lines = Markdown.Lines(read.Text);
            var lineCount = Markdown.LineCount(lines);
            var bodyStart = Markdown.ReadFrontMatter(lines).BodyStart;
            workstreams.Add((relative, Markdown.WikilinkTargets(lines, bodyStart, lineCount)));
        }

        var pages = new Dictionary<string, PageText>(StringComparer.Ordinal);
        foreach (var relative in Documents(contextPath, "pages", "a page is pages/<slug>.md", problems))
        {
            if (Read(contextPath, relative, problems, PageText.Parse, page => page.Problems) is not { } read)
                continue;
            var page = read.Parsed;
            pages[Path.GetFileNameWithoutExtension(relative)] = page;
            if (page.Updated is null && !page.Problems.Any(issue => issue.Kind == "updated"))
                problems.Add($"{relative}: no updated date.");
            if (!page.HasBody)
                problems.Add($"{relative}: the page has no body.");
            CheckSecrets(relative, read.Text, problems);
        }

        foreach (var (slug, page) in pages)
            foreach (var link in page.Links.Where(link => !pages.ContainsKey(link)).Distinct(StringComparer.Ordinal))
                problems.Add($"pages/{slug}.md: links to [[{link}]], which is not a page.");

        foreach (var (relative, links) in workstreams)
            foreach (var link in links.Where(link => !pages.ContainsKey(link)).Distinct(StringComparer.Ordinal))
                problems.Add($"{relative}: links to [[{link}]], which is not a page.");

        return problems.Order(StringComparer.Ordinal).ToList();
    }

    private static void CheckSecrets(string relative, string text, List<string> problems)
    {
        foreach (var finding in CredentialCheck.FindHighConfidence(text))
            problems.Add($"{relative}: {finding}");
    }

    /// <summary>The .md files read in a folder, as relative paths; nested ones and names that are not slugs are reported instead.</summary>
    private static List<string> Documents(string contextPath, string folder, string rule, List<string> problems)
    {
        var path = Path.Combine(contextPath, folder);
        var read = new List<string>();
        if (!Directory.Exists(path))
            return read;
        foreach (var file in Directory.EnumerateFiles(path, "*.md", Nested))
        {
            var relative = Path.GetRelativePath(contextPath, file).Replace('\\', '/');
            if (relative.Split('/').Any(part => part.StartsWith('.')))
                continue;
            if (Path.GetDirectoryName(file) == path && Markdown.IsSlug(Path.GetFileNameWithoutExtension(file)))
                read.Add(relative);
            else
                problems.Add($"{relative}: not read; {rule}, flat, with a lowercase slug name.");
        }
        return read;
    }

    private static (string Text, T Parsed)? Read<T>(
        string contextPath, string relative, List<string> problems, Func<string, T> parse, Func<T, IReadOnlyList<FormatIssue>> issues)
    {
        var path = Path.Combine(contextPath, relative);
        if (!File.Exists(path))
            return null;
        if (TextFile.Read(path) is not { } file)
        {
            problems.Add($"{relative}: not UTF-8.");
            return null;
        }
        var parsed = parse(file.Text);
        foreach (var issue in issues(parsed))
            problems.Add($"{relative}: {issue.Location} ({issue.Kind}): {issue.Description}");
        return (file.Text, parsed);
    }

    /// <summary>Rules whose <c>{...}</c> prefix looks like an apply-tag list but is not valid syntax.</summary>
    private static IEnumerable<string> InvalidApplyTags(string text)
    {
        var lines = Markdown.Lines(text);
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (TagLike().IsMatch(line) && ApplyTags.Split(line.TrimStart()[2..].TrimStart()).Tags is null)
                yield return $"persona.md: line {i + 1}: the {{...}} prefix is not a tag list (a-z, 0-9, '-', joined by ',' or '|'), so the rule would apply everywhere.";
        }
    }

    // A brace prefix without quotes or colons: a tag list meant, not a JSON or template example.
    [GeneratedRegex(@"^\s*-\s+\{[^{}""':\s]*\}\s")]
    private static partial Regex TagLike();
}
