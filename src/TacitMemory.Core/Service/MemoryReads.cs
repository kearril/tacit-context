using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using TacitMemory.Core.Documents;
using TacitMemory.Core.Injection;
using TacitMemory.Core.Search;
using TacitMemory.Core.Settings;
using TacitMemory.Core.Transcripts;

namespace TacitMemory.Core.Service;

internal sealed record PageItem(string Slug, string Path, string Title, string Summary, DateOnly? Updated, int Lines);

internal sealed record PageDocument(string Slug, string Text);

internal sealed record ReferencedPage(string Slug, string Path, string Title, string Summary);

internal sealed record WorkstreamItem(string Name, string Status, string Summary);

internal sealed record WorkstreamDocument(string Name, string Text, IReadOnlyList<ReferencedPage> ReferencedPages);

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
    string? Project = null);

internal sealed record RawLines(
    string Id,
    int From,
    int To,
    int Total,
    IReadOnlyList<string> Lines,
    string? Title = null,
    string? Cwd = null);

/// <summary>
/// What the CLI and the API read from memory/ and raw/: pages, workstreams and persona directly from files;
/// raw session listings from the synchronized raw_sessions index table; transcript lines directly from raw/*.jsonl.
/// </summary>
internal sealed partial class MemoryReads(
    string memoryPath,
    string rawPath,
    string machine,
    IReadOnlyCollection<string> clients,
    SearchIndex? index = null,
    TimeProvider? time = null)
{
    public const int DefaultRawLimit = 50;

    private readonly TimeProvider _time = time ?? TimeProvider.System;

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

    public IReadOnlyList<RawItem> RawSessions(
        string? machineName,
        string? client,
        string? month,
        int? limit = null,
        string? cwd = null,
        string? since = null)
    {
        var validatedMonth = RawTimeRange.ValidateMonth(month);
        var filter = RawTimeRange.BuildFilter(machineName, client, cwd, since, until: null, _time);

        if (index is not null)
        {
            return index.ListRawSessions(filter, validatedMonth, limit)
                .Select(row =>
                {
                    var rowCwd = row.Cwd.Length > 0 ? row.Cwd : null;
                    return new RawItem(
                        row.Id,
                        row.Machine,
                        row.Client,
                        row.Started.Length > 0 ? row.Started : null,
                        row.Ended.Length > 0 ? row.Ended : null,
                        row.Entries,
                        row.Title.Length > 0 ? row.Title : null,
                        rowCwd,
                        TranscriptFiles.ProjectName(rowCwd));
                })
                .ToList();
        }

        // Fallback for unit tests constructing MemoryReads without a SearchIndex.
        if (!Directory.Exists(rawPath))
            return [];
        var cwdLower = filter.Cwd?.Replace('\\', '/').ToLowerInvariant();
        var sessions = Directory.EnumerateFiles(rawPath, "*.jsonl", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(rawPath, path).Replace('\\', '/'))
            .Where(relative => !relative.StartsWith(".git/", StringComparison.Ordinal) && relative.Count(c => c == '/') == 3)
            .Select(relative => (Id: relative[..^".jsonl".Length], Parts: relative.Split('/')))
            .Where(file => (filter.Machine is null || file.Parts[0] == filter.Machine)
                && (filter.Client is null || file.Parts[1] == filter.Client))
            .Select(file => (Item: Summary(file.Id, file.Parts[0], file.Parts[1]), FolderMonth: file.Parts[2]))
            .Where(pair => pair.Item is not null
                && (validatedMonth is null || ActiveMonth(pair.Item!, pair.FolderMonth) == validatedMonth)
                && (cwdLower is null || (pair.Item!.Cwd is { } c && c.ToLowerInvariant().Contains(cwdLower, StringComparison.Ordinal)))
                && (filter.SinceUtc is null || (pair.Item!.Ended is { Length: > 0 } e && string.CompareOrdinal(e, filter.SinceUtc) >= 0)))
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
    /// Lines of a transcript, 1-based. Supports #L&lt;from&gt;[-&lt;to&gt;], --from, --to, --limit and --tail.
    /// Throws <see cref="TacitException"/> with <see cref="TacitError.RequestInvalid"/> on invalid or conflicting ranges,
    /// and returns null when the transcript does not exist.
    /// </summary>
    public RawLines? Raw(string id, int? from = null, int? limit = null, int? to = null, int? tail = null)
    {
        var bare = id.StartsWith("raw:", StringComparison.Ordinal) ? id[4..] : id;
        var hash = bare.IndexOf('#');
        if (hash >= 0)
        {
            if (tail.HasValue || from.HasValue || to.HasValue)
                throw new TacitException(TacitError.RequestInvalid, "Cannot combine a #L line range with from, to or tail.");
            var fragment = bare[hash..];
            bare = bare[..hash];
            var match = LineRangeFragment().Match(fragment);
            if (!match.Success
                || !int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var start)
                || start < 1)
                throw new TacitException(TacitError.RequestInvalid, $"\"{fragment}\" is not a valid line range (use #L<from> or #L<from>-<to>).");
            var end = start;
            if (match.Groups[2].Success)
            {
                if (!int.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out end) || end < start)
                    throw new TacitException(TacitError.RequestInvalid, $"\"{fragment}\" is not a valid line range (end must be >= start).");
            }

            from = start;
            to = end;
        }

        if (tail.HasValue && (from.HasValue || to.HasValue))
            throw new TacitException(TacitError.RequestInvalid, "Cannot combine tail with from or to.");
        if (from is <= 0)
            throw new TacitException(TacitError.RequestInvalid, "from must be at least 1.");
        if (to is <= 0)
            throw new TacitException(TacitError.RequestInvalid, "to must be at least 1.");
        if (limit is <= 0)
            throw new TacitException(TacitError.RequestInvalid, "limit must be at least 1.");
        if (tail is <= 0)
            throw new TacitException(TacitError.RequestInvalid, "tail must be at least 1.");
        if (from.HasValue && to.HasValue && to.Value < from.Value)
            throw new TacitException(TacitError.RequestInvalid, "to must be greater than or equal to from.");

        // Four plain names: no drive, separator or dot segment can lead outside raw/.
        if (bare.Split('/') is not { Length: 4 } parts || !parts.All(part => TranscriptCollector.SafeId().IsMatch(part)))
            return null;
        if (ReadLines(bare) is not { } lines)
            return null;

        var (title, cwd) = ReadHeader(lines);

        int first;
        List<string> shown;
        if (tail.HasValue)
        {
            if (lines.Length == 0)
            {
                first = 1;
                shown = [];
            }
            else
            {
                first = Math.Max(1, lines.Length - tail.Value + 1);
                var count = lines.Length - first + 1;
                if (limit.HasValue)
                    count = Math.Min(count, limit.Value);
                shown = lines.Skip(first - 1).Take(count).ToList();
            }
        }
        else if (to.HasValue)
        {
            first = from ?? 1;
            var maxEnd = limit.HasValue ? Math.Min(to.Value, first + limit.Value - 1) : to.Value;
            var count = Math.Max(0, maxEnd - first + 1);
            shown = first > lines.Length ? [] : lines.Skip(first - 1).Take(count).ToList();
        }
        else
        {
            first = from ?? 1;
            var count = limit ?? DefaultRawLimit;
            shown = first > lines.Length ? [] : lines.Skip(first - 1).Take(count).ToList();
        }

        var actualTo = shown.Count == 0 ? first - 1 : first + shown.Count - 1;
        return new RawLines(bare, first, actualTo, lines.Length, shown, title, cwd);
    }

    private static (string? Title, string? Cwd) ReadHeader(string[] lines)
    {
        string? title = null;
        string? firstUser = null;
        string? cwd = null;

        foreach (var line in lines)
        {
            try
            {
                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    continue;
                var role = root.TryGetProperty("role", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
                if (role == "meta")
                {
                    if (title is null && root.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(t.GetString()))
                        title = TranscriptFiles.Cut(t.GetString()!);
                    if (cwd is null && root.TryGetProperty("cwd", out var c) && c.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(c.GetString()))
                        cwd = c.GetString()!.Replace('\\', '/').Trim();
                    if (title is not null && cwd is not null)
                        break;
                    continue;
                }

                if (title is null && firstUser is null && role == "user"
                    && root.TryGetProperty("text", out var u) && u.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(u.GetString()))
                    firstUser = TranscriptFiles.Cut(u.GetString()!);
                if ((title ?? firstUser) is not null)
                    break;
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException)
            {
            }
        }

        return (title ?? firstUser, cwd);
    }

    private bool IsClient(string tag) =>
        ClientPresets.IsKnownClient(tag)
        || clients.Contains(tag, StringComparer.OrdinalIgnoreCase);

    private RawItem? Summary(string id, string machineName, string client)
    {
        var path = Path.Combine(rawPath, id + ".jsonl");
        if (TranscriptFiles.ReadSummary(path) is not { } summary)
            return null;
        string? cwd = null;
        if (File.Exists(path))
        {
            using var reader = new StreamReader(path);
            if (reader.ReadLine() is { } firstLine && TranscriptFiles.TryReadMeta(firstLine) is { Cwd: { Length: > 0 } c })
                cwd = c;
        }
        var started = TranscriptCollector.NormalizeTimestamp(summary.Started);
        var ended = TranscriptCollector.NormalizeTimestamp(summary.Ended) ?? started;
        return new RawItem(id, machineName, client, started, ended, summary.Entries, summary.Title, cwd, TranscriptFiles.ProjectName(cwd));
    }

    [GeneratedRegex(@"^#L(\d+)(?:-(\d+))?$")]
    private static partial Regex LineRangeFragment();

    // Null when the file is missing or not valid UTF-8: a read shows what it can.
    private static string? Load(string path) => File.Exists(path) ? TextFile.Read(path)?.Text : null;

    private string[]? ReadLines(string id) =>
        Load(Path.Combine(rawPath, id + ".jsonl")) is { } text ? text.Split('\n', StringSplitOptions.RemoveEmptyEntries) : null;
}
