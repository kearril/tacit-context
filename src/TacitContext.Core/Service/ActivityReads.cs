using System.Globalization;
using System.Text;
using TacitContext.Core.Documents;
using TacitContext.Core.Git;
using TacitContext.Core.Injection;
using TacitContext.Core.Transcripts;
using TacitContext.Core.Writing;

namespace TacitContext.Core.Service;

internal sealed record DayCount(DateOnly Date, int Sessions);

internal sealed record ClientLatest(string Client, string Machine, DateTimeOffset Ended);

internal sealed record ActivityDays(DateOnly From, DateOnly To, IReadOnlyList<DayCount> Days, IReadOnlyList<ClientLatest> Clients);

internal sealed record DaySession(string Id, string Machine, string Client, DateTimeOffset Started, DateTimeOffset Ended, string Title);

/// <summary>
/// A service write of the day: <see cref="Kind"/> is the write's op name, <see cref="Target"/> the page slug or
/// workstream name it changed, and <see cref="Excerpt"/> a single-line plain excerpt of the added content when available.
/// </summary>
internal sealed record DayWrite(DateTimeOffset At, string Kind, string? Target, string? Title, string? Excerpt);

internal sealed record ActivityDay(
    DateOnly Date,
    IReadOnlyList<DaySession> Sessions,
    IReadOnlyList<DayWrite> Writes);

/// <summary>
/// What happened on a day, in a given time zone: the sessions active on that day by their last message time (from raw/),
/// and the service writes to context/ (commits that carry a Tacit-Op trailer: not hand edits, not syncs).
/// </summary>
internal sealed class ActivityReads(string contextPath, string rawPath)
{
    /// <summary>The most days one request for counts covers: eighteen weeks.</summary>
    public const int MaxDays = 18 * 7;

    /// <summary>A display title or excerpt is cut to this length, as tool summaries are in raw/.</summary>
    public const int FirstLength = TranscriptFiles.TitleLength;

    // The writes the day lists, by the subject the write commits with; corroborations, candidates and reviews are not
    // something the agent wrote down.
    private static readonly (string Prefix, string Kind)[] Recorded =
    [
        ("page: new ", WriteOp.PageNew),
        ("page: update ", WriteOp.PageUpdate),
        ("page: supersede ", WriteOp.PageSupersede),
        ("ws: new ", WriteOp.WorkstreamNew),
        ("ws: update ", WriteOp.WorkstreamUpdate),
        ("ws: set ", WriteOp.WorkstreamSet),
        ("ws: log ", WriteOp.WorkstreamLog),
        ("ws: status ", WriteOp.WorkstreamStatus),
        ("persona: add rule", WriteOp.RuleAdd),
    ];

    /// <summary>How many sessions were last active on each day from <paramref name="from"/> to <paramref name="to"/>; days without any are left out.</summary>
    public ActivityDays Days(DateOnly from, DateOnly to, TimeZoneInfo zone)
    {
        if (to < from || to.DayNumber - from.DayNumber + 1 > MaxDays)
            throw new TacitException(TacitError.RequestInvalid, $"A request covers 1 to {MaxDays} days; {from:yyyy-MM-dd} to {to:yyyy-MM-dd} does not.");
        var start = Midnight(from, zone);
        var end = Midnight(to.AddDays(1), zone);
        var days = Sessions(start, end)
            .GroupBy(session => LocalDate(session.Ended, zone))
            .Select(group => new DayCount(group.Key, group.Count()))
            .OrderBy(day => day.Date)
            .ToList();
        return new ActivityDays(from, to, days, Latest());
    }

    public async Task<ActivityDay> DayAsync(DateOnly date, TimeZoneInfo zone, CancellationToken cancellationToken)
    {
        var start = Midnight(date, zone);
        var end = Midnight(date.AddDays(1), zone);
        var sessions = Sessions(start, end).OrderBy(session => session.Ended).ToList();
        var writes = await WritesAsync(start, end, cancellationToken);
        return new ActivityDay(date, sessions, writes);
    }

