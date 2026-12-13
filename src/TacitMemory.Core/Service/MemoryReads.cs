using TacitMemory.Core.Documents;
using TacitMemory.Core.Injection;
using TacitMemory.Core.Transcripts;

namespace TacitMemory.Core.Service;

internal sealed record PageItem(string Slug, string Path, string Title, string Summary, DateOnly? Updated, int Lines);

internal sealed record PageDocument(string Slug, string Text);

internal sealed record ReferencedPage(string Slug, string Path, string Title, string Summary);

internal sealed record WorkstreamItem(string Name, string Status, string Summary);

internal sealed record WorkstreamDocument(string Name, string Text, IReadOnlyList<ReferencedPage> ReferencedPages);

internal sealed record RuleGroup(string Section, IReadOnlyList<string> Rules);

internal sealed record DomainRules(string Domain, string? Trigger, IReadOnlyList<RuleGroup> Sections);

/// <summary>A transcript in the list: where it was kept, its start and last active times, line count and display title.</summary>
internal sealed record RawItem(string Id, string Machine, string Client, string? Started, string? Ended, int Entries, string? Title);

internal sealed record RawLines(string Id, int From, int To, int Total, IReadOnlyList<string> Lines);

/// <summary>
/// What the CLI and the API read from memory/ and raw/: straight from the files, which are the source of truth, so a
/// read never waits for a write.
/// </summary>
internal sealed partial class MemoryReads(string memoryPath, string rawPath, string machine, IReadOnlyCollection<string> clients)
{
    public const int DefaultRawLimit = 50;

    public IReadOnlyList<PageItem> Pages(int? limit = null)
    {
        var folder = Path.Combine(memoryPath, "pages");
        if (!Directory.Exists(folder))
            return [];
        var pages = Directory.EnumerateFiles(folder, "*.md")
            .Select(path => (Slug: Path.GetFileNameWithoutExtension(path), Text: Load(path)))
            .Where(file => Markdown.IsSlug(file.Slug))
            .SelectMany(file => file.Text is { } text
                ? [(file.Slug, Page: PageText.Parse(text), Lines: Markdown.LineCount(Markdown.Lines(text)))]
                : Array.Empty<(string Slug, PageText Page, int Lines)>())
            .Select(file => new PageItem(
                file.Slug,
                $"pages/{file.Slug}.md",
                file.Page.Title ?? file.Slug,
                file.Page.Summary ?? "",
                file.Page.Updated,
                file.Lines))
            .OrderByDescending(page => page.Updated.HasValue)
            .ThenByDescending(page => page.Updated)
            .ThenBy(page => page.Slug, StringComparer.Ordinal);
        return limit is > 0 ? pages.Take(limit.Value).ToList() : pages.ToList();
    }

    public PageDocument? Page(string slug) =>
        Markdown.IsSlug(slug) && Load(Path.Combine(memoryPath, "pages", slug + ".md")) is { } text ? new PageDocument(slug, text) : null;

    public IReadOnlyList<WorkstreamItem> Workstreams()
    {
        var folder = Path.Combine(memoryPath, "workstreams");
        if (!Directory.Exists(folder))
            return [];
        return Directory.EnumerateFiles(folder, "*.md")
            .Select(path => (Name: Path.GetFileNameWithoutExtension(path), Text: Load(path)))
            .Where(file => Markdown.IsSlug(file.Name))
            .SelectMany(file => file.Text is { } text ? [(file.Name, Workstream: WorkstreamText.Parse(text))] : Array.Empty<(string Name, WorkstreamText Workstream)>())
            .Select(file => new WorkstreamItem(file.Name, file.Workstream.Status ?? "active", file.Workstream.Summary))
            .OrderBy(item => StatusOrder(item.Status))
            .ThenBy(item => item.Name, StringComparer.Ordinal)
            .ToList();
    }

    private static int StatusOrder(string status) => status switch
    {
        "active" => 0,
        "paused" => 1,
        "done" => 2,
        _ => 3,
    };

    public WorkstreamDocument? Workstream(string name)
    {
        if (!Markdown.IsSlug(name) || Load(Path.Combine(memoryPath, "workstreams", name + ".md")) is not { } text)
            return null;
        var lines = Markdown.Lines(text);
        var lineCount = Markdown.LineCount(lines);
        var bodyStart = Markdown.ReadFrontMatter(lines).BodyStart;
        var referenced = new List<ReferencedPage>();
        foreach (var slug in Markdown.WikilinkTargets(lines, bodyStart, lineCount))
        {
            if (!Markdown.IsSlug(slug))
                continue;
            if (Load(Path.Combine(memoryPath, "pages", slug + ".md")) is not { } pageText)
                continue;
            var page = PageText.Parse(pageText);
            referenced.Add(new ReferencedPage(slug, $"pages/{slug}.md", page.Title ?? slug, page.Summary ?? ""));
        }

        return new WorkstreamDocument(name, text, referenced);
    }

    public string? Persona() => Load(Path.Combine(memoryPath, "persona.md"));

