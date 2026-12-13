using System.Text.RegularExpressions;
using TacitContext.Core.Decisions;
using TacitContext.Core.Formats;
using TacitContext.Core.Injection;

namespace TacitContext.Core.Documents;

/// <summary>
/// Reads a context repository as v2 does and lists everything v2 would warn about or not read: format problems of
/// persona.md, workstreams and pages; wikilinks to pages that do not exist; high-confidence secrets; and what a v1
/// repository leaves behind (recent/, workstreams.md, nested pages, source comments, v1 section names). It only reads.
/// </summary>
internal static partial class ContextCheck
{
    // Hidden entries (.obsidian, .DS_Store) and links are skipped: v2 reads neither, and a link may loop. Only Unix counts
    // a leading dot as hidden; Windows goes by the attribute, so dot names are also skipped by name below.
    private static readonly EnumerationOptions Nested = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
    };

    /// <summary>One line per problem, as <c>path: what</c>, sorted by path; empty when the repository is clean v2.</summary>
    public static IReadOnlyList<string> Run(string contextPath)
    {
        if (!Directory.Exists(contextPath))
            return [$"{contextPath}: " + (File.Exists(contextPath) ? "a file, not a folder." : "the folder does not exist.")];

        var problems = new List<string>();
        foreach (var leftover in new[] { "recent", "workstreams.md" })
            if (Path.Exists(Path.Combine(contextPath, leftover)))
                problems.Add($"{leftover}: v1 only; v2 keeps work in workstreams/<name>.md and does not read this.");

        if (Read(contextPath, "persona.md", problems, PersonaText.Parse, persona => persona.Problems) is { } personaText)
        {
            problems.AddRange(PersonaLeftovers(personaText.Text));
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

    /// <summary>The .md files v2 reads in a folder, as relative paths; nested ones and names that are not slugs are reported instead.</summary>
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

    /// <summary>What the persona parser accepts but a v1 persona means differently.</summary>
    private static IEnumerable<string> PersonaLeftovers(string text)
    {
        var lines = Markdown.Lines(text);
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.TrimStart().StartsWith("<!--", StringComparison.Ordinal))
                yield return $"persona.md: line {i + 1}: a v1 source comment; v2 would read it as part of the rule above.";
            else if (V1Subsection().Match(line) is { Success: true } heading)
                yield return $"persona.md: line {i + 1}: \"### {heading.Groups[1].Value}\" is a v1 section name; use Must, Defaults, About me or Capabilities.";
            else if (TagLike().IsMatch(line) && ApplyTags.Split(line.TrimStart()[2..].TrimStart()).Tags is null)
                yield return $"persona.md: line {i + 1}: the {{...}} prefix is not a tag list (a-z, 0-9, '-', joined by ',' or '|'), so the rule would apply everywhere.";
        }
    }

    [GeneratedRegex(@"^###\s+(Red lines|Working rules|Preferences|Profile)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex V1Subsection();

    // A brace prefix without quotes or colons: a tag list meant, not a JSON or template example.
    [GeneratedRegex(@"^\s*-\s+\{[^{}""':\s]*\}\s")]
    private static partial Regex TagLike();
}
