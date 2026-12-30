using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ConsoleAppFramework;
using TacitContext.Core.Documents;
using TacitContext.Core.Service;
using TacitContext.Host.Api;

namespace TacitContext.Cli;

internal sealed partial class ContextCommands
{
    /// <summary>List knowledge pages: collapsed by workstream with standalone pages expanded by default, or filtered/full.</summary>
    /// <param name="ws">Only list pages directly referenced by this workstream.</param>
    /// <param name="all">List every page once in a flat list with workstream tags.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("page list")]
    public Task<int> PageList(string? ws = null, bool all = false, bool json = false, CancellationToken cancellationToken = default) =>
        run.WithService(async api =>
        {
            var trimmedWs = string.IsNullOrWhiteSpace(ws) ? null : ws.Trim();
            if (ws is not null && trimmedWs is null)
                throw new UsageException("Workstream name must not be blank.");
            if (trimmedWs is not null && all)
                throw new UsageException("Specify either --ws or --all, not both.");

            var query = Query(("ws", trimmedWs));
            return run.Print<PagesReply>(
                await api.GetAsync("pages" + query, cancellationToken),
                json,
                reply => FormatPageList(reply, trimmedWs, all, run.Console.OutStyle));
        });

    private static string FormatPageList(PagesReply reply, string? wsFilter, bool showAll, TerminalStyle style)
    {
        if (reply.Pages.Count == 0)
            return style.Interactive ? $"{style.IdleIcon} {style.Dim("No pages.")}" : "No pages.";

        var text = new StringBuilder();
        if (wsFilter is not null)
        {
            var matchedWs = reply.Pages
                .SelectMany(page => page.Workstreams)
                .FirstOrDefault(item => string.Equals(item.Name, wsFilter, StringComparison.Ordinal));
            var status = matchedWs?.Status;
            var heading = status is { Length: > 0 }
                ? string.Create(CultureInfo.InvariantCulture, $"{wsFilter} ({status}, {reply.Pages.Count})")
                : string.Create(CultureInfo.InvariantCulture, $"{wsFilter} ({reply.Pages.Count})");
            text.Append(style.Interactive ? style.Heading(heading) : heading).Append('\n');
            AppendPageEntries(text, reply.Pages, showWorkstreamTags: false, style);
            return text.ToString();
        }

        if (showAll)
        {
            var heading = string.Create(CultureInfo.InvariantCulture, $"All pages ({reply.Pages.Count})");
            text.Append(style.Interactive ? style.Heading(heading) : heading).Append('\n');
            AppendPageEntries(text, reply.Pages, showWorkstreamTags: true, style);
            return text.ToString();
        }

        var standalonePages = new List<PageItem>();
        var workstreamLinkedCount = 0;
        var byWorkstream = new Dictionary<string, (string Status, string Summary, int Count)>(StringComparer.Ordinal);
        foreach (var page in reply.Pages)
        {
            if (page.Workstreams.Count == 0)
            {
                standalonePages.Add(page);
                continue;
            }
            workstreamLinkedCount++;
            foreach (var ws in page.Workstreams)
            {
                byWorkstream[ws.Name] = byWorkstream.TryGetValue(ws.Name, out var bucket)
                    ? (bucket.Status, bucket.Summary, bucket.Count + 1)
                    : (ws.Status, ws.Summary, 1);
            }
        }

        var orderedWorkstreams = byWorkstream
            .Select(entry => (Name: entry.Key, entry.Value.Status, entry.Value.Summary, entry.Value.Count))
            .OrderBy(entry => ContextReads.StatusOrder(entry.Status))
            .ThenBy(entry => entry.Name, StringComparer.Ordinal)
            .ToList();

        if (orderedWorkstreams.Count > 0)
        {
            var heading = $"By workstream ({PageCountLabel(workstreamLinkedCount)} — use --ws <name>, --all, or `tacit ws show <name>`):";
            text.Append(style.Interactive ? style.Heading(heading) : heading).Append('\n');

            var nameWidth = orderedWorkstreams.Max(entry => entry.Name.Length);
            var countWidth = orderedWorkstreams.Max(entry => PageCountLabel(entry.Count).Length);
            if (style.Interactive)
            {
                var statusCells = orderedWorkstreams.Select(entry => FormatWorkstreamStatus(entry.Status, style)).ToList();
                var statusWidth = statusCells.Max(TerminalStyle.DisplayWidth);
                for (var i = 0; i < orderedWorkstreams.Count; i++)
                {
                    var entry = orderedWorkstreams[i];
                    var countLabel = PageCountLabel(entry.Count);
                    var statusCell = statusCells[i];
                    var statusPad = Math.Max(0, statusWidth - TerminalStyle.DisplayWidth(statusCell));
                    text.Append("  ")
                        .Append(style.Accent(entry.Name.PadRight(nameWidth)))
                        .Append("  ")
                        .Append(statusCell)
                        .Append(' ', statusPad)
                        .Append("  ")
                        .Append(style.Dim(entry.Summary.Length > 0 ? countLabel.PadRight(countWidth) : countLabel));
                    if (entry.Summary.Length > 0)
                        text.Append("  ").Append(entry.Summary);
                    text.Append('\n');
                }
            }
            else
            {
                var statusWidth = orderedWorkstreams.Max(entry => entry.Status.Length);
                foreach (var entry in orderedWorkstreams)
                {
                    var countLabel = PageCountLabel(entry.Count);
                    text.Append("  ")
                        .Append(entry.Name.PadRight(nameWidth))
                        .Append("  ")
                        .Append(entry.Status.PadRight(statusWidth))
                        .Append("  ")
                        .Append(entry.Summary.Length > 0 ? countLabel.PadRight(countWidth) : countLabel);
                    if (entry.Summary.Length > 0)
                        text.Append("  ").Append(entry.Summary);
                    text.Append('\n');
                }
            }
        }

        if (standalonePages.Count > 0)
        {
            if (orderedWorkstreams.Count > 0)
                text.Append('\n');
            var heading = string.Create(CultureInfo.InvariantCulture, $"Standalone ({standalonePages.Count})");
            text.Append(style.Interactive ? style.Heading(heading) : heading).Append('\n');
            AppendPageEntries(text, standalonePages, showWorkstreamTags: false, style);
        }

        return text.ToString();
    }

