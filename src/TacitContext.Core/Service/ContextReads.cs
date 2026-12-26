using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using TacitContext.Core.Configuration;
using TacitContext.Core.Documents;
using TacitContext.Core.Injection;
using TacitContext.Core.Search;
using TacitContext.Core.Settings;
using TacitContext.Core.Transcripts;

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

    /// <summary>
    /// Personal knowledge graph of workstreams, pages, and indexed raw sessions, with deduplicated edges for existing
    /// [[wikilink]] targets and project-matched workstream-to-raw links. Self-loops and dangling targets are filtered out.
    /// </summary>
    public ContextGraph Graph()
    {
        var pagesFolder = Path.Combine(contextPath, "pages");
        var pageRecords = new List<(string Slug, PageText Page)>();
        if (Directory.Exists(pagesFolder))
        {
            foreach (var path in Directory.EnumerateFiles(pagesFolder, "*.md"))
            {
                var slug = Path.GetFileNameWithoutExtension(path);
                if (!Markdown.IsSlug(slug) || Load(path) is not { } text)
                    continue;
                pageRecords.Add((slug, PageText.Parse(text)));
            }
        }

        var pageSlugs = new HashSet<string>(pageRecords.Select(item => item.Slug), StringComparer.Ordinal);
        var edgeSet = new HashSet<GraphEdge>();

        var wsFolder = Path.Combine(contextPath, "workstreams");
        var wsNodes = new List<GraphNode>();
        var workstreamsByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(wsFolder))
        {
            foreach (var path in Directory.EnumerateFiles(wsFolder, "*.md"))
            {
                var name = Path.GetFileNameWithoutExtension(path);
                if (!Markdown.IsSlug(name) || Load(path) is not { } text)
                    continue;
                var ws = WorkstreamText.Parse(text);
                var sourceId = $"ws:{name}";
                workstreamsByName[name] = sourceId;
                wsNodes.Add(new GraphNode(
                    sourceId,
                    "workstream",
                    name,
                    name,
                    ws.Summary,
                    ws.Status ?? "active",
                    LatestWorkstreamLogDate(ws)));

                var lines = Markdown.Lines(text);
                var lineCount = Markdown.LineCount(lines);
                var bodyStart = Markdown.ReadFrontMatter(lines).BodyStart;
                foreach (var targetSlug in Markdown.WikilinkTargets(lines, bodyStart, lineCount))
                {
                    if (pageSlugs.Contains(targetSlug))
                        edgeSet.Add(new GraphEdge(sourceId, $"page:{targetSlug}"));
                }
            }
        }

        var pageNodes = new List<GraphNode>(pageRecords.Count);
        foreach (var (slug, page) in pageRecords)
        {
            var sourceId = $"page:{slug}";
            pageNodes.Add(new GraphNode(
                sourceId,
                "page",
                slug,
                page.Title ?? slug,
                page.Summary ?? "",
                null,
                page.Updated));

            foreach (var targetSlug in page.Links)
            {
                if (!string.Equals(targetSlug, slug, StringComparison.Ordinal) && pageSlugs.Contains(targetSlug))
                    edgeSet.Add(new GraphEdge(sourceId, $"page:{targetSlug}"));
            }
        }

        var (rawRows, _) = index.ListRawSessions(new RawFilter(), month: null, limit: MaxGraphRawSessions);
        var rawNodes = new List<GraphNode>(rawRows.Count);
        foreach (var row in rawRows)
        {
            var rowCwd = row.Cwd.Length > 0 ? row.Cwd : null;
            var project = TranscriptFiles.ProjectName(rowCwd);
            var rawId = $"raw:{row.Id}";
            var rawTitle = row.Title.Length > 0 ? row.Title : (project ?? row.Id);
            var updated = ParseIsoDate(row.Ended.Length > 0 ? row.Ended : row.Started);
            rawNodes.Add(new GraphNode(
                rawId,
                "raw",
                row.Id,
                rawTitle,
                row.Cwd,
                null,
                updated,
                row.Client.Length > 0 ? row.Client : null,
                row.Entries));

            if (project is not null && workstreamsByName.TryGetValue(project, out var wsId))
                edgeSet.Add(new GraphEdge(wsId, rawId));
        }

        var orderedNodes = wsNodes
            .OrderBy(node => StatusOrder(node.Status ?? "active"))
            .ThenBy(node => node.Slug, StringComparer.Ordinal)
            .Concat(pageNodes
                .OrderByDescending(node => node.Updated.HasValue)
                .ThenByDescending(node => node.Updated)
                .ThenBy(node => node.Slug, StringComparer.Ordinal))
            .Concat(rawNodes)
            .ToList();

        var orderedEdges = edgeSet
            .OrderBy(edge => edge.Source, StringComparer.Ordinal)
            .ThenBy(edge => edge.Target, StringComparer.Ordinal)
            .ToList();

        return new ContextGraph(orderedNodes, orderedEdges);
    }

    private static DateOnly? ParseIsoDate(string? timestamp) =>
        !string.IsNullOrEmpty(timestamp)
        && timestamp.Length >= 10
        && DateOnly.TryParseExact(timestamp.AsSpan(0, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? day
            : null;

    private static DateOnly? LatestWorkstreamLogDate(WorkstreamText ws)
    {
        if (ws.Section("Log") is not { Body.Length: > 0 } log)
            return null;
        DateOnly? latest = null;
        foreach (var line in Markdown.Lines(log.Body))
        {
            var match = LogDatePrefix().Match(line);
            if (match.Success
                && DateOnly.TryParseExact(match.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                && (latest is null || day > latest.Value))
                latest = day;
        }

        return latest;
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

    public (IReadOnlyList<RawItem> Sessions, int Total) RawSessions(
        string? machineName,
        string? client,
        string? month,
        int? limit = null,
        string? cwd = null,
        string? since = null,
        string? until = null)
    {
        var validatedMonth = RawTimeRange.ValidateMonth(month);
        var filter = RawTimeRange.BuildFilter(machineName, client, cwd, since, until, _time);

        var (rows, total) = index.ListRawSessions(filter, validatedMonth, limit);
        var shortIds = index.ShortIds(rows.Select(row => row.Id).ToList());
        var items = rows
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
                    TranscriptFiles.ProjectName(rowCwd),
                    shortIds.GetValueOrDefault(row.Id));
            })
            .ToList();
        return (items, total);
    }

    /// <summary>
    /// Deterministic turn-by-turn outline of a transcript. Rejects #L fragments, supports canonical ids and hex short
    /// prefixes, uses raw_exchanges when indexed and unchanged on disk, and returns null when the transcript does not exist.
    /// </summary>
    public RawOutline? RawOutline(string id)
    {
        var bare = id.StartsWith("raw:", StringComparison.Ordinal) ? id[4..] : id;
        if (bare.Contains('#', StringComparison.Ordinal))
            throw new TacitException(TacitError.RequestInvalid, "Transcript outline does not accept a #L line range.");
        var canonical = ResolveForRead(bare, id);
        if (canonical is null)
            return null;
        if (ReadRawBytes(canonical) is not { } bytes)
            return null;
        if (TextFile.Decode(bytes) is null)
            return null;
        if (index.TryGetRawOutline(canonical, ContentHash.Of(bytes)) is { } cached)
            return cached;
        return TranscriptScanner.ScanOutline(canonical, bytes) with { ShortId = index.ShortIdOf(canonical) };
    }

    /// <summary>
    /// Lines of a transcript, 1-based. Supports #L&lt;from&gt;[-&lt;to&gt;], --from, --to, --limit, --tail, turn-aware
    /// --around and non-diluting folded-tool pagination. Throws <see cref="TacitException"/> with
    /// <see cref="TacitError.RequestInvalid"/> on invalid or conflicting ranges, and returns null when the transcript
    /// does not exist.
    /// </summary>
    public RawLines? Raw(
        string id,
        int? from = null,
        int? limit = null,
        int? to = null,
        int? tail = null,
        int? around = null,
        bool foldTools = false)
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
        if (around.HasValue && tail.HasValue)
            throw new TacitException(TacitError.RequestInvalid, "Cannot combine around with tail.");
        if (around.HasValue && !from.HasValue && !to.HasValue)
            throw new TacitException(TacitError.RequestInvalid, "around requires a target line range (#L<from>[-<to>], from, or to).");
        if (from is <= 0)
            throw new TacitException(TacitError.RequestInvalid, "from must be at least 1.");
        if (to is <= 0)
            throw new TacitException(TacitError.RequestInvalid, "to must be at least 1.");
        if (limit is <= 0)
            throw new TacitException(TacitError.RequestInvalid, "limit must be at least 1.");
        if (tail is <= 0)
            throw new TacitException(TacitError.RequestInvalid, "tail must be at least 1.");
        if (around is <= 0)
            throw new TacitException(TacitError.RequestInvalid, "around must be at least 1.");
        if (from.HasValue && to.HasValue && to.Value < from.Value)
            throw new TacitException(TacitError.RequestInvalid, "to must be greater than or equal to from.");

        var canonical = ResolveForRead(bare, id);
        if (canonical is null)
            return null;
        if (ReadRawBytes(canonical) is not { } bytes)
            return null;
        if (TextFile.Decode(bytes) is not { } decoded)
            return null;
        var lines = TranscriptScanner.SplitPhysicalLines(decoded.Text);

        var (title, cwd) = ReadHeader(lines);

        int first;
        List<string> shown;
        if (around.HasValue)
        {
            var targetFrom = from ?? 1;
            var targetTo = to ?? targetFrom;
            if (targetFrom > lines.Length || lines.Length == 0)
            {
                first = targetFrom;
                shown = [];
            }
            else
            {
                var turns = index.TryGetRawTurnBounds(canonical, ContentHash.Of(bytes))
                    ?? TranscriptScanner.ScanTurnBounds(bytes).Turns;
                if (turns.Count == 0)
                {
                    first = targetFrom;
                    var last = Math.Min(lines.Length, targetTo);
                    var count = (int)Math.Min((long)last - first + 1, limit ?? int.MaxValue);
                    shown = lines.Skip(first - 1).Take(count).ToList();
                }
                else
                {
                    var startTurn = turns.Count - 1;
                    for (var i = 0; i < turns.Count; i++)
                    {
                        if (turns[i].LineTo >= targetFrom)
                        {
                            startTurn = i;
                            break;
                        }
                    }

                    var endTurn = 0;
                    for (var i = turns.Count - 1; i >= 0; i--)
                    {
                        if (turns[i].LineFrom <= targetTo)
                        {
                            endTurn = i;
                            break;
                        }
                    }

                    if (endTurn < startTurn)
                        endTurn = startTurn;

                    var expandedStart = Math.Max(0, startTurn - around.Value);
                    var expandedEnd = (int)Math.Min(turns.Count - 1, (long)endTurn + around.Value);
                    first = Math.Clamp(turns[expandedStart].LineFrom, 1, lines.Length);
                    var last = Math.Clamp(turns[expandedEnd].LineTo, first, lines.Length);
                    var count = (int)Math.Min((long)last - first + 1, limit ?? int.MaxValue);
                    shown = lines.Skip(first - 1).Take(count).ToList();
                }
            }
        }
        else if (tail.HasValue)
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
            var count = (int)Math.Min((long)to.Value - first + 1, limit ?? int.MaxValue);
            shown = first > lines.Length ? [] : lines.Skip(first - 1).Take(count).ToList();
        }
        else if (foldTools && !limit.HasValue)
        {
            first = from ?? 1;
            shown = [];
            if (first <= lines.Length)
            {
                var nonToolCount = 0;
                for (var i = first - 1; i < lines.Length; i++)
                {
                    var line = lines[i];
                    shown.Add(line);
                    if (!TranscriptScanner.IsToolLine(line))
                    {
                        nonToolCount++;
                        if (nonToolCount >= DefaultRawLimit)
                            break;
                    }
                }
            }
        }
        else
        {
            first = from ?? 1;
            var count = limit ?? DefaultRawLimit;
            shown = first > lines.Length ? [] : lines.Skip(first - 1).Take(count).ToList();
        }

        var actualTo = shown.Count == 0 ? first - 1 : first + shown.Count - 1;
        return new RawLines(canonical, first, actualTo, lines.Length, shown, title, cwd, index.ShortIdOf(canonical));
    }

    private string? ResolveForRead(string bare, string rawInput)
    {
        var resolution = index.ResolveRawId(bare, _time.LocalTimeZone);
        return resolution.Kind switch
        {
            RawIdResolutionKind.Found => resolution.CanonicalId!,
            RawIdResolutionKind.Ambiguous => throw new TacitException(
                TacitError.RawIdAmbiguous,
                SearchIndex.FormatAmbiguousIdMessage(rawInput, resolution.Candidates!)),
            _ => null,
        };
    }

    // Four plain names: no drive, separator or dot segment can lead outside raw/.
    internal static bool IsSafeRawId(string bare) =>
        bare.Split('/') is { Length: 4 } parts && parts.All(part => TranscriptCollector.SafeId().IsMatch(part));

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

    [GeneratedRegex(@"^#L(\d+)(?:-(\d+))?$")]
    private static partial Regex LineRangeFragment();

    [GeneratedRegex(@"^\s*[-*+]\s+(\d{4}-\d{2}-\d{2})\b")]
    private static partial Regex LogDatePrefix();

    // Null when the file is missing or not valid UTF-8: a read shows what it can.
    private static string? Load(string path) => File.Exists(path) ? TextFile.Read(path)?.Text : null;

    private byte[]? ReadRawBytes(string id)
    {
        var path = Path.Combine(rawPath, id + ".jsonl");
        return File.Exists(path) ? TextFile.ReadSharedBytes(path) : null;
    }
}