    /// <summary>
    /// The rules of a domain as they apply here. With a client, a rule applies when its tags name this machine or that
    /// client, and is shown without them. Without one, rules for other machines are dropped and rules that name a client
    /// are kept as written, tags and all; rules for this machine alone are shown without their tags.
    /// </summary>
    public DomainRules? PersonaDomain(string domain, string? client)
    {
        if (Persona() is not { } text || PersonaText.Parse(text).Domain(domain) is not { } found)
            return null;
        string? Shown(PersonaRule rule)
        {
            if (rule.Tags is null)
                return rule.Text;
            if (client is not null)
                return rule.Tags.Matches(machine, client) ? rule.Text : null;
            bool Here(string tag) => tag.Equals(machine, StringComparison.OrdinalIgnoreCase);
            if (rule.Tags.Clauses.All(clause => clause.Any(Here)))
                return rule.Text;
            return rule.Tags.Clauses.All(clause => clause.Any(tag => Here(tag) || IsClient(tag))) ? $"{rule.Tags} {rule.Text}" : null;
        }

        var sections = found.Sections
            .Select(section => new RuleGroup(section.Name, section.Rules.Select(Shown).OfType<string>().ToList()))
            .Where(section => section.Rules.Count > 0)
            .ToList();
        return new DomainRules(found.Slug, found.Trigger, sections);
    }

    public IReadOnlyList<RawItem> RawSessions(string? machineName, string? client, string? month, int? limit = null)
    {
        if (!Directory.Exists(rawPath))
            return [];
        var sessions = Directory.EnumerateFiles(rawPath, "*.jsonl", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(rawPath, path).Replace('\\', '/'))
            .Where(relative => !relative.StartsWith(".git/", StringComparison.Ordinal) && relative.Count(c => c == '/') == 3)
            .Select(relative => (Id: relative[..^".jsonl".Length], Parts: relative.Split('/')))
            .Where(file => (machineName is null || file.Parts[0] == machineName)
                && (client is null || file.Parts[1] == client)
                && (month is null || string.CompareOrdinal(file.Parts[2], month) <= 0))
            .Select(file => (Item: Summary(file.Id, file.Parts[0], file.Parts[1]), FolderMonth: file.Parts[2]))
            .Where(pair => pair.Item is not null && (month is null || ActiveMonth(pair.Item!, pair.FolderMonth) == month))
            .Select(pair => pair.Item!)
            .OrderByDescending(item => item.Ended ?? item.Started ?? "", StringComparer.Ordinal)
            .ThenBy(item => item.Id, StringComparer.Ordinal);
        return limit is > 0 ? sessions.Take(limit.Value).ToList() : sessions.ToList();
    }

    private static string ActiveMonth(RawItem item, string folderMonth)
    {
        var stamp = item.Ended ?? item.Started;
        return stamp is { Length: >= 7 } ? stamp[..7] : folderMonth;
    }

    /// <summary>
    /// Lines of a transcript, 1-based. The id may carry "raw:" and a "#L&lt;from&gt;-&lt;to&gt;" suffix, which stands for
    /// from and limit. Null when there is no such transcript.
    /// </summary>
    public RawLines? Raw(string id, int? from, int? limit)
    {
        var bare = id.StartsWith("raw:", StringComparison.Ordinal) ? id[4..] : id;
        var hash = bare.IndexOf("#L", StringComparison.Ordinal);
        if (hash >= 0)
        {
            var range = bare[(hash + 2)..].Split('-');
            bare = bare[..hash];
            if (int.TryParse(range[0], out var start))
            {
                from = start;
                limit = range.Length > 1 && int.TryParse(range[1], out var end) && end >= start ? end - start + 1 : 1;
            }
        }

        // Four plain names: no drive, separator or dot segment can lead outside raw/.
        if (bare.Split('/') is not { Length: 4 } parts || !parts.All(part => RawName().IsMatch(part)))
            return null;
        if (ReadLines(bare) is not { } lines)
            return null;
        var first = Math.Max(1, from ?? 1);
        var count = Math.Max(0, limit ?? DefaultRawLimit);
        var shown = lines.Skip(first - 1).Take(count).ToList();
        return new RawLines(bare, first, first + shown.Count - 1, lines.Length, shown);
    }

    private bool IsClient(string tag) =>
        SessionFormats.Names.Contains(tag, StringComparer.OrdinalIgnoreCase)
        || tag.Equals("agy", StringComparison.OrdinalIgnoreCase)
        || clients.Contains(tag, StringComparer.OrdinalIgnoreCase);

    // Single streaming pass over the transcript file; null when the file vanished between listing and reading.
    private RawItem? Summary(string id, string machineName, string client)
    {
        var path = Path.Combine(rawPath, id + ".jsonl");
        return TranscriptFiles.ReadSummary(path) is { } summary
            ? new RawItem(id, machineName, client, summary.Started, summary.Ended, summary.Entries, summary.Title)
            : null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9._-]*$")]
    private static partial System.Text.RegularExpressions.Regex RawName();

    // Null when the file is missing or not valid UTF-8: a read shows what it can.
    private static string? Load(string path) => File.Exists(path) ? TextFile.Read(path)?.Text : null;

    private string[]? ReadLines(string id) =>
        Load(Path.Combine(rawPath, id + ".jsonl")) is { } text ? text.Split('\n', StringSplitOptions.RemoveEmptyEntries) : null;
}
