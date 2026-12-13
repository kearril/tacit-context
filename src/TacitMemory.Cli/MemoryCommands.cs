using System.Globalization;
using System.Text;
using ConsoleAppFramework;
using TacitMemory.Core.Service;
using TacitMemory.Host.Api;

namespace TacitMemory.Cli;

/// <summary>Reading and writing memory through the running service: pages, workstreams, persona and transcripts.</summary>
internal sealed class MemoryCommands(CommandRunner run)
{
    /// <summary>List pages ordered by updated date descending: path, updated date, line count, title and summary.</summary>
    /// <param name="limit">Maximum number of pages to print.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("page list")]
    public Task<int> PageList(int? limit = null, bool json = false, CancellationToken cancellationToken = default) =>
        run.WithService(async api => run.Print<PagesReply>(
            await api.GetAsync("pages" + Query(("limit", Number(limit))), cancellationToken), json,
            reply => reply.Pages.Count == 0
                ? "No pages."
                : string.Join('\n', reply.Pages.Select(page =>
                    $"{page.Path}  {page.Updated?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "-"}  {page.Lines}L  {page.Title}"
                    + (page.Summary.Length > 0 ? $" — {page.Summary}" : "")))));

    /// <summary>Search knowledge pages.</summary>
    /// <param name="query">What to look for.</param>
    /// <param name="limit">How many results, at most.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("page search")]
    public Task<int> PageSearch([Argument] string query, int? limit = null, bool json = false, CancellationToken cancellationToken = default) =>
        run.WithService(async api => run.Print<PageSearchReply>(
            await api.SendAsync(HttpMethod.Post, "pages/search", new PageSearchBody(query, limit), cancellationToken), json, reply => reply.Text));

    /// <summary>List all workstreams grouped by status (active, paused, done) with their summary.</summary>
    /// <param name="json">Print the service's JSON.</param>
    [Command("ws list")]
    public Task<int> WorkstreamList(bool json = false, CancellationToken cancellationToken = default) =>
        run.WithService(async api => run.Print<WorkstreamsReply>(
            await api.GetAsync("workstreams", cancellationToken), json,
            reply => reply.Workstreams.Count == 0 ? "No workstreams." : string.Join('\n', reply.Workstreams.Select(ws => $"{ws.Name}  {ws.Status}  {ws.Summary}"))));

    /// <summary>Print a workstream's handoff and summaries of referenced pages.</summary>
    /// <param name="name">The workstream's name.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("ws show")]
    public Task<int> WorkstreamShow([Argument] string name, bool json = false, CancellationToken cancellationToken = default) =>
        run.WithService(async api => run.Print<WorkstreamDocument>(
            await api.GetAsync($"workstreams/{Segment(name)}", cancellationToken), json, WorkstreamText));

