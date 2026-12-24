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
            reply => reply.Pages.Count == 0
                ? "No pages."
                : string.Join('\n', reply.Pages.Select(page =>
                    $"{page.Path}  {page.Updated?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "-"}  "
                    + (verbose
                        ? $"{page.Lines}L  {page.Title}" + (page.Summary.Length > 0 ? $" — {page.Summary}" : "")
                        : page.Title)))));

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
            await api.SendAsync(HttpMethod.Post, "raw/search", new RawSearchBody(query, limit, machine, client, cwd, since, until), cancellationToken),
            json,
            reply => reply.Text));

    /// <summary>Zero-model lexical lookup over captured transcripts (all terms in one chunk by default, newest first).</summary>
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
                reply => reply.Text);
        });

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
            reply =>
            {
                if (reply.Sessions.Count == 0)
                    return "No transcripts.";
                var zone = run.Options.Time.LocalTimeZone;
                var body = string.Join('\n', reply.Sessions.Select(session =>
                    $"raw:{session.Id}  {FormatLocalListTime(session.Ended ?? session.Started, zone)}  {session.Entries}L"
                    + (session.Project is { Length: > 0 } project ? $"  [{project}]" : "")
                    + (session.Title is { Length: > 0 } title ? $"  {title}" : "")));
                return reply.Total > reply.Sessions.Count
                    ? string.Create(CultureInfo.InvariantCulture,
                        $"{body}\n\nShowing {reply.Sessions.Count} of {reply.Total} sessions (use --limit or filters to see more).")
                    : body;
            }));

    /// <summary>Print a captured session as readable dialogue with folded tools. An id ending in #L40-52 reads those lines.</summary>
    /// <param name="id">raw:machine/client/YYYY-MM/session[#L&lt;from&gt;[-&lt;to&gt;]], with or without raw:.</param>
    /// <param name="from">The first line, counted from 1.</param>
    /// <param name="to">The last line, inclusive, counted from 1.</param>
    /// <param name="limit">How many lines, at most.</param>
    /// <param name="tail">Read the last N lines of the session.</param>
    /// <param name="tools">Expand tool summary lines instead of folding consecutive tool runs.</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("raw show")]
    public Task<int> RawShow(
        [Argument] string id,
        int? from = null,
        int? to = null,
        int? limit = null,
        int? tail = null,
        bool tools = false,
        bool json = false,
        CancellationToken cancellationToken = default) =>
        run.WithService(async api => run.Print<RawLines>(
            await api.GetAsync("raw/lines" + Query(("id", id), ("from", Number(from)), ("to", Number(to)), ("limit", Number(limit)), ("tail", Number(tail))), cancellationToken),
            json,
            lines => FormatRawShow(lines, tools, run.Options.Time.LocalTimeZone)));

    private static string FormatLocalListTime(string? iso, TimeZoneInfo zone) =>
        iso is not null && DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? TimeZoneInfo.ConvertTime(parsed, zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : "-";

    private readonly record struct ParsedShowLine(int LineNumber, string Raw, string? Role, DateTimeOffset? LocalTime, string? Content);

    internal static string FormatRawShow(RawLines lines, bool expandTools, TimeZoneInfo zone)
    {
        if (lines.Lines.Count == 0)
            return $"raw:{lines.Id}  no lines at L{lines.From} (total {lines.Total})";

        var project = TranscriptFiles.ProjectName(lines.Cwd);
        var header = new StringBuilder();
        header.Append(CultureInfo.InvariantCulture, $"raw:{lines.Id}  lines {lines.From}-{lines.To} of {lines.Total}");
        if (project is { Length: > 0 })
            header.Append("  (").Append(project).Append(')');
        if (lines.Title is { Length: > 0 })
            header.Append("  ").Append(lines.Title);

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
        var blocks = new List<string>();
        var toolStart = 0;
        var toolEnd = 0;
        var toolCount = 0;

        void FlushTools()
        {
            if (toolCount == 0)
                return;
            blocks.Add(toolCount == 1
                ? $"[L{toolStart}: 1 tool — pass --tools to expand]"
                : $"[L{toolStart}-L{toolEnd}: {toolCount} tools — pass --tools to expand]");
            toolCount = 0;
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
                    blocks.Add($"L{entry.LineNumber}{timePart} tool: {entry.Content ?? ""}");
                }
                else
                {
                    if (toolCount == 0)
                        toolStart = entry.LineNumber;
                    toolEnd = entry.LineNumber;
                    toolCount++;
                }
                continue;
            }

            FlushTools();

            if (entry.Role is "user" or "assistant" && entry.Content is not null)
                blocks.Add($"L{entry.LineNumber}{timePart} {entry.Role}:\n{entry.Content}");
            else
                blocks.Add($"L{entry.LineNumber}: {entry.Raw}");
        }

        FlushTools();

        if (FormatMoreLinesHint(lines) is { } moreHint)
            blocks.Add(moreHint);

        if (blocks.Count == 0)
            return header.ToString();

        var output = new StringBuilder();
        output.Append(header).Append("\n\n");
        output.Append(string.Join("\n\n", blocks));
        return output.ToString();
    }

    private static string? FormatMoreLinesHint(RawLines lines)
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
            $"[{remaining} more {unit} after L{lines.To} (total {lines.Total}) — pass {range} or --tail {tail}]");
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
