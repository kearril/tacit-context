using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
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
            if (sort is not null && !ContextSearch.TryParseLocateSort(sort, out _, out _))
                throw new UsageException($"Invalid --sort '{sort}'. Valid values: lines, relevance.");
            if (!ContextSearch.TryNormalizeSessionId(id, out _, out var idError))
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

    [GeneratedRegex(@"^#L(\d+)(?:-(\d+))?$")]
    private static partial Regex SingleLineRangeFragment();
}
