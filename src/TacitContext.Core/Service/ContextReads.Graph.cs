using System.Globalization;
using System.Text.RegularExpressions;
using TacitContext.Core.Documents;
using TacitContext.Core.Search;
using TacitContext.Core.Transcripts;

namespace TacitContext.Core.Service;

internal sealed partial class ContextReads
{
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

    [GeneratedRegex(@"^\s*[-*+]\s+(\d{4}-\d{2}-\d{2})\b")]
    private static partial Regex LogDatePrefix();
}