    private static void AppendPageEntries(StringBuilder text, IReadOnlyList<PageItem> pages, bool showWorkstreamTags, TerminalStyle style)
    {
        var slugWidth = pages.Max(page => page.Slug.Length);
        foreach (var page in pages)
        {
            var date = page.Updated?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "-";
            var tag = showWorkstreamTags && page.Workstreams.Count > 0
                ? $"  [{string.Join(", ", page.Workstreams.Select(ws => ws.Name))}]"
                : "";
            if (style.Interactive)
            {
                text.Append("  ")
                    .Append(style.Accent(page.Slug.PadRight(slugWidth)))
                    .Append("  ")
                    .Append(style.Dim(date.PadRight(10)))
                    .Append("  ")
                    .Append(page.Title);
                if (tag.Length > 0)
                    text.Append(style.Dim(tag));
                text.Append('\n');
                if (page.Summary.Length > 0)
                    text.Append("    ").Append(style.Dim(page.Summary)).Append('\n');
            }
            else
            {
                var summaryTail = page.Summary.Length > 0 ? $" — {page.Summary}" : "";
                text.Append("  ")
                    .Append(page.Slug.PadRight(slugWidth))
                    .Append("  ")
                    .Append(date.PadRight(10))
                    .Append("  ")
                    .Append(page.Title)
                    .Append(summaryTail)
                    .Append(tag)
                    .Append('\n');
            }
        }
    }

    private static string PageCountLabel(int count) =>
        count == 1 ? "1 page" : string.Create(CultureInfo.InvariantCulture, $"{count} pages");

    private static string FormatWorkstreamStatus(string status, TerminalStyle style) => status switch
    {
        "active" => $"{style.OkIcon} {style.Green("active")}",
        "paused" => $"{style.IdleIcon} {style.Yellow("paused")}",
        "done" => $"{style.OkIcon} {style.Dim("done")}",
        _ => status,
    };

