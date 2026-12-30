using TacitContext.Core.Documents;
using TacitContext.Core.Injection;
using TacitContext.Core.Search;
using TacitContext.Core.Settings;

namespace TacitContext.Core.Service;

internal sealed record PageWorkstreamRef(string Name, string Status);

internal sealed record PageItem(
    string Slug,
    string Path,
    string Title,
    string Summary,
    DateOnly? Updated,
    int Lines,
    IReadOnlyList<PageWorkstreamRef> Workstreams);

internal sealed record PageLinkRef(string Slug, string Title, string Summary);

internal sealed record PageWorkstreamBacklink(string Name, string Status, string Summary);

internal sealed record PageBacklinks(
    IReadOnlyList<PageWorkstreamBacklink> Workstreams,
    IReadOnlyList<PageLinkRef> Pages);

internal sealed record PageDocument(
    string Slug,
    string Text,
    string Title,
    string Summary,
    DateOnly? Updated,
    IReadOnlyList<PageLinkRef> Links,
    PageBacklinks ReferencedBy);

internal sealed record ReferencedPage(string Slug, string Path, string Title, string Summary);

internal sealed record WorkstreamItem(string Name, string Status, string Summary);

internal sealed record WorkstreamDocument(
    string Name,
    string Status,
    string Summary,
    string Text,
    IReadOnlyList<ReferencedPage> ReferencedPages);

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
    RawIndex index,
    TimeProvider? time = null)
{
    public const int DefaultRawLimit = 50;

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    private sealed record LoadedWorkstream(string Name, string Status, string Summary, HashSet<string> DirectPageLinks);

    private sealed record LoadedPage(string Slug, string Text, PageText Parsed, int Lines);

    public IReadOnlyList<PageItem> Pages(string? ws = null, bool standalone = false)
    {
        var trimmedWs = string.IsNullOrWhiteSpace(ws) ? null : ws.Trim();
        if (trimmedWs is not null && standalone)
            throw new TacitException(TacitError.RequestInvalid, "Specify either ws or standalone, not both.");

        var workstreams = LoadAllWorkstreams();
        LoadedWorkstream? targetWs = null;
        if (trimmedWs is not null)
        {
            if (!Markdown.IsSlug(trimmedWs)
                || workstreams.FirstOrDefault(item => string.Equals(item.Name, trimmedWs, StringComparison.Ordinal)) is not { } found)
                throw new TacitException(TacitError.ContextNotFound, $"There is no workstream {trimmedWs}.");
            targetWs = found;
        }

        var workstreamsByPage = new Dictionary<string, List<PageWorkstreamRef>>(StringComparer.Ordinal);
        foreach (var item in workstreams)
        {
            var reference = new PageWorkstreamRef(item.Name, item.Status);
            foreach (var pageSlug in item.DirectPageLinks)
            {
                if (!workstreamsByPage.TryGetValue(pageSlug, out var list))
                {
                    list = [];
                    workstreamsByPage[pageSlug] = list;
                }
                list.Add(reference);
            }
        }

        var pages = LoadAllPages()
            .Select(file =>
            {
                IReadOnlyList<PageWorkstreamRef> linked = workstreamsByPage.TryGetValue(file.Slug, out var refs)
                    ? refs
                    : [];
                return new PageItem(
                    file.Slug,
                    $"pages/{file.Slug}.md",
                    file.Parsed.Title ?? file.Slug,
                    file.Parsed.Summary ?? "",
                    file.Parsed.Updated,
                    file.Lines,
                    linked);
            });

        if (targetWs is not null)
            pages = pages.Where(page => targetWs.DirectPageLinks.Contains(page.Slug));
        else if (standalone)
            pages = pages.Where(page => page.Workstreams.Count == 0);

        return pages
            .OrderByDescending(page => page.Updated.HasValue)
            .ThenByDescending(page => page.Updated)
            .ThenBy(page => page.Slug, StringComparer.Ordinal)
            .ToList();
    }

    public PageDocument? Page(string slug)
    {
        if (!Markdown.IsSlug(slug) || Load(Path.Combine(contextPath, "pages", slug + ".md")) is not { } text)
            return null;

        var parsed = PageText.Parse(text);
        var allPages = LoadAllPages();
        var pagesBySlug = allPages.ToDictionary(item => item.Slug, StringComparer.Ordinal);

        var links = new List<PageLinkRef>();
        var seenLinks = new HashSet<string>(StringComparer.Ordinal);
        foreach (var targetSlug in parsed.Links)
        {
            if (string.Equals(targetSlug, slug, StringComparison.Ordinal) || !seenLinks.Add(targetSlug))
                continue;
            if (!pagesBySlug.TryGetValue(targetSlug, out var target))
                continue;
            links.Add(new PageLinkRef(target.Slug, target.Parsed.Title ?? target.Slug, target.Parsed.Summary ?? ""));
        }

        var backlinkWorkstreams = LoadAllWorkstreams()
            .Where(ws => ws.DirectPageLinks.Contains(slug))
            .Select(ws => new PageWorkstreamBacklink(ws.Name, ws.Status, ws.Summary))
            .ToList();

        var backlinkPages = allPages
            .Where(other => !string.Equals(other.Slug, slug, StringComparison.Ordinal)
                && other.Parsed.Links.Any(link => string.Equals(link, slug, StringComparison.Ordinal)))
            .OrderByDescending(other => other.Parsed.Updated.HasValue)
            .ThenByDescending(other => other.Parsed.Updated)
            .ThenBy(other => other.Slug, StringComparer.Ordinal)
            .Select(other => new PageLinkRef(other.Slug, other.Parsed.Title ?? other.Slug, other.Parsed.Summary ?? ""))
            .ToList();

        return new PageDocument(
            slug,
            text,
            parsed.Title ?? slug,
            parsed.Summary ?? "",
            parsed.Updated,
            links,
            new PageBacklinks(backlinkWorkstreams, backlinkPages));
    }

    public IReadOnlyList<WorkstreamItem> Workstreams() =>
        LoadAllWorkstreams()
            .Select(item => new WorkstreamItem(item.Name, item.Status, item.Summary))
            .ToList();

    internal static int StatusOrder(string status) => status switch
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
        var parsed = WorkstreamText.Parse(text);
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

        return new WorkstreamDocument(name, parsed.Status ?? "active", parsed.Summary, text, referenced);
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

    private List<LoadedWorkstream> LoadAllWorkstreams()
    {
        var folder = Path.Combine(contextPath, "workstreams");
        if (!Directory.Exists(folder))
            return [];
        var list = new List<LoadedWorkstream>();
        foreach (var path in Directory.EnumerateFiles(folder, "*.md"))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (!Markdown.IsSlug(name) || Load(path) is not { } text)
                continue;
            var ws = WorkstreamText.Parse(text);
            var lines = Markdown.Lines(text);
            var lineCount = Markdown.LineCount(lines);
            var bodyStart = Markdown.ReadFrontMatter(lines).BodyStart;
            var directLinks = Markdown.WikilinkTargets(lines, bodyStart, lineCount)
                .Where(Markdown.IsSlug)
                .ToHashSet(StringComparer.Ordinal);
            list.Add(new LoadedWorkstream(name, ws.Status ?? "active", ws.Summary, directLinks));
        }

        return list
            .OrderBy(item => StatusOrder(item.Status))
            .ThenBy(item => item.Name, StringComparer.Ordinal)
            .ToList();
    }

    private List<LoadedPage> LoadAllPages()
    {
        var folder = Path.Combine(contextPath, "pages");
        if (!Directory.Exists(folder))
            return [];
        var list = new List<LoadedPage>();
        foreach (var path in Directory.EnumerateFiles(folder, "*.md"))
        {
            var slug = Path.GetFileNameWithoutExtension(path);
            if (!Markdown.IsSlug(slug) || Load(path) is not { } text)
                continue;
            var lines = Markdown.Lines(text);
            list.Add(new LoadedPage(slug, text, PageText.Parse(text), Markdown.LineCount(lines)));
        }
        return list;
    }

    private bool IsClient(string tag) =>
        ClientPresets.IsKnownClient(tag)
        || clients.Contains(tag, StringComparer.OrdinalIgnoreCase);

    private static string? Load(string path) => File.Exists(path) ? TextFile.Read(path)?.Text : null;
}
