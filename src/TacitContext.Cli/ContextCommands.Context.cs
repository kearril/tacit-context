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
    /// <summary>List pages ordered by updated date descending: path, updated date and title, with line count and summary.</summary>
    /// <param name="limit">Maximum number of pages to print.</param>
    /// <param name="verbose">Include line count and summary.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("page list")]
    public Task<int> PageList(int? limit = null, bool verbose = false, bool json = false, CancellationToken cancellationToken = default) =>
        run.WithService(async api => run.Print<PagesReply>(
            await api.GetAsync("pages" + Query(("limit", Number(limit))), cancellationToken), json,
            reply => FormatPageList(reply, verbose, run.Console.OutStyle)));

    private static string FormatPageList(PagesReply reply, bool verbose, TerminalStyle style)
    {
        if (reply.Pages.Count == 0)
            return style.Interactive ? $"{style.IdleIcon} {style.Dim("No pages.")}" : "No pages.";

        if (!style.Interactive)
        {
            return string.Join('\n', reply.Pages.Select(page =>
                $"{page.Path}  {page.Updated?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "-"}  "
                + (verbose
                    ? $"{page.Lines}L  {page.Title}" + (page.Summary.Length > 0 ? $" — {page.Summary}" : "")
                    : page.Title)));
        }

        TableColumn[] columns = verbose
            ? [new("PATH"), new("UPDATED"), new("LINES", RightAlign: true), new("TITLE", Flex: true)]
            : [new("PATH"), new("UPDATED"), new("TITLE", Flex: true)];

        var rows = new List<TableRow>(reply.Pages.Count);
        foreach (var page in reply.Pages)
        {
            var date = page.Updated?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "-";
            if (verbose)
            {
                var summaryTail = page.Summary.Length > 0 ? $" — {page.Summary}" : null;
                rows.Add(new TableRow([
                    new(page.Path, style.Accent),
                    new(date, style.Dim),
                    new(string.Create(CultureInfo.InvariantCulture, $"{page.Lines}L"), style.Dim),
                    new(page.Title, Tail: summaryTail, TailStyle: style.Dim),
                ]));
            }
            else
            {
                rows.Add(new TableRow([
                    new(page.Path, style.Accent),
                    new(date, style.Dim),
                    new(page.Title),
                ]));
            }
        }

        var text = new StringBuilder();
        style.AppendTable(text, columns, rows);
        return text.ToString();
    }

    /// <summary>Print a page's Markdown body without frontmatter.</summary>
    /// <param name="slug">Page slug or pages/&lt;slug&gt;.md path.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("page show")]
    public Task<int> PageShow([Argument] string slug, bool json = false, CancellationToken cancellationToken = default) =>
        run.WithService(async api => run.Print<PageDocument>(
            await api.GetAsync($"pages/{Segment(PageSlug(slug))}", cancellationToken), json, page => PageBody(page.Text)));

    /// <summary>Search knowledge pages.</summary>
    /// <param name="query">What to look for.</param>
    /// <param name="limit">How many results, at most.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("page search")]
    public Task<int> PageSearch([Argument] string query, int? limit = null, bool json = false, CancellationToken cancellationToken = default) =>
        run.WithService(async api => run.Print<PageSearchReply>(
            await run.SpinAsync("Searching pages...", json, () => api.SendAsync(HttpMethod.Post, "pages/search", new PageSearchBody(query, limit), cancellationToken)),
            json,
            reply => FormatPageSearch(reply, run.Console.OutStyle)));

    private static string FormatPageSearch(PageSearchReply reply, TerminalStyle style)
    {
        if (!style.Interactive)
            return reply.Text;

        var text = new StringBuilder();
        if (reply.Items.Count == 0)
        {
            text.Append(style.Dim(FirstLine(reply.Text))).Append('\n');
        }
        else
        {
            for (var i = 0; i < reply.Items.Count; i++)
            {
                if (i > 0)
                    text.Append('\n');
                var item = reply.Items[i];
                var location = item.LineFrom is { } from && item.LineTo is { } to
                    ? $"{item.Path}#L{from}-{to}"
                    : item.Path;
                var date = item.Updated is { } day ? $"  ({day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)})" : "";
                text.Append(style.Dim(string.Create(CultureInfo.InvariantCulture, $"{i + 1}."))).Append(' ')
                    .Append(style.Accent(location))
                    .Append(style.Dim(date))
                    .Append("  ")
                    .Append(style.Bold(item.Title))
                    .Append('\n');
                if (item.Summary.Length > 0)
                    text.Append("   ").Append(style.Dim("Summary:")).Append(' ').Append(item.Summary).Append('\n');
                text.Append("   ").Append(style.Dim("Match:")).Append(' ').Append(item.Match).Append('\n');
                if (item.Links.Count > 0)
                    text.Append("   ").Append(style.Dim("Links:")).Append(' ').Append(style.Accent(string.Join(", ", item.Links))).Append('\n');
            }
        }

        AppendSearchFooter(text, reply.Items.Count, reply.TotalMatches, reply.Notes, style);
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
            var status = ws.Status switch
            {
                "active" => $"{style.OkIcon} {style.Green("active")}",
                "paused" => $"{style.IdleIcon} {style.Yellow("paused")}",
                "done" => $"{style.OkIcon} {style.Dim("done")}",
                _ => ws.Status,
            };
            rows.Add(new TableRow([
                new(ws.Name, style.Accent),
                TableCell.Styled(status),
                new(ws.Summary),
            ]));
        }

        var text = new StringBuilder();
        style.AppendTable(text, columns, rows);
        return text.ToString();
    }

    /// <summary>Print a workstream's handoff and summaries of referenced pages.</summary>
    /// <param name="name">The workstream's name.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("ws show")]
    public Task<int> WorkstreamShow([Argument] string name, bool json = false, CancellationToken cancellationToken = default) =>
        run.WithService(async api => run.Print<WorkstreamDocument>(
            await api.GetAsync($"workstreams/{Segment(name)}", cancellationToken), json, WorkstreamText));

    private static string WorkstreamText(WorkstreamDocument ws)
    {
        var resolved = ws.ReferencedPages.Select(page => page.Slug).ToHashSet(StringComparer.Ordinal);
        var body = WorkstreamContent(ws.Text, resolved);
        if (ws.ReferencedPages.Count == 0)
            return body;
        var text = new StringBuilder(body);
        if (text.Length > 0)
            text.Append("\n\n");
        text.Append("--- Referenced pages ---\n");
        foreach (var page in ws.ReferencedPages)
        {
            text.Append("- ").Append(page.Path).Append(": ").Append(page.Title);
            if (page.Summary.Length > 0)
                text.Append(" — ").Append(page.Summary);
            text.Append('\n');
        }
        return text.ToString();
    }

    /// <summary>Create a new active workstream from the default template.</summary>
    /// <param name="name">The new workstream's slug: lowercase letters, digits and hyphens.</param>
    /// <param name="summary">One-line summary shown in the managed block and list.</param>
    /// <param name="background">Initial text for the Background section.</param>
    /// <param name="conventions">Initial text for the Conventions section.</param>
    /// <param name="state">Initial text for the State section.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("ws new")]
    public Task<int> WorkstreamNew([Argument] string name, string? summary = null, string? background = null, string? conventions = null,
        string? state = null, bool json = false, CancellationToken cancellationToken = default) => run.WithService(async api =>
    {
        Require(("--summary", summary));
        var body = new WorkstreamBody(name, Summary: summary, Background: background, Conventions: conventions, State: state);
        return run.Written(await api.SendAsync(HttpMethod.Post, "workstreams", body, cancellationToken), json);
    });

    /// <summary>Update an existing workstream's status, summary, sections, and/or rolling log in one commit.</summary>
    /// <param name="name">The workstream's name.</param>
    /// <param name="status">New status: active, paused or done.</param>
    /// <param name="summary">Replacement one-line summary.</param>
    /// <param name="background">Replacement text for the Background section.</param>
    /// <param name="conventions">Replacement text for the Conventions section.</param>
    /// <param name="state">Replacement text for the State section.</param>
    /// <param name="log">Dated line to append to the Log section (latest 4 kept).</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("ws update")]
    public Task<int> WorkstreamUpdate([Argument] string name, string? status = null, string? summary = null, string? background = null,
        string? conventions = null, string? state = null, string? log = null, bool json = false,
        CancellationToken cancellationToken = default) => run.WithService(async api =>
    {
        if (status is null && summary is null && background is null && conventions is null && state is null && log is null)
            throw new UsageException("Nothing to update. Pass at least one of --status, --summary, --background, --conventions, --state or --log.");
        var body = new WorkstreamBody(Status: status, Summary: summary, Background: background, Conventions: conventions, State: state, Log: log);
        return run.Written(await api.SendAsync(HttpMethod.Put, $"workstreams/{Segment(name)}", body, cancellationToken), json);
    });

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