    /// <summary>Print a page with its header metadata, body, outgoing links and backlinks.</summary>
    /// <param name="slug">Page slug or pages/&lt;slug&gt;.md path.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("page show")]
    public Task<int> PageShow([Argument] string slug, bool json = false, CancellationToken cancellationToken = default) =>
        run.WithService(async api => run.Print<PageDocument>(
            await api.GetAsync($"pages/{Segment(PageSlug(slug))}", cancellationToken), json, PageTextOutput));

    private static string PageTextOutput(PageDocument page)
    {
        var text = new StringBuilder();
        text.Append("# ").Append(page.Title).Append('\n');
        if (page.Updated is { } updated)
            text.Append("Updated: ").Append(updated.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append('\n');
        if (page.Summary.Length > 0)
            text.Append("Summary: ").Append(page.Summary).Append('\n');

        var body = PageBody(page.Text);
        if (body.Length > 0)
            text.Append('\n').Append(body).Append('\n');

        if (page.Links.Count > 0)
        {
            text.Append("\n--- Links ---\n");
            foreach (var link in page.Links)
            {
                text.Append("- ").Append(link.Slug).Append(": ").Append(link.Title);
                if (link.Summary.Length > 0)
                    text.Append(" — ").Append(link.Summary);
                text.Append('\n');
            }
        }

        if (page.ReferencedBy.Workstreams.Count > 0 || page.ReferencedBy.Pages.Count > 0)
        {
            text.Append("\n--- Referenced by ---\n");
            foreach (var ws in page.ReferencedBy.Workstreams)
            {
                text.Append("- ws: ").Append(ws.Name).Append(" (").Append(ws.Status).Append(')');
                if (ws.Summary.Length > 0)
                    text.Append(" — ").Append(ws.Summary);
                text.Append('\n');
            }
            foreach (var referrer in page.ReferencedBy.Pages)
            {
                text.Append("- page: ").Append(referrer.Slug).Append(": ").Append(referrer.Title);
                if (referrer.Summary.Length > 0)
                    text.Append(" — ").Append(referrer.Summary);
                text.Append('\n');
            }
        }

        return text.ToString();
    }

    /// <summary>List all workstreams grouped by status (active, paused, done) with their summary.</summary>
    /// <param name="json">Print the service's JSON.</param>
    [Command("ws list")]
    public Task<int> WorkstreamList(bool json = false, CancellationToken cancellationToken = default) =>
        run.WithService(async api => run.Print<WorkstreamsReply>(
            await api.GetAsync("workstreams", cancellationToken), json,
            reply => FormatWorkstreamList(reply, run.Console.OutStyle)));

    private static string FormatWorkstreamList(WorkstreamsReply reply, TerminalStyle style)
    {
        if (reply.Workstreams.Count == 0)
            return style.Interactive ? $"{style.IdleIcon} {style.Dim("No workstreams.")}" : "No workstreams.";

        if (!style.Interactive)
            return string.Join('\n', reply.Workstreams.Select(ws => $"{ws.Name}  {ws.Status}  {ws.Summary}"));

        TableColumn[] columns = [new("NAME"), new("STATUS"), new("SUMMARY", Flex: true)];
        var rows = new List<TableRow>(reply.Workstreams.Count);
        foreach (var ws in reply.Workstreams)
        {
            rows.Add(new TableRow([
                new(ws.Name, style.Accent),
                TableCell.Styled(FormatWorkstreamStatus(ws.Status, style)),
                new(ws.Summary),
            ]));
        }

        var text = new StringBuilder();
        style.AppendTable(text, columns, rows);
        return text.ToString();
    }

    /// <summary>Print a workstream's handoff with its status, summary and summaries of referenced pages.</summary>
    /// <param name="name">The workstream's name.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("ws show")]
    public Task<int> WorkstreamShow([Argument] string name, bool json = false, CancellationToken cancellationToken = default) =>
        run.WithService(async api => run.Print<WorkstreamDocument>(
            await api.GetAsync($"workstreams/{Segment(name)}", cancellationToken), json, WorkstreamText));

    private static string WorkstreamText(WorkstreamDocument ws)
    {
        var text = new StringBuilder();
        text.Append("# ").Append(ws.Name).Append(" (").Append(ws.Status).Append(")\n");
        if (ws.Summary.Length > 0)
            text.Append("Summary: ").Append(ws.Summary).Append('\n');

        var resolved = ws.ReferencedPages.Select(page => page.Slug).ToHashSet(StringComparer.Ordinal);
        var body = WorkstreamContent(ws.Text, resolved);
        if (body.Length > 0)
            text.Append('\n').Append(body);

        if (ws.ReferencedPages.Count > 0)
        {
            text.Append("\n\n--- Referenced pages ---\n");
            foreach (var page in ws.ReferencedPages)
            {
                text.Append("- ").Append(page.Slug).Append(": ").Append(page.Title);
                if (page.Summary.Length > 0)
                    text.Append(" — ").Append(page.Summary);
                text.Append('\n');
            }
        }
        return text.ToString();
    }

    /// <summary>
    /// Print a domain's rules for this machine. Without --client, rules for a client keep their prefix; with it, only
    /// that client's apply and all prefixes are stripped.
    /// </summary>
    /// <param name="domain">The domain.</param>
    /// <param name="client">Filter for this client too.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("persona")]
    public Task<int> Persona([Argument] string domain, string? client = null, bool json = false, CancellationToken cancellationToken = default) =>
        run.WithService(async api => run.Print<DomainRules>(
            await api.GetAsync($"persona/{Segment(domain)}" + Query(("client", client)), cancellationToken), json, PersonaDomainText));

    private static string PersonaDomainText(DomainRules rules)
    {
        var text = new StringBuilder($"## Domain: {rules.Domain}\n");
        if (rules.Trigger is not null)
            text.Append($"Trigger: {rules.Trigger}\n");
        foreach (var group in rules.Sections)
        {
            text.Append($"\n### {group.Section}\n");
            foreach (var rule in group.Rules)
                text.Append($"- {rule}\n");
        }
        return text.ToString();
    }

    private static string PageSlug(string value)
    {
        var slug = value.StartsWith("pages/", StringComparison.Ordinal) ? value["pages/".Length..] : value;
        if (slug.EndsWith(".md", StringComparison.Ordinal))
            slug = slug[..^3];
        return Markdown.IsSlug(slug) ? slug : throw new UsageException($"'{value}' is not a page slug or pages/<slug>.md path.");
    }

    private static string PageBody(string text)
    {
        var lines = Markdown.Lines(text);
        var header = Markdown.ReadFrontMatter(lines);
        return JoinBody(lines, header.BodyStart, Markdown.LineCount(lines));
    }

    private static string WorkstreamContent(string text, IReadOnlySet<string> resolved)
    {
        var lines = Markdown.Lines(text);
        var header = Markdown.ReadFrontMatter(lines);
        var lineCount = Markdown.LineCount(lines);
        var skipped = new bool[lines.Length];
        foreach (var section in Markdown.Sections(lines, header.BodyStart, lineCount, level: 2))
        {
            if (!string.Equals(section.Name, "References", StringComparison.OrdinalIgnoreCase))
                continue;
            if (PureWikilinkSlugs(lines, section.From, section.To) is not { } slugs || !slugs.All(resolved.Contains))
                continue;
            for (var i = section.Line; i < section.To; i++)
                skipped[i] = true;
        }

        var kept = new List<string>(lineCount);
        for (var i = header.BodyStart; i < lineCount; i++)
        {
            if (!skipped[i])
                kept.Add(lines[i]);
        }
        return JoinBody(kept, 0, kept.Count);
    }

    private static List<string>? PureWikilinkSlugs(string[] lines, int from, int to)
    {
        var slugs = new List<string>();
        foreach (var (index, inCode) in Markdown.CodeFlags(lines, from, to))
        {
            var line = lines[index].Trim();
            if (line.Length == 0)
                continue;
            var match = PureWikilinkItem().Match(line);
            if (inCode || !match.Success)
                return null;
            slugs.Add(match.Groups[1].Value);
        }
        return slugs.Count > 0 ? slugs : null;
    }

    [GeneratedRegex(@"^[-*+]\s+\[\[([a-z0-9][a-z0-9-]*)(?:\|[^\]]+)?\]\]$")]
    private static partial Regex PureWikilinkItem();
}
