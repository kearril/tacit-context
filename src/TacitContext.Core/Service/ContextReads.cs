using TacitContext.Core.Configuration;
using TacitContext.Core.Documents;
using TacitContext.Core.Injection;
using TacitContext.Core.Search;
using TacitContext.Core.Settings;

namespace TacitContext.Core.Service;

internal sealed record PageItem(string Slug, string Path, string Title, string Summary, DateOnly? Updated, int Lines);

internal sealed record PageDocument(string Slug, string Text);

internal sealed record ReferencedPage(string Slug, string Path, string Title, string Summary);

internal sealed record WorkstreamItem(string Name, string Status, string Summary);

internal sealed record WorkstreamDocument(string Name, string Text, IReadOnlyList<ReferencedPage> ReferencedPages);

internal sealed record GraphNode(
    string Id,
    string Kind,
    string Slug,
    string Title,
    string Summary,
    string? Status,
    DateOnly? Updated,
    string? Client = null,
    int? Entries = null);

internal sealed record GraphEdge(string Source, string Target);

internal sealed record ContextGraph(IReadOnlyList<GraphNode> Nodes, IReadOnlyList<GraphEdge> Edges);

internal sealed record RuleGroup(string Section, IReadOnlyList<string> Rules);

internal sealed record DomainRules(string Domain, string? Trigger, IReadOnlyList<RuleGroup> Sections);

/// <summary>A transcript in the list: where it was kept, its start and last active times, line count, title and workspace.</summary>
internal sealed record RawItem(
    string Id,
    string Machine,
    string Client,
    string? Started,
    string? Ended,
    int Entries,
    string? Title,
    string? Cwd = null,
    string? Project = null,
    string? ShortId = null);

internal sealed record RawLines(
    string Id,
    int From,
    int To,
    int Total,
    IReadOnlyList<string> Lines,
    string? Title = null,
    string? Cwd = null,
    string? ShortId = null);

internal sealed record RawOutlineTurn(
    int Turn,
    int LineFrom,
    int LineTo,
    string? Timestamp,
    string? UserPreview,
    string? AssistantPreview,
    int AssistantChars,
    int ToolCount);

internal sealed record RawOutline(
    string Id,
    int TotalLines,
    int TotalTurns,
    string? Title,
    string? Cwd,
    IReadOnlyList<RawOutlineTurn> Turns,
    string? ShortId = null);

/// <summary>
/// What the CLI and the API read from context/ and raw/: pages, workstreams and persona directly from files;
/// raw session listings from the synchronized raw_sessions index table; transcript lines directly from raw/*.jsonl.
/// </summary>
internal sealed partial class ContextReads(
    string contextPath,
    string rawPath,
    string machine,
    IReadOnlyCollection<string> clients,
    SearchIndex index,
    TimeProvider? time = null)
{
    public const int DefaultRawLimit = 50;
    public const int MaxGraphRawSessions = 1500;

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public IReadOnlyList<PageItem> Pages(int? limit = null)
    {
        var folder = Path.Combine(contextPath, "pages");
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
        Markdown.IsSlug(slug) && Load(Path.Combine(contextPath, "pages", slug + ".md")) is { } text ? new PageDocument(slug, text) : null;

    public IReadOnlyList<WorkstreamItem> Workstreams()
    {
        var folder = Path.Combine(contextPath, "workstreams");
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
        if (!Markdown.IsSlug(name) || Load(Path.Combine(contextPath, "workstreams", name + ".md")) is not { } text)
            return null;
        var lines = Markdown.Lines(text);
        var lineCount = Markdown.LineCount(lines);
        var bodyStart = Markdown.ReadFrontMatter(lines).BodyStart;
        var referenced = new List<ReferencedPage>();
        foreach (var slug in Markdown.WikilinkTargets(lines, bodyStart, lineCount))
        {
            if (!Markdown.IsSlug(slug))
                continue;
            if (Load(Path.Combine(contextPath, "pages", slug + ".md")) is not { } pageText)
                continue;
            var page = PageText.Parse(pageText);
            referenced.Add(new ReferencedPage(slug, $"pages/{slug}.md", page.Title ?? slug, page.Summary ?? ""));
        }

        return new WorkstreamDocument(name, text, referenced);
    }

    public string? Persona() => Load(Path.Combine(contextPath, "persona.md"));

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

    private bool IsClient(string tag) =>
        ClientPresets.IsKnownClient(tag)
        || clients.Contains(tag, StringComparer.OrdinalIgnoreCase);

    // Null when the file is missing or not valid UTF-8: a read shows what it can.
    private static string? Load(string path) => File.Exists(path) ? TextFile.Read(path)?.Text : null;
}
