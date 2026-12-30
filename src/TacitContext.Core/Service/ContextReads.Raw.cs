using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using TacitContext.Core.Configuration;
using TacitContext.Core.Injection;
using TacitContext.Core.Search;
using TacitContext.Core.Transcripts;

namespace TacitContext.Core.Service;

internal sealed partial class ContextReads
{
    public (IReadOnlyList<RawItem> Sessions, int Total) RawSessions(
        string? machineName,
        string? client,
        int? limit = null,
        string? cwd = null,
        string? since = null,
        string? until = null)
    {
        var filter = RawTimeRange.BuildFilter(machineName, client, cwd, since, until, _time);

        var (rows, total) = index.ListRawSessions(filter, limit);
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
        if (!RawIndex.TryParseRawTarget(id, allowLineRange: false, out var parsed, out var error, "Transcript outline"))
            throw new TacitException(TacitError.RequestInvalid, error);
        var canonical = ResolveForRead(parsed.BareId, id);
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
    /// Validates a transcript id/line-range target and range/pagination arguments for both CLI local validation
    /// and HTTP <c>GET /api/raw/lines</c>.
    /// </summary>
    public static bool ValidateRawShowArgs(
        string? id,
        int? from,
        int? to,
        int? limit,
        int? tail,
        int? around,
        out ParsedRawTarget parsed,
        [NotNullWhen(false)] out string? error,
        bool cliFlags = false)
    {
        if (!RawIndex.TryParseRawTarget(id, allowLineRange: true, out parsed, out error))
            return false;

        if (parsed.HasLineRange && (tail.HasValue || from.HasValue || to.HasValue))
        {
            error = cliFlags
                ? "Cannot combine a #L line range with --tail."
                : "Cannot combine a #L line range with from, to or tail.";
            return false;
        }

        var effectiveFrom = parsed.HasLineRange ? parsed.LineFrom : from;
        var effectiveTo = parsed.HasLineRange ? parsed.LineTo : to;

        if (tail.HasValue && (effectiveFrom.HasValue || effectiveTo.HasValue))
        {
            error = "Cannot combine tail with from or to.";
            return false;
        }
        if (around.HasValue && tail.HasValue)
        {
            error = cliFlags ? "Cannot combine --around with --tail." : "Cannot combine around with tail.";
            return false;
        }
        if (around.HasValue && !effectiveFrom.HasValue && !effectiveTo.HasValue)
        {
            error = cliFlags
                ? "--around requires a target #L<from>[-<to>] line range."
                : "around requires a target line range (#L<from>[-<to>], from, or to).";
            return false;
        }
        if (effectiveFrom is <= 0)
        {
            error = "from must be at least 1.";
            return false;
        }
        if (effectiveTo is <= 0)
        {
            error = "to must be at least 1.";
            return false;
        }
        if (limit is <= 0)
        {
            error = "limit must be at least 1.";
            return false;
        }
        if (tail is <= 0)
        {
            error = cliFlags ? "--tail must be at least 1." : "tail must be at least 1.";
            return false;
        }
        if (around is <= 0)
        {
            error = cliFlags ? "--around must be at least 1." : "around must be at least 1.";
            return false;
        }
        if (effectiveFrom.HasValue && effectiveTo.HasValue && effectiveTo.Value < effectiveFrom.Value)
        {
            error = "to must be greater than or equal to from.";
            return false;
        }

        error = null;
        return true;
    }

    /// <summary>
    /// Lines of a transcript, 1-based. Supports #L&lt;from&gt;[-&lt;to&gt;], from, to, limit, tail, turn-aware
    /// around and non-diluting folded-tool pagination. Throws <see cref="TacitException"/> with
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
        if (!ValidateRawShowArgs(id, from, to, limit, tail, around, out var parsed, out var error))
            throw new TacitException(TacitError.RequestInvalid, error);

        if (parsed.HasLineRange)
        {
            from = parsed.LineFrom;
            to = parsed.LineTo;
        }

        var canonical = ResolveForRead(parsed.BareId, id);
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
                RawIndex.FormatAmbiguousIdMessage(rawInput, resolution.Candidates!)),
            RawIdResolutionKind.Invalid => throw new TacitException(
                TacitError.RequestInvalid,
                $"\"{rawInput}\" is not a valid transcript id (expected [raw:]machine/client/YYYY-MM/session or a hex prefix of at least 6 characters)."),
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

    private byte[]? ReadRawBytes(string id)
    {
        var path = Path.Combine(rawPath, id + ".jsonl");
        return File.Exists(path) ? TextFile.ReadSharedBytes(path) : null;
    }
}