    private static DateTimeOffset Midnight(DateOnly date, TimeZoneInfo zone)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        // Where a clock change skips midnight, the day starts at the first hour that exists.
        while (zone.IsInvalidTime(local))
            local = local.AddMinutes(30);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }

    private static DateOnly LocalDate(DateTimeOffset at, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);

    // A session's month folder is the month its first line was written (UTC), so a resumed session can live in an earlier
    // month folder while ending in [start, end). Only folders after end's UTC month can be skipped.
    private IEnumerable<DaySession> Sessions(DateTimeOffset start, DateTimeOffset end)
    {
        if (!Directory.Exists(rawPath))
            yield break;
        var endMonth = end.UtcDateTime.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        foreach (var machineFolder in Directory.EnumerateDirectories(rawPath))
        {
            var machine = Path.GetFileName(machineFolder);
            if (machine.StartsWith('.'))
                continue;
            foreach (var clientFolder in Directory.EnumerateDirectories(machineFolder))
            {
                var client = Path.GetFileName(clientFolder);
                foreach (var monthFolder in Directory.EnumerateDirectories(clientFolder))
                {
                    var month = Path.GetFileName(monthFolder);
                    if (!DateOnly.TryParseExact(month, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                        || string.CompareOrdinal(month, endMonth) > 0)
                        continue;
                    foreach (var file in Directory.EnumerateFiles(monthFolder, "*.jsonl"))
                    {
                        if (TranscriptFiles.ReadHeadTail(file) is not { } info || info.Ended < start || info.Ended >= end)
                            continue;
                        var id = $"{machine}/{client}/{month}/{Path.GetFileNameWithoutExtension(file)}";
                        yield return new DaySession(id, machine, client, info.Started, info.Ended, info.Title);
                    }
                }
            }
        }
    }

    // The latest active session of each client, on any machine, scanning all month folders via O(1) head/tail reads so
    // cross-month resumed sessions are never missed.
    private IReadOnlyList<ClientLatest> Latest()
    {
        if (!Directory.Exists(rawPath))
            return [];
        var latest = new Dictionary<string, ClientLatest>(StringComparer.Ordinal);
        foreach (var machineFolder in Directory.EnumerateDirectories(rawPath).Where(folder => !Path.GetFileName(folder).StartsWith('.')))
        {
            foreach (var clientFolder in Directory.EnumerateDirectories(machineFolder))
            {
                var client = Path.GetFileName(clientFolder);
                foreach (var monthFolder in Directory.EnumerateDirectories(clientFolder))
                {
                    var month = Path.GetFileName(monthFolder);
                    if (!DateOnly.TryParseExact(month, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                        continue;
                    foreach (var file in Directory.EnumerateFiles(monthFolder, "*.jsonl"))
                    {
                        if (TranscriptFiles.ReadHeadTail(file) is { } info && (!latest.TryGetValue(client, out var seen) || info.Ended > seen.Ended))
                            latest[client] = new ClientLatest(client, Path.GetFileName(machineFolder), info.Ended);
                    }
                }
            }
        }
        return latest.Values.OrderBy(item => item.Client, StringComparer.Ordinal).ToList();
    }

    private static readonly HashSet<string> FrontMatterKeys = new(StringComparer.Ordinal)
    {
        "title", "type", "tags", "sources", "created", "updated", "verified", "corroborated",
        "deprecated", "replaced_by", "supersedes", "status", "summary",
    };

    private async Task<IReadOnlyList<DayWrite>> WritesAsync(DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken)
    {
        var git = new GitCli(contextPath);
        if (!git.IsRepositoryRoot())
            return [];
        // git filters by commit date, which a rebase moves later, even days later for writes made offline; the author
        // date, when the write was made, decides the day. So only the start bounds the log, with room for clock skew.
        var since = start.AddDays(-2).ToString("O", CultureInfo.InvariantCulture);
        var (exitCode, output, _) = await git.TryRunAsync(cancellationToken,
            "log", $"--since={since}", $"--format=%H%x1f%aI%x1f%s%x1f%(trailers:key={WriteOp.Trailer},valueonly,separator=%x2C)%x1e");
        // A repository without commits has no log.
        if (exitCode != 0)
            return [];
        var matches = new List<(string Sha, DateTimeOffset At, string Kind, string? Target)>();
        foreach (var record in output.Split('\x1e', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = record.Trim('\n').Split('\x1f');
            if (fields.Length < 4 || fields[3].Trim().Length == 0
                || !DateTimeOffset.TryParse(fields[1], CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
                || at < start || at >= end
                || ParseWrite(fields[2]) is not { } parsed)
                continue;
            matches.Add((fields[0].Trim(), at, parsed.Kind, parsed.Target));
        }
        if (matches.Count == 0)
            return [];
        var patches = await PatchesAsync(git, matches.Select(match => match.Sha).ToList(), cancellationToken);
        return matches
            .OrderBy(match => match.At)
            .Select(match => BuildWrite(match.At, match.Kind, match.Target, patches.GetValueOrDefault(match.Sha)))
            .ToList();
    }

    private static (string Kind, string? Target)? ParseWrite(string subject)
    {
        foreach (var (prefix, kind) in Recorded)
        {
            if (!subject.StartsWith(prefix, StringComparison.Ordinal))
                continue;
            var rest = subject[prefix.Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var target = kind switch
            {
                WriteOp.RuleAdd => null,
                // page: supersede <old> with <new>
                WriteOp.PageSupersede => rest.Length >= 3 ? rest[2] : null,
                _ => rest.FirstOrDefault(),
            };
            return (kind, target);
        }
        return null;
    }

    private DayWrite BuildWrite(DateTimeOffset at, string kind, string? target, string? patch)
    {
        var title = kind is WriteOp.PageNew or WriteOp.PageUpdate or WriteOp.PageSupersede && target is not null && Markdown.IsSlug(target)
            && Load(Path.Combine(contextPath, "pages", target + ".md")) is { } page
            ? PageText.Parse(page).Title
            : null;
        return new DayWrite(at, kind, target, title, ExtractExcerpt(kind, target, patch));
    }

    // Fetch patches for only the day's matching commits in one git invocation, avoiding diffing the whole log range.
    private static async Task<Dictionary<string, string>> PatchesAsync(GitCli git, IReadOnlyList<string> shas, CancellationToken cancellationToken)
    {
        var args = new List<string>(shas.Count + 6)
        {
            "show", "--patch", "--unified=0", "--no-color", "--format=%x1e%H%x1f",
        };
        args.AddRange(shas);
        var (exitCode, output, _) = await git.TryRunAsync(cancellationToken, [.. args]);
        var patches = new Dictionary<string, string>(StringComparer.Ordinal);
        if (exitCode != 0)
            return patches;
        foreach (var chunk in output.Split('\x1e', StringSplitOptions.RemoveEmptyEntries))
        {
            var sep = chunk.IndexOf('\x1f');
            if (sep <= 0)
                continue;
            var sha = chunk[..sep].Trim();
            if (sha.Length > 0)
                patches[sha] = chunk[(sep + 1)..];
        }
        return patches;
    }

    private static string? ExtractExcerpt(string kind, string? target, string? patch)
    {
        if (string.IsNullOrEmpty(patch))
            return null;
        var expectedPath = kind switch
        {
            WriteOp.RuleAdd => "persona.md",
            WriteOp.PageNew or WriteOp.PageUpdate or WriteOp.PageSupersede when target is not null => $"pages/{target}.md",
            WriteOp.WorkstreamNew or WriteOp.WorkstreamUpdate or WriteOp.WorkstreamSet or WriteOp.WorkstreamLog or WriteOp.WorkstreamStatus when target is not null => $"workstreams/{target}.md",
            _ => null,
        };
        var hasFrontMatter = kind != WriteOp.RuleAdd;
        var inTarget = false;
        var inHunk = false;
        var inFrontMatter = false;
        var frontMatterClosed = false;
        var seenBody = false;
        var inFrontMatterList = false;
        var inSources = false;
        var newLine = 0;

        string? addedSummary = null;
        string? addedStatus = null;
        string? bulletLine = null;
        string? bodyLine = null;
        string? headingLine = null;

        foreach (var raw in patch.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                inTarget = false;
                inHunk = false;
                inFrontMatter = false;
                frontMatterClosed = false;
                seenBody = false;
                inFrontMatterList = false;
                inSources = false;
                continue;
            }
            if (!inHunk && line.StartsWith("+++ ", StringComparison.Ordinal))
            {
                var path = line[4..];
                if (path.StartsWith("b/", StringComparison.Ordinal))
                    path = path[2..];
                inTarget = expectedPath is null || string.Equals(path, expectedPath, StringComparison.Ordinal);
                inFrontMatter = false;
                frontMatterClosed = false;
                seenBody = false;
                inFrontMatterList = false;
                inSources = false;
                continue;
            }
            if (!inTarget)
                continue;
            if (line.StartsWith("@@ ", StringComparison.Ordinal))
            {
                inHunk = true;
                newLine = ParseHunkStart(line);
                inFrontMatterList = false;
                continue;
            }
            if (!inHunk || !line.StartsWith('+'))
                continue;

            var content = line[1..];
            var lineNumber = newLine++;
            var trimmed = content.Trim();

            if (hasFrontMatter)
            {
                if (lineNumber == 1 && trimmed == "---")
                {
                    inFrontMatter = true;
                    continue;
                }
                if (inFrontMatter)
                {
                    if (trimmed == "---")
                    {
                        inFrontMatter = false;
                        frontMatterClosed = true;
                    }
                    else if (TryFrontMatterField(content, out var key, out var value))
                    {
                        RecordWorkstreamField(key, value, ref addedSummary, ref addedStatus);
                    }
                    continue;
                }
                if (!frontMatterClosed && !seenBody)
                {
                    if (trimmed == "---")
                    {
                        frontMatterClosed = true;
                        continue;
                    }
                    if (TryFrontMatterField(content, out var fieldKey, out var fieldValue))
                    {
                        RecordWorkstreamField(fieldKey, fieldValue, ref addedSummary, ref addedStatus);
                        inFrontMatterList = fieldValue.Length == 0 && fieldKey is "tags" or "sources" or "supersedes";
                        continue;
                    }
                    if (inFrontMatterList)
                    {
                        if (content.Length > 0 && char.IsWhiteSpace(content[0]) && trimmed.StartsWith("- ", StringComparison.Ordinal))
                            continue;
                        inFrontMatterList = false;
                    }
                }
            }

            if (trimmed.Length == 0 || trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("<!--", StringComparison.Ordinal))
                continue;

            seenBody = true;

            if (trimmed.StartsWith('#'))
            {
                var heading = trimmed.TrimStart('#').Trim();
                if (kind is WriteOp.PageNew or WriteOp.PageUpdate or WriteOp.PageSupersede)
                    inSources = string.Equals(heading, "Sources", StringComparison.OrdinalIgnoreCase);
                if (!inSources && heading.Length > 0 && headingLine is null)
                    headingLine = heading;
                continue;
            }

            if (inSources)
                continue;

            if (kind == WriteOp.RuleAdd)
            {
                if (IsBullet(trimmed))
                    bulletLine ??= CleanExcerpt(trimmed, stripLogPrefix: false);
                else if (!trimmed.StartsWith('>'))
                    bodyLine ??= CleanExcerpt(trimmed, stripLogPrefix: false);
                continue;
            }

            if (kind == WriteOp.WorkstreamLog)
            {
                if (IsBullet(trimmed))
                    bulletLine ??= CleanExcerpt(trimmed, stripLogPrefix: true);
                else
                    bodyLine ??= CleanExcerpt(trimmed, stripLogPrefix: true);
                continue;
            }

            if (kind == WriteOp.WorkstreamUpdate && IsBullet(trimmed) && HasLogDatePrefix(trimmed[2..].TrimStart()))
            {
                bulletLine ??= CleanExcerpt(trimmed, stripLogPrefix: true);
                continue;
            }

            if (kind is WriteOp.PageNew or WriteOp.PageUpdate or WriteOp.PageSupersede
                && IsBullet(trimmed) && trimmed[2..].TrimStart().StartsWith("raw:", StringComparison.Ordinal))
                continue;

            bodyLine ??= CleanExcerpt(trimmed, stripLogPrefix: false);
        }

        var chosen = kind switch
        {
            WriteOp.RuleAdd => bulletLine ?? bodyLine,
            WriteOp.WorkstreamNew => CleanScalar(addedSummary) ?? bodyLine ?? CleanExcerpt(headingLine, stripLogPrefix: false),
            WriteOp.WorkstreamUpdate => bulletLine ?? bodyLine ?? CleanScalar(addedSummary) ?? CleanScalar(addedStatus) ?? CleanExcerpt(headingLine, stripLogPrefix: false),
            WriteOp.WorkstreamLog => bulletLine ?? bodyLine,
            WriteOp.WorkstreamStatus => CleanScalar(addedSummary) ?? CleanScalar(addedStatus),
            WriteOp.WorkstreamSet => bodyLine ?? CleanScalar(addedSummary) ?? CleanExcerpt(headingLine, stripLogPrefix: false),
            _ => bodyLine ?? CleanExcerpt(headingLine, stripLogPrefix: false),
        };
        return string.IsNullOrEmpty(chosen) ? null : TranscriptFiles.Cut(chosen);
    }

    private static void RecordWorkstreamField(string key, string value, ref string? summary, ref string? status)
    {
        if (string.Equals(key, "summary", StringComparison.OrdinalIgnoreCase) && value.Length > 0)
            summary ??= value;
        else if (string.Equals(key, "status", StringComparison.OrdinalIgnoreCase) && value.Length > 0)
            status ??= value;
    }

    private static int ParseHunkStart(string header)
    {
        var plus = header.IndexOf('+');
        if (plus < 0)
            return 0;
        var end = plus + 1;
        while (end < header.Length && char.IsAsciiDigit(header[end]))
            end++;
        return int.TryParse(header.AsSpan(plus + 1, end - plus - 1), CultureInfo.InvariantCulture, out var line) ? line : 0;
    }

    private static bool TryFrontMatterField(string content, out string key, out string value)
    {
        key = "";
        value = "";
        if (content.Length == 0 || char.IsWhiteSpace(content[0]))
            return false;
        var colon = content.IndexOf(':');
        if (colon <= 0)
            return false;
        var candidate = content[..colon];
        if (!FrontMatterKeys.Contains(candidate))
            return false;
        key = candidate;
        value = content[(colon + 1)..].Trim();
        return true;
    }

    private static bool IsBullet(string trimmed) =>
        trimmed.Length > 2 && (trimmed[0] is '-' or '*' or '+') && trimmed[1] == ' ';

    private static string? CleanScalar(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var text = raw.Trim();
        if (text.Length >= 2 && ((text[0] == '"' && text[^1] == '"') || (text[0] == '\'' && text[^1] == '\'')))
            text = text[1..^1].Replace("\\\"", "\"", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal);
        return CleanExcerpt(text, stripLogPrefix: false);
    }

    private static string? CleanExcerpt(string? raw, bool stripLogPrefix)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var text = raw.Trim();
        if (IsBullet(text))
            text = text[2..].TrimStart();
        else if (text.StartsWith("> ", StringComparison.Ordinal))
            text = text[2..].TrimStart();
        if (stripLogPrefix)
            text = StripWorkstreamLogPrefix(text);
        text = StripInlineMarkdown(text);
        text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length == 0 ? null : text;
    }

    private static bool HasLogDatePrefix(string text) =>
        text.Length >= 10 && DateOnly.TryParseExact(text.AsSpan(0, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    // Strips leading "YYYY-MM-DD (machine): " or "YYYY-MM-DD: " from ws-log entries so the card shows the note itself.
    private static string StripWorkstreamLogPrefix(string text)
    {
        if (!HasLogDatePrefix(text))
            return text;
        var rest = text.AsSpan(10).TrimStart();
        if (rest.StartsWith("("))
        {
            var close = rest.IndexOf(')');
            if (close > 0)
                rest = rest[(close + 1)..].TrimStart();
        }
        if (rest.StartsWith(":") || rest.StartsWith("—") || rest.StartsWith("-"))
            rest = rest[1..].TrimStart();
        return rest.Length > 0 ? rest.ToString() : text;
    }

    private static string StripInlineMarkdown(string text)
    {
        var output = new StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length)
        {
            // [[slug|label]] or [[slug]] -> label / slug
            if (i + 1 < text.Length && text[i] == '[' && text[i + 1] == '[')
            {
                var close = text.IndexOf("]]", i + 2, StringComparison.Ordinal);
                if (close > i + 2)
                {
                    var inner = text.AsSpan(i + 2, close - i - 2);
                    var pipe = inner.IndexOf('|');
                    output.Append(pipe >= 0 ? inner[(pipe + 1)..] : inner);
                    i = close + 2;
                    continue;
                }
            }
            // [label](url) -> label
            if (text[i] == '[')
            {
                var closeBracket = text.IndexOf(']', i + 1);
                if (closeBracket > i + 1 && closeBracket + 1 < text.Length && text[closeBracket + 1] == '(')
                {
                    var closeParen = text.IndexOf(')', closeBracket + 2);
                    if (closeParen > closeBracket + 2)
                    {
                        output.Append(text.AsSpan(i + 1, closeBracket - i - 1));
                        i = closeParen + 1;
                        continue;
                    }
                }
            }
            if (text[i] == '`')
            {
                i++;
                continue;
            }
            if (i + 1 < text.Length && ((text[i] == '*' && text[i + 1] == '*') || (text[i] == '_' && text[i + 1] == '_')))
            {
                i += 2;
                continue;
            }
            output.Append(text[i++]);
        }
        return output.ToString();
    }

    private static string? Load(string path) => File.Exists(path) ? TextFile.Read(path)?.Text : null;
}
