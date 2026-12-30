using System.Globalization;
using System.Text;
using ConsoleAppFramework;
using TacitContext.Core.Search;
using TacitContext.Core.Service;
using TacitContext.Host.Api;

namespace TacitContext.Cli;

internal sealed partial class ContextCommands
{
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
            if (sort is not null && !Core.Search.RawSearch.TryParseFindSort(sort, out _, out _))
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
            if (sort is not null && !Core.Search.RawSearch.TryParseLocateSort(sort, out _, out _))
                throw new UsageException($"Invalid --sort '{sort}'. Valid values: lines, relevance.");
            if (!RawIndex.TryParseRawTarget(id, allowLineRange: false, out _, out var idError, "Transcript locate"))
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
            if (reply.Session is { } session)
            {
                var handle = Core.Search.RawSearch.FormatSessionHandle(session.Source, session.ShortId);
                var headerParts = Core.Search.RawSearch.BuildSessionHeaderContext(session);
                var headerContext = headerParts.Count > 0 ? $"  ({string.Join(style.Dot, headerParts)})" : "";
                text.Append(style.Accent(handle)).Append(style.Dim(headerContext));
                if (session.Title is { Length: > 0 } sessionTitle)
                    text.Append("  ").Append(style.Bold(sessionTitle));
                text.Append("\n\n");
            }

            for (var i = 0; i < reply.Items.Count; i++)
            {
                if (i > 0)
                    text.Append('\n');
                var item = reply.Items[i];
                var location = Core.Search.RawSearch.FormatLocation(item.Source, item.ShortId, item.LineFrom, item.LineTo);
                text.Append(style.Dim(string.Create(CultureInfo.InvariantCulture, $"{i + 1}."))).Append(' ')
                    .Append(style.Accent(location));

                if (reply.Session is { } activeSession)
                {
                    if (Core.Search.RawSearch.FormatSingleSessionItemDate(item.Date, activeSession.Date) is { } itemDate)
                        text.Append(style.Dim($"  ({itemDate})"));
                }
                else
                {
                    var contextParts = Core.Search.RawSearch.BuildCrossSessionContext(
                        item.Source, item.Probability, item.Date, item.Project, item.SessionHits);
                    if (contextParts.Count > 0)
                        text.Append(style.Dim($"  ({string.Join(style.Dot, contextParts)})"));
                    if (item.Title is { Length: > 0 } title)
                        text.Append("  ").Append(style.Bold(title));
                }

                text.Append('\n');
                text.Append("   ").Append(style.Dim("Match:")).Append(' ').Append(item.Match).Append('\n');
                if (item.MatchedTool is { Length: > 0 } matchedTool)
                    text.Append("   ").Append(style.Dim("Tool:")).Append(' ').Append(matchedTool).Append('\n');
                if (item.SecondaryRange is { } secondary)
                    text.Append("   ").Append(style.Dim("Also:")).Append(' ').Append(style.Accent(Core.Search.RawSearch.FormatLineRange(secondary))).Append('\n');
            }
        }

        AppendSearchFooter(text, reply.Items.Count, reply.TotalMatches, reply.Notes, style);
        return text.ToString();
    }

    private const int DefaultRawListLimit = 20;

    /// <summary>List captured sessions: id, local active time, line count, project and title.</summary>
    /// <param name="machine">Only this machine's.</param>
    /// <param name="client">Only this client's.</param>
    /// <param name="cwd">Only sessions whose working directory contains this text (case-insensitive).</param>
    /// <param name="since">Only sessions active since YYYY-MM-DD or &lt;n&gt;h/&lt;n&gt;d/&lt;n&gt;w.</param>
    /// <param name="until">Only sessions active up to YYYY-MM-DD or &lt;n&gt;h/&lt;n&gt;d/&lt;n&gt;w.</param>
    /// <param name="limit">Maximum number of sessions to print (default 20).</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("raw list")]
    public Task<int> RawList(
        string? machine = null,
        string? client = null,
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
            if (!RawIndex.TryParseRawTarget(id, allowLineRange: false, out _, out var idError, "Transcript outline"))
                throw new UsageException(idError);
            return run.Print<RawOutline>(
                await api.GetAsync("raw/outline" + Query(("id", id)), cancellationToken),
                json,
                reply => FormatRawOutline(reply, full, run.Options.Time.LocalTimeZone, run.Console.OutStyle));
        });

    /// <summary>Print a transcript as readable dialogue.</summary>
    /// <param name="id">Transcript short id (raw:&lt;hash8&gt;) or canonical id, optional #Lfrom-to.</param>
    /// <param name="tail">Read the last N lines of the session.</param>
    /// <param name="around">Expand the target line range by N logical turns before and after.</param>
    /// <param name="tools">Expand tool summary lines instead of folding consecutive tool runs.</param>
    /// <param name="full">Disable default character budget and single-message truncation (does not lift the default 50-line window).</param>
    /// <param name="json">Print the service's JSON.</param>
    [Command("raw show")]
    public Task<int> RawShow(
        [Argument] string id,
        int? tail = null,
        int? around = null,
        bool tools = false,
        bool full = false,
        bool json = false,
        CancellationToken cancellationToken = default) =>
        run.WithService(async api =>
        {
            if (!ContextReads.ValidateRawShowArgs(id, from: null, to: null, limit: null, tail, around, out var parsed, out var showError, cliFlags: true))
                throw new UsageException(showError);

            var isExplicitSingleLine = !around.HasValue && !tail.HasValue && parsed.IsSingleLine;
            var foldTools = !json && !tools && !parsed.HasLineRange && !tail.HasValue && !around.HasValue;

            return run.Print<RawLines>(
                await api.GetAsync("raw/lines" + Query(
                    ("id", id),
                    ("tail", Number(tail)),
                    ("around", Number(around)),
                    ("foldTools", foldTools ? "true" : null)), cancellationToken),
                json,
                lines => FormatRawShow(lines, tools, run.Options.Time.LocalTimeZone, run.Console.OutStyle, full, isExplicitSingleLine));
        });

    private static string FormatLocalListTime(string? iso, TimeZoneInfo zone) =>
        iso is not null && DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? TimeZoneInfo.ConvertTime(parsed, zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : "-";
}
