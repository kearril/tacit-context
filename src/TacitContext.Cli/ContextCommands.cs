using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ConsoleAppFramework;
using TacitContext.Core.Documents;
using TacitContext.Core.Search;
using TacitContext.Core.Service;
using TacitContext.Core.Transcripts;
using TacitContext.Host.Api;

namespace TacitContext.Cli;

/// <summary>Reading and writing context through the running service: pages, workstreams, persona and transcripts.</summary>
internal sealed partial class ContextCommands(CommandRunner run)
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

    /// <summary>Search captured transcripts with semantic recall, decision gating and optional metadata pre-filters.</summary>
    /// <param name="query">What to look for.</param>
    /// <param name="machine">Only transcripts from this machine.</param>
    /// <param name="client">Only transcripts from this client.</param>
    /// <param name="cwd">Only transcripts whose working directory contains this text (case-insensitive).</param>
    /// <param name="since">Only transcripts active since YYYY-MM-DD or &lt;n&gt;h/&lt;n&gt;d/&lt;n&gt;w.</param>
    /// <param name="until">Only transcripts active up to YYYY-MM-DD or &lt;n&gt;h/&lt;n&gt;d/&lt;n&gt;w.</param>
    /// <param name="limit">How many results, at most.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("raw search")]
    public Task<int> RawSearch(
        [Argument] string query,
        string? machine = null,
        string? client = null,
        string? cwd = null,
        string? since = null,
        string? until = null,
        int? limit = null,
        bool json = false,
        CancellationToken cancellationToken = default) =>
        run.WithService(async api => run.Print<RawSearchReply>(
            await run.SpinAsync("Searching transcripts...", json, () => api.SendAsync(HttpMethod.Post, "raw/search", new RawSearchBody(query, limit, machine, client, cwd, since, until), cancellationToken)),
            json,
            reply => FormatRawSearch(reply, run.Console.OutStyle)));

    /// <summary>Zero-model cross-session lexical lookup over captured transcripts (all terms in one chunk by default, newest first).</summary>
    /// <param name="query">Space-separated terms or double-quoted phrases to match.</param>
    /// <param name="machine">Only transcripts from this machine.</param>
    /// <param name="client">Only transcripts from this client.</param>
    /// <param name="cwd">Only transcripts whose working directory contains this text (case-insensitive).</param>
    /// <param name="since">Only transcripts active since YYYY-MM-DD or &lt;n&gt;h/&lt;n&gt;d/&lt;n&gt;w.</param>
    /// <param name="until">Only transcripts active up to YYYY-MM-DD or &lt;n&gt;h/&lt;n&gt;d/&lt;n&gt;w.</param>
    /// <param name="limit">How many results, at most (default 10).</param>
    /// <param name="any">Match chunks containing any term (OR) instead of all terms (AND).</param>
    /// <param name="sort">Sort matching sessions by recent (default) or relevance.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("raw find")]
    public Task<int> RawFind(
        [Argument] string query,
        string? machine = null,
        string? client = null,
        string? cwd = null,
        string? since = null,
        string? until = null,
        int? limit = null,
        bool any = false,
        string? sort = null,
        bool json = false,
        CancellationToken cancellationToken = default) =>
        run.WithService(async api =>
        {
            if (sort is not null && !ContextSearch.TryParseFindSort(sort, out _, out _))
                throw new UsageException($"Invalid --sort '{sort}'. Valid values: recent, relevance.");
            return run.Print<RawSearchReply>(
                await api.SendAsync(HttpMethod.Post, "raw/find", new RawFindBody(query, limit, machine, client, cwd, since, until, any, sort), cancellationToken),
                json,
                reply => FormatRawSearch(reply, run.Console.OutStyle));
        });

    /// <summary>Zero-model lexical chunk lookup inside a single transcript.</summary>
    /// <param name="id">Transcript short id (raw:&lt;hash8&gt;) or canonical id.</param>
    /// <param name="query">Space-separated terms, prefix* wildcards or double-quoted phrases to match.</param>
    /// <param name="limit">How many chunks to return, at most (default 10).</param>
    /// <param name="any">Match chunks containing any term (OR) instead of all terms (AND).</param>
    /// <param name="sort">Sort matching chunks by lines (default) or relevance.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("raw locate")]
    public Task<int> RawLocate(
        [Argument] string id,
        [Argument] string query,
        int? limit = null,
        bool any = false,
        string? sort = null,
        bool json = false,
        CancellationToken cancellationToken = default) =>
        run.WithService(async api =>
        {
            if (string.IsNullOrWhiteSpace(id))
                throw new UsageException("The transcript id is empty.");
            if (sort is not null && !ContextSearch.TryParseLocateSort(sort, out _, out _))
                throw new UsageException($"Invalid --sort '{sort}'. Valid values: lines, relevance.");
            ContextSearch.NormalizeSessionId(id, out var idError);
            if (idError is not null)
                throw new UsageException(idError);
            return run.Print<RawSearchReply>(
                await api.SendAsync(HttpMethod.Post, "raw/locate", new RawLocateBody(id, query, limit, any, sort), cancellationToken),
                json,
                reply => FormatRawSearch(reply, run.Console.OutStyle));
        });

    internal static string FormatRawSearch(RawSearchReply reply, TerminalStyle style)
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
                var handle = item.ShortId is { Length: > 0 } shortId ? shortId : item.Source;
                var location = item.LineFrom is { } from && item.LineTo is { } to
                    ? $"raw:{handle}#L{from}-{to}"
                    : $"raw:{handle}";
                var contextParts = new List<string>(5);
                if (ContextSearch.FormatConfidencePercent(item.Probability) is { } confidence)
                    contextParts.Add(confidence);
                if (item.Date is { Length: > 0 } date)
                    contextParts.Add(date);
                var sourceParts = item.Source.Split('/');
                if (sourceParts.Length >= 2 && sourceParts[0].Length > 0 && sourceParts[1].Length > 0)
                    contextParts.Add($"{sourceParts[0]}/{sourceParts[1]}");
                if (item.Project is { Length: > 0 } project)
                    contextParts.Add(project);
                if (item.SessionHits is > 1)
                    contextParts.Add(string.Create(CultureInfo.InvariantCulture, $"+{item.SessionHits.Value - 1} more in session"));
                var context = contextParts.Count > 0 ? $"  ({string.Join(style.Dot, contextParts)})" : "";
                text.Append(style.Dim(string.Create(CultureInfo.InvariantCulture, $"{i + 1}."))).Append(' ')
                    .Append(style.Accent(location))
                    .Append(style.Dim(context));
                if (item.Title is { Length: > 0 } title)
                    text.Append("  ").Append(style.Bold(title));
                text.Append('\n');
                text.Append("   ").Append(style.Dim("Match:")).Append(' ').Append(item.Match).Append('\n');
                if (item.MatchedTool is { Length: > 0 } matchedTool)
                    text.Append("   ").Append(style.Dim("Tool:")).Append(' ').Append(matchedTool).Append('\n');
                if (item.SecondaryRange is { } secondary)
                    text.Append("   ").Append(style.Dim("Also:")).Append(' ').Append(style.Accent(ContextSearch.FormatLineRange(secondary))).Append('\n');
            }
        }

        AppendSearchFooter(text, reply.Items.Count, reply.TotalMatches, reply.Notes, style);
        return text.ToString();
    }

    private static void AppendSearchFooter(StringBuilder text, int shown, int totalMatches, IReadOnlyList<string> notes, TerminalStyle style)
    {
        var hasMore = shown > 0 && totalMatches > shown;
        if (!hasMore && notes.Count == 0)
            return;

        text.Append('\n');
        if (hasMore)
            text.Append(style.Dim(string.Format(CultureInfo.InvariantCulture, "Showing {0} of {1} matches (use --limit to see more).", shown, totalMatches))).Append('\n');
        foreach (var note in notes)
            text.Append(style.WarnIcon).Append(' ').Append(style.Yellow(note)).Append('\n');
    }

    private static string FirstLine(string text)
    {
        var end = text.IndexOf('\n');
        return (end >= 0 ? text[..end] : text).TrimEnd('\r');
    }

    private const int DefaultRawListLimit = 20;

    /// <summary>List captured sessions: id, local active time, line count, project and title.</summary>
    /// <param name="machine">Only this machine's.</param>
    /// <param name="client">Only this client's.</param>
    /// <param name="month">Only this active month's, as YYYY-MM.</param>
    /// <param name="cwd">Only sessions whose working directory contains this text (case-insensitive).</param>
    /// <param name="since">Only sessions active since YYYY-MM-DD or &lt;n&gt;h/&lt;n&gt;d/&lt;n&gt;w.</param>
    /// <param name="until">Only sessions active up to YYYY-MM-DD or &lt;n&gt;h/&lt;n&gt;d/&lt;n&gt;w.</param>
    /// <param name="limit">Maximum number of sessions to print (default 20).</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("raw list")]
    public Task<int> RawList(
        string? machine = null,
        string? client = null,
        string? month = null,
        string? cwd = null,
        string? since = null,
        string? until = null,
        int? limit = null,
        bool json = false,
        CancellationToken cancellationToken = default) =>
        run.WithService(async api => run.Print<RawSessionsReply>(
            await api.GetAsync("raw" + Query(
                ("machine", machine),
                ("client", client),
                ("month", month),
                ("cwd", cwd),
                ("since", since),
                ("until", until),
                ("limit", Number(limit ?? DefaultRawListLimit))), cancellationToken),
            json,
            reply => FormatRawList(reply, run.Options.Time.LocalTimeZone, run.Console.OutStyle)));

    private static string FormatRawList(RawSessionsReply reply, TimeZoneInfo zone, TerminalStyle style)
    {
        if (reply.Sessions.Count == 0)
            return style.Interactive ? $"{style.IdleIcon} {style.Dim("No transcripts.")}" : "No transcripts.";

        if (!style.Interactive)
        {
            var body = string.Join('\n', reply.Sessions.Select(session =>
            {
                var handle = session.ShortId is { Length: > 0 } shortId ? shortId : session.Id;
                return $"raw:{handle}  {FormatLocalListTime(session.Ended ?? session.Started, zone)}  {session.Entries}L  ({session.Machine}/{session.Client})"
                    + (session.Project is { Length: > 0 } project ? $"  [{project}]" : "")
                    + (session.Title is { Length: > 0 } title ? $"  {title}" : "");
            }));
            return reply.Total > reply.Sessions.Count
                ? string.Create(CultureInfo.InvariantCulture,
                    $"{body}\n\nShowing {reply.Sessions.Count} of {reply.Total} sessions (use --limit or filters to see more).")
                : body;
        }

        TableColumn[] columns = [new("ID"), new("TIME"), new("LINES", RightAlign: true), new("SOURCE"), new("SESSION", Flex: true)];
        var rows = new List<TableRow>(reply.Sessions.Count);
        foreach (var session in reply.Sessions)
        {
            var handle = session.ShortId is { Length: > 0 } shortId ? shortId : session.Id;
            var time = FormatLocalListTime(session.Ended ?? session.Started, zone);
            var lines = string.Create(CultureInfo.InvariantCulture, $"{session.Entries}L");
            var source = $"({session.Machine}/{session.Client})";
            TableCell sessionCell;
            if (session.Project is { Length: > 0 } project && session.Title is { Length: > 0 } title)
                sessionCell = new($"[{project}]", style.Accent, $" {title}", style.Bold);
            else if (session.Project is { Length: > 0 } onlyProject)
                sessionCell = new($"[{onlyProject}]", style.Accent);
            else if (session.Title is { Length: > 0 } onlyTitle)
                sessionCell = new(onlyTitle, style.Bold);
            else
                sessionCell = new("-", style.Dim);

            rows.Add(new TableRow([
                new($"raw:{handle}", style.Accent),
                new(time, style.Dim),
                new(lines, style.Dim),
                new(source, style.Dim),
                sessionCell,
            ]));
        }

        var text = new StringBuilder();
        style.AppendTable(text, columns, rows);
        if (reply.Total > reply.Sessions.Count)
        {
            text.Append('\n')
                .Append(style.Dim(string.Create(CultureInfo.InvariantCulture,
                    $"Showing {reply.Sessions.Count} of {reply.Total} sessions (use --limit or filters to see more).")));
        }
        return text.ToString();
    }

    internal const int DefaultShowCharBudget = 12_000;
    internal const int SingleMessageTruncateThreshold = 3_500;
    internal const int SingleMessageHeadChars = 2_400;
    internal const int SingleMessageTailChars = 800;
    private const int MaxFoldedToolPreviews = 3;
    private const int MaxToolPreviewLength = 56;
    private const int OutlineMaxDefaultTurns = 40;
    private const int OutlineHeadTurns = 10;
    private const int OutlineTailTurns = 20;

    /// <summary>Print a deterministic turn-by-turn outline of a transcript.</summary>
    /// <param name="id">Transcript short id (raw:&lt;hash8&gt;) or canonical id.</param>
    /// <param name="full">Show all turns instead of truncating long sessions.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("raw outline")]
    public Task<int> RawOutline(
        [Argument] string id,
        bool full = false,
        bool json = false,
        CancellationToken cancellationToken = default) =>
        run.WithService(async api =>
        {
            if (id.Contains('#', StringComparison.Ordinal))
                throw new UsageException("Transcript outline does not accept a #L line range.");
            return run.Print<RawOutline>(
                await api.GetAsync("raw/outline" + Query(("id", id)), cancellationToken),
                json,
                reply => FormatRawOutline(reply, full, run.Options.Time.LocalTimeZone, run.Console.OutStyle));
        });

    /// <summary>Print a transcript as readable dialogue.</summary>
    /// <param name="id">Transcript short id (raw:&lt;hash8&gt;) or canonical id, optional #Lfrom-to.</param>
    /// <param name="from">First line to read (1-based).</param>
    /// <param name="to">Last line to read, inclusive (1-based).</param>
    /// <param name="limit">Maximum number of lines to read.</param>
    /// <param name="tail">Read the last N lines of the session.</param>
    /// <param name="around">Expand the target line range by N logical turns before and after.</param>
    /// <param name="tools">Expand tool summary lines instead of folding consecutive tool runs.</param>
    /// <param name="full">Disable default character budget and single-message truncation.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("raw show")]
    public Task<int> RawShow(
        [Argument] string id,
        int? from = null,
        int? to = null,
        int? limit = null,
        int? tail = null,
        int? around = null,
        bool tools = false,
        bool full = false,
        bool json = false,
        CancellationToken cancellationToken = default) =>
        run.WithService(async api =>
        {
            var hasHash = id.Contains('#', StringComparison.Ordinal);
            if (around.HasValue)
            {
                if (around.Value <= 0)
                    throw new UsageException("--around must be at least 1.");
                if (tail.HasValue)
                    throw new UsageException("Cannot combine --around with --tail.");
                if (!hasHash && !from.HasValue && !to.HasValue)
                    throw new UsageException("--around requires a target line range (#L<from>[-<to>], --from, or --to).");
            }

            var isExplicitSingleLine = !around.HasValue && !tail.HasValue
                && (IsSingleLineFragment(id) || (from.HasValue && to.HasValue && from.Value == to.Value));
            var foldTools = !json && !tools && !hasHash && !to.HasValue && !limit.HasValue && !tail.HasValue && !around.HasValue;

            return run.Print<RawLines>(
                await api.GetAsync("raw/lines" + Query(
                    ("id", id),
                    ("from", Number(from)),
                    ("to", Number(to)),
                    ("limit", Number(limit)),
                    ("tail", Number(tail)),
                    ("around", Number(around)),
                    ("foldTools", foldTools ? "true" : null)), cancellationToken),
                json,
                lines => FormatRawShow(lines, tools, run.Options.Time.LocalTimeZone, run.Console.OutStyle, full, isExplicitSingleLine));
        });

    private static bool IsSingleLineFragment(string id)
    {
        var hash = id.IndexOf('#');
        if (hash < 0)
            return false;
        var match = SingleLineRangeFragment().Match(id[hash..]);
        if (!match.Success)
            return false;
        return !match.Groups[2].Success || string.Equals(match.Groups[1].Value, match.Groups[2].Value, StringComparison.Ordinal);
    }

    private static string FormatLocalListTime(string? iso, TimeZoneInfo zone) =>
        iso is not null && DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? TimeZoneInfo.ConvertTime(parsed, zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : "-";

    private readonly record struct ParsedShowLine(int LineNumber, string Raw, string? Role, DateTimeOffset? LocalTime, string? Content);

    private readonly record struct ShowBlock(string Rendered, int PlainLength, int EndLine);

    internal static string FormatRawShow(
        RawLines lines,
        bool expandTools,
        TimeZoneInfo zone,
        TerminalStyle? style = null,
        bool full = false,
        bool singleLineExplicit = false)
    {
        var styled = style is { Interactive: true };
        var handle = lines.ShortId is { Length: > 0 } shortId ? shortId : lines.Id;
        if (lines.Lines.Count == 0)
        {
            var canonicalSuffix = lines.ShortId is { Length: > 0 } ? $"  ({lines.Id})" : "";
            return styled
                ? $"{style!.Accent($"raw:{handle}")}{style.Dim(canonicalSuffix)}  {style.Dim($"no lines at L{lines.From} (total {lines.Total})")}"
                : $"raw:{handle}{canonicalSuffix}  no lines at L{lines.From} (total {lines.Total})";
        }

        var parsed = new List<ParsedShowLine>(lines.Lines.Count);
        var days = new HashSet<DateOnly>();
        for (var i = 0; i < lines.Lines.Count; i++)
        {
            var entry = ParseShowLine(lines.From + i, lines.Lines[i], zone);
            parsed.Add(entry);
            if (entry.Role != "meta" && entry.LocalTime is { } local)
                days.Add(DateOnly.FromDateTime(local.DateTime));
        }

        var timeFormat = days.Count > 1 ? "MM-dd HH:mm" : "HH:mm";
        var allBlocks = new List<ShowBlock>();
        var toolStart = 0;
        var toolEnd = 0;
        var toolCount = 0;
        var toolPreviews = new List<string>(MaxFoldedToolPreviews);
        var seenToolPreviews = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void FlushTools()
        {
            if (toolCount == 0)
                return;
            var foldedPlain = BuildFoldedToolSummary(toolStart, toolEnd, toolCount, toolPreviews, " · ");
            var foldedRendered = styled
                ? style!.Dim(BuildFoldedToolSummary(toolStart, toolEnd, toolCount, toolPreviews, style.Dot))
                : foldedPlain;
            allBlocks.Add(new ShowBlock(foldedRendered, foldedPlain.Length, toolEnd));
            toolCount = 0;
            toolPreviews.Clear();
            seenToolPreviews.Clear();
        }

        foreach (var entry in parsed)
        {
            if (entry.Role == "meta")
                continue;

            var timePart = entry.LocalTime is { } local
                ? $" [{local.ToString(timeFormat, CultureInfo.InvariantCulture)}]"
                : "";

            if (entry.Role == "tool")
            {
                if (expandTools)
                {
                    var content = entry.Content ?? "";
                    var plainHead = $"L{entry.LineNumber}{timePart} tool:";
                    var toolHead = styled
                        ? $"{style!.Dim($"L{entry.LineNumber}{timePart}")} {style.Yellow("tool:")}"
                        : plainHead;
                    allBlocks.Add(new ShowBlock($"{toolHead} {content}", plainHead.Length + 1 + content.Length, entry.LineNumber));
                }
                else
                {
                    if (toolCount == 0)
                        toolStart = entry.LineNumber;
                    toolEnd = entry.LineNumber;
                    toolCount++;
                    if (toolPreviews.Count < MaxFoldedToolPreviews
                        && TranscriptScanner.PreviewFirstLine(entry.Content, MaxToolPreviewLength) is { } preview
                        && seenToolPreviews.Add(preview))
                    {
                        toolPreviews.Add(preview);
                    }
                }
                continue;
            }

            FlushTools();

            if (entry.Role is "user" or "assistant" && entry.Content is not null)
            {
                var plainHead = $"L{entry.LineNumber}{timePart} {entry.Role}:";
                var roleHead = styled
                    ? $"{style!.Dim($"L{entry.LineNumber}{timePart}")} {(entry.Role == "user" ? style.Green("user:") : style.Accent("assistant:"))}"
                    : plainHead;
                var (renderedBody, plainBodyLength) = FormatMessageBody(
                    entry.Content, handle, entry.LineNumber, truncate: !full && !singleLineExplicit, styled, style);
                allBlocks.Add(new ShowBlock($"{roleHead}\n{renderedBody}", plainHead.Length + 1 + plainBodyLength, entry.LineNumber));
            }
            else
            {
                var plainHead = $"L{entry.LineNumber}:";
                var rawHead = styled ? style!.Dim(plainHead) : plainHead;
                allBlocks.Add(new ShowBlock($"{rawHead} {entry.Raw}", plainHead.Length + 1 + entry.Raw.Length, entry.LineNumber));
            }
        }

        FlushTools();

        var project = TranscriptFiles.ProjectName(lines.Cwd);
        var plainHeaderEstimate = BuildShowHeader(lines.Id, lines.ShortId, lines.From, lines.To, lines.Total, project, lines.Title, styled: false, style: null).Length;

        var emitted = new List<string>(allBlocks.Count);
        var usedChars = plainHeaderEstimate;
        var lastEmittedLine = lines.To;
        var budgetTruncated = false;

        if (full)
        {
            foreach (var block in allBlocks)
                emitted.Add(block.Rendered);
        }
        else
        {
            foreach (var block in allBlocks)
            {
                var separator = emitted.Count > 0 ? 2 : 0;
                if (emitted.Count > 0 && usedChars + separator + block.PlainLength > DefaultShowCharBudget)
                {
                    budgetTruncated = true;
                    break;
                }
                emitted.Add(block.Rendered);
                usedChars += separator + block.PlainLength;
                lastEmittedLine = block.EndLine;
            }
        }

        var shownTo = budgetTruncated ? lastEmittedLine : lines.To;
        var header = BuildShowHeader(lines.Id, lines.ShortId, lines.From, shownTo, lines.Total, project, lines.Title, styled, style);

        if (budgetTruncated)
        {
            var hint = FormatBudgetTruncatedHint(handle, lastEmittedLine, lines.Total);
            emitted.Add(styled ? style!.Dim(hint) : hint);
        }
        else if (FormatMoreLinesHint(handle, lines) is { } moreHint)
        {
            emitted.Add(styled ? style!.Dim(moreHint) : moreHint);
        }

        if (emitted.Count == 0)
            return header;

        var output = new StringBuilder();
        output.Append(header).Append("\n\n");
        output.Append(string.Join("\n\n", emitted));
        return output.ToString();
    }

    internal static string FormatRawOutline(RawOutline outline, bool full, TimeZoneInfo zone, TerminalStyle? style = null)
    {
        var styled = style is { Interactive: true };
        var handle = outline.ShortId is { Length: > 0 } shortId ? shortId : outline.Id;
        var canonicalSuffix = outline.ShortId is { Length: > 0 } ? $"  ({outline.Id})" : "";
        var project = TranscriptFiles.ProjectName(outline.Cwd);
        var header = new StringBuilder();
        var counts = string.Create(CultureInfo.InvariantCulture,
            $"{outline.TotalTurns} {(outline.TotalTurns == 1 ? "turn" : "turns")} · {outline.TotalLines} {(outline.TotalLines == 1 ? "line" : "lines")}");
        if (styled)
        {
            header.Append(style!.Accent($"raw:{handle}"))
                .Append(style.Dim(canonicalSuffix))
                .Append("  ")
                .Append(style.Dim(counts));
            if (project is { Length: > 0 })
                header.Append("  ").Append(style.Accent($"({project})"));
            if (outline.Title is { Length: > 0 })
                header.Append("  ").Append(style.Bold(outline.Title));
        }
        else
        {
            header.Append(CultureInfo.InvariantCulture, $"raw:{handle}{canonicalSuffix}  {counts}");
            if (project is { Length: > 0 })
                header.Append("  (").Append(project).Append(')');
            if (outline.Title is { Length: > 0 })
                header.Append("  ").Append(outline.Title);
        }

        if (outline.Turns.Count == 0)
            return header + "\n\n" + (styled ? style!.Dim("No conversation turns.") : "No conversation turns.");

        var localTimes = new DateTimeOffset?[outline.Turns.Count];
        var days = new HashSet<DateOnly>();
        for (var i = 0; i < outline.Turns.Count; i++)
        {
            var ts = outline.Turns[i].Timestamp;
            if (ts is not null && DateTimeOffset.TryParse(ts, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsedTs))
            {
                var local = TimeZoneInfo.ConvertTime(parsedTs, zone);
                localTimes[i] = local;
                days.Add(DateOnly.FromDateTime(local.DateTime));
            }
        }
        var timeFormat = days.Count > 1 ? "MM-dd HH:mm" : "HH:mm";

        var lines = new List<string>();

        void AppendTurn(int index)
        {
            var turn = outline.Turns[index];
            var turnTag = string.Create(CultureInfo.InvariantCulture, $"T{turn.Turn}");
            var range = string.Create(CultureInfo.InvariantCulture, $"L{turn.LineFrom}-{turn.LineTo}");
            var timePart = localTimes[index] is { } local
                ? $" [{local.ToString(timeFormat, CultureInfo.InvariantCulture)}]"
                : "";
            var userText = turn.UserPreview ?? "(no user text)";

            var firstLine = styled
                ? $"{style!.Bold(turnTag)}  {style.Accent(range)}{style.Dim(timePart)}  {style.Green("user:")} {userText}"
                : $"{turnTag}  {range}{timePart}  user: {userText}";

            var metaParts = new List<string>(2);
            if (turn.AssistantChars > 0)
                metaParts.Add(FormatCharMagnitude(turn.AssistantChars));
            if (turn.ToolCount > 0)
                metaParts.Add(string.Create(CultureInfo.InvariantCulture, $"{turn.ToolCount} {(turn.ToolCount == 1 ? "tool" : "tools")}"));

            if (turn.AssistantPreview is { Length: > 0 } assistantPreview)
            {
                var meta = metaParts.Count > 0 ? $" ({string.Join(styled ? style!.Dot : " · ", metaParts)})" : "";
                var secondLine = styled
                    ? $"    {style!.Accent("assistant")}{style.Dim(meta + ":")} {assistantPreview}"
                    : $"    assistant{meta}: {assistantPreview}";
                lines.Add($"{firstLine}\n{secondLine}");
            }
            else if (turn.ToolCount > 0)
            {
                var toolText = string.Create(CultureInfo.InvariantCulture, $"{turn.ToolCount} {(turn.ToolCount == 1 ? "tool" : "tools")}");
                var secondLine = styled
                    ? $"    {style!.Yellow("tools:")} {style.Dim(toolText)}"
                    : $"    tools: {toolText}";
                lines.Add($"{firstLine}\n{secondLine}");
            }
            else
            {
                lines.Add(firstLine);
            }
        }

        if (!full && outline.Turns.Count > OutlineMaxDefaultTurns)
        {
            for (var i = 0; i < OutlineHeadTurns; i++)
                AppendTurn(i);

            var omitted = outline.Turns.Count - OutlineHeadTurns - OutlineTailTurns;
            var firstOmitted = OutlineHeadTurns + 1;
            var lastOmitted = outline.Turns.Count - OutlineTailTurns;
            var omittedText = string.Create(CultureInfo.InvariantCulture,
                $"... ({omitted} turns omitted: T{firstOmitted}-T{lastOmitted} — pass --full to show all {outline.Turns.Count} turns)");
            lines.Add(styled ? style!.Dim(omittedText) : omittedText);

            for (var i = outline.Turns.Count - OutlineTailTurns; i < outline.Turns.Count; i++)
                AppendTurn(i);
        }
        else
        {
            for (var i = 0; i < outline.Turns.Count; i++)
                AppendTurn(i);
        }

        var footer = $"[Read a range with 'tacit raw show raw:{handle}#L<from>-<to>' — add --around 1 for neighboring turns]";
        lines.Add(styled ? style!.Dim(footer) : footer);

        var output = new StringBuilder();
        output.Append(header).Append("\n\n");
        output.Append(string.Join('\n', lines));
        return output.ToString();
    }

    private static string BuildShowHeader(string id, string? shortId, int from, int to, int total, string? project, string? title, bool styled, TerminalStyle? style)
    {
        var handle = shortId is { Length: > 0 } sid ? sid : id;
        var canonicalSuffix = shortId is { Length: > 0 } ? $"  ({id})" : "";
        var header = new StringBuilder();
        if (styled)
        {
            header.Append(style!.Accent($"raw:{handle}"))
                .Append(style.Dim(canonicalSuffix))
                .Append("  ")
                .Append(style.Dim(string.Create(CultureInfo.InvariantCulture, $"lines {from}-{to} of {total}")));
            if (project is { Length: > 0 })
                header.Append("  ").Append(style.Accent($"({project})"));
            if (title is { Length: > 0 })
                header.Append("  ").Append(style.Bold(title));
        }
        else
        {
            header.Append(CultureInfo.InvariantCulture, $"raw:{handle}{canonicalSuffix}  lines {from}-{to} of {total}");
            if (project is { Length: > 0 })
                header.Append("  (").Append(project).Append(')');
            if (title is { Length: > 0 })
                header.Append("  ").Append(title);
        }
        return header.ToString();
    }

    private static string BuildFoldedToolSummary(int start, int end, int count, List<string> previews, string separator)
    {
        var location = count == 1
            ? string.Create(CultureInfo.InvariantCulture, $"L{start}: 1 tool")
            : string.Create(CultureInfo.InvariantCulture, $"L{start}-L{end}: {count} tools");

        if (previews.Count == 0)
            return $"[{location} — pass --tools to expand]";

        var hidden = count - previews.Count;
        var previewText = hidden > 0
            ? string.Join(separator, previews) + string.Create(CultureInfo.InvariantCulture, $"{separator}+{hidden} more")
            : string.Join(separator, previews);
        return $"[{location} ({previewText}) — pass --tools to expand]";
    }

    private static (string Rendered, int PlainLength) FormatMessageBody(
        string content, string id, int lineNumber, bool truncate, bool styled, TerminalStyle? style)
    {
        if (!truncate || content.Length <= SingleMessageTruncateThreshold)
            return (content, content.Length);

        var headLen = SingleMessageHeadChars;
        if (headLen > 0 && char.IsHighSurrogate(content[headLen - 1]))
            headLen--;

        var tailStart = content.Length - SingleMessageTailChars;
        if (tailStart < content.Length && char.IsLowSurrogate(content[tailStart]))
            tailStart++;

        var omitted = tailStart - headLen;
        if (omitted <= 0)
            return (content, content.Length);

        var head = content[..headLen];
        var tail = content[tailStart..];
        var marker = string.Create(CultureInfo.InvariantCulture,
            $"[... {omitted} chars omitted — pass raw:{id}#L{lineNumber} --full to read full message ...]");
        var renderedMarker = styled ? style!.Dim(marker) : marker;
        return ($"{head}\n{renderedMarker}\n{tail}", head.Length + 1 + marker.Length + 1 + tail.Length);
    }

    private static string FormatBudgetTruncatedHint(string handle, int lastLine, int total)
    {
        var remaining = Math.Max(0, total - lastLine);
        var nextFrom = lastLine + 1;
        var nextTo = Math.Min(total, lastLine + ContextReads.DefaultRawLimit);
        var range = nextFrom == nextTo
            ? string.Create(CultureInfo.InvariantCulture, $"#L{nextFrom}")
            : string.Create(CultureInfo.InvariantCulture, $"#L{nextFrom}-{nextTo}");
        var unit = remaining == 1 ? "line" : "lines";
        return string.Create(CultureInfo.InvariantCulture,
            $"[truncated at L{lastLine} ({DefaultShowCharBudget:N0}-char budget; {remaining} more {unit} of {total}) — pass {range} or --full, or run 'tacit raw outline raw:{handle}']");
    }

    private static string FormatCharMagnitude(int chars) =>
        chars >= 1000
            ? string.Create(CultureInfo.InvariantCulture, $"{chars / 1000.0:0.0}k")
            : string.Create(CultureInfo.InvariantCulture, $"{chars}c");

    private static string? FormatMoreLinesHint(string handle, RawLines lines)
    {
        var remaining = lines.Total - lines.To;
        if (remaining <= 0)
            return null;
        var nextFrom = lines.To + 1;
        var nextTo = Math.Min(lines.Total, lines.To + ContextReads.DefaultRawLimit);
        var tail = Math.Min(remaining, ContextReads.DefaultRawLimit);
        var unit = remaining == 1 ? "line" : "lines";
        var range = nextFrom == nextTo ? $"#L{nextFrom}" : $"#L{nextFrom}-{nextTo}";
        return string.Create(CultureInfo.InvariantCulture,
            $"[{remaining} more {unit} after L{lines.To} (total {lines.Total}) — pass {range} or --tail {tail}, or run 'tacit raw outline raw:{handle}']");
    }

    private static ParsedShowLine ParseShowLine(int lineNumber, string raw, TimeZoneInfo zone)
    {
        try
        {
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new ParsedShowLine(lineNumber, raw, null, null, null);
            var role = root.TryGetProperty("role", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
            DateTimeOffset? local = null;
            if (root.TryGetProperty("ts", out var tsProp) && tsProp.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(tsProp.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsedTs))
                local = TimeZoneInfo.ConvertTime(parsedTs, zone);

            if (role == "meta")
                return new ParsedShowLine(lineNumber, raw, "meta", local, null);
            if (role == "tool")
            {
                var summary = root.TryGetProperty("summary", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
                return new ParsedShowLine(lineNumber, raw, "tool", local, summary);
            }
            if (role is "user" or "assistant")
            {
                var text = root.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                return new ParsedShowLine(lineNumber, raw, role, local, text);
            }

            return new ParsedShowLine(lineNumber, raw, null, local, null);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return new ParsedShowLine(lineNumber, raw, null, null, null);
        }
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

    private static string JoinBody(IReadOnlyList<string> lines, int from, int to)
    {
        while (from < to && string.IsNullOrWhiteSpace(lines[from]))
            from++;
        while (to > from && string.IsNullOrWhiteSpace(lines[to - 1]))
            to--;
        var kept = new List<string>(to - from);
        for (var i = from; i < to; i++)
            kept.Add(lines[i]);
        return string.Join('\n', kept);
    }

    [GeneratedRegex(@"^[-*+]\s+\[\[([a-z0-9][a-z0-9-]*)(?:\|[^\]]+)?\]\]$")]
    private static partial Regex PureWikilinkItem();

    [GeneratedRegex(@"^#L(\d+)(?:-(\d+))?$")]
    private static partial Regex SingleLineRangeFragment();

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