    private static string WorkstreamText(WorkstreamDocument ws)
    {
        if (ws.ReferencedPages.Count == 0)
            return ws.Text;
        var text = new StringBuilder(ws.Text.TrimEnd());
        text.Append("\n\n--- Referenced pages ---\n");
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
    /// <param name="confirmNoSecret">The text only looks like a secret: write it.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("ws new")]
    public Task<int> WorkstreamNew([Argument] string name, string? summary = null, string? background = null, string? conventions = null,
        string? state = null, bool confirmNoSecret = false, bool json = false, CancellationToken cancellationToken = default) => run.WithService(async api =>
    {
        Require(("--summary", summary));
        var body = new WorkstreamBody(name, Summary: summary, Background: background, Conventions: conventions, State: state, ConfirmNoSecret: confirmNoSecret);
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
    /// <param name="confirmNoSecret">The text only looks like a secret: write it.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("ws update")]
    public Task<int> WorkstreamUpdate([Argument] string name, string? status = null, string? summary = null, string? background = null,
        string? conventions = null, string? state = null, string? log = null, bool confirmNoSecret = false, bool json = false,
        CancellationToken cancellationToken = default) => run.WithService(async api =>
    {
        if (status is null && summary is null && background is null && conventions is null && state is null && log is null)
            throw new UsageException("Nothing to update. Pass at least one of --status, --summary, --background, --conventions, --state or --log.");
        var body = new WorkstreamBody(Status: status, Summary: summary, Background: background, Conventions: conventions, State: state, Log: log,
            ConfirmNoSecret: confirmNoSecret);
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

    /// <summary>Search captured transcripts.</summary>
    /// <param name="query">What to look for.</param>
    /// <param name="limit">How many results, at most.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("raw search")]
    public Task<int> RawSearch([Argument] string query, int? limit = null, bool json = false, CancellationToken cancellationToken = default) =>
        run.WithService(async api => run.Print<RawSearchReply>(
            await api.SendAsync(HttpMethod.Post, "raw/search", new RawSearchBody(query, limit), cancellationToken), json, reply => reply.Text));

    /// <summary>List captured sessions: id, last active time, entry count and title.</summary>
    /// <param name="machine">Only this machine's.</param>
    /// <param name="client">Only this client's.</param>
    /// <param name="month">Only this active month's, as YYYY-MM.</param>
    /// <param name="limit">Maximum number of sessions to print.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("raw list")]
    public Task<int> RawList(string? machine = null, string? client = null, string? month = null, int? limit = null, bool json = false, CancellationToken cancellationToken = default) =>
        run.WithService(async api => run.Print<RawSessionsReply>(
            await api.GetAsync("raw" + Query(("machine", machine), ("client", client), ("month", month), ("limit", Number(limit))), cancellationToken), json,
            reply => reply.Sessions.Count == 0 ? "No transcripts." : string.Join('\n', reply.Sessions.Select(session =>
                $"raw:{session.Id}  {session.Ended ?? session.Started ?? "-"}  {session.Entries} entries"
                + (session.Title is { Length: > 0 } title ? $"  {title}" : "")))));

    /// <summary>Print a captured session's entries, a page at a time. An id ending in #L40-52 reads those lines.</summary>
    /// <param name="id">raw:machine/client/YYYY-MM/session, with or without raw:.</param>
    /// <param name="from">The first line, counted from 1.</param>
    /// <param name="limit">How many lines, at most.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("raw show")]
    public Task<int> RawShow([Argument] string id, int? from = null, int? limit = null, bool json = false, CancellationToken cancellationToken = default) =>
        run.WithService(async api => run.Print<RawLines>(
            await api.GetAsync("raw/lines" + Query(("id", id), ("from", Number(from)), ("limit", Number(limit))), cancellationToken), json, lines =>
            {
                var text = new StringBuilder($"raw:{lines.Id} lines {lines.From}-{lines.To} of {lines.Total}\n");
                for (var i = 0; i < lines.Lines.Count; i++)
                    text.Append($"L{lines.From + i}: {lines.Lines[i]}\n");
                return text.ToString();
            }));

    private static void Require(params (string Option, string? Value)[] options)
    {
        var missing = options.Where(option => string.IsNullOrWhiteSpace(option.Value)).Select(option => option.Option).ToList();
        if (missing.Count > 0)
            throw new UsageException($"Missing {string.Join(", ", missing)}.");
    }

    // Blank segments, "." and ".." would resolve to the parent collection endpoint (e.g. GET /api/persona).
    private static string Segment(string value) =>
        string.IsNullOrWhiteSpace(value) || value is "." or ".." ? throw new UsageException($"'{value}' is not a name.") : Uri.EscapeDataString(value);

    private static string? Number(int? value) => value?.ToString(CultureInfo.InvariantCulture);

    private static string Query(params (string Name, string? Value)[] parameters)
    {
        var given = new List<string>();
        foreach (var (name, value) in parameters)
        {
            if (value is not null)
                given.Add($"{name}={Uri.EscapeDataString(value)}");
        }
        return given.Count == 0 ? "" : "?" + string.Join('&', given);
    }
}
