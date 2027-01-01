using System.Globalization;
using System.Text.RegularExpressions;
using TacitContext.Core.Transcripts;

namespace TacitContext.Core.Search;

/// <summary>
/// Parses raw search/list time bounds (YYYY-MM-DD or relative &lt;n&gt;h/&lt;n&gt;d/&lt;n&gt;w) and formats session dates in
/// the service's local time zone.
/// </summary>
internal static partial class RawTimeRange
{
    public static RawFilter BuildFilter(
        string? machine,
        string? client,
        string? cwd,
        string? since,
        string? until,
        TimeProvider time)
    {
        var sinceAt = string.IsNullOrWhiteSpace(since) ? (DateTimeOffset?)null : ParseBound(since.Trim(), isUntil: false, time);
        var untilExclusiveAt = string.IsNullOrWhiteSpace(until) ? (DateTimeOffset?)null : ParseBound(until.Trim(), isUntil: true, time);
        if (sinceAt is not null && untilExclusiveAt is not null && sinceAt.Value >= untilExclusiveAt.Value)
            throw new TacitException(TacitError.RequestInvalid, "The time range is empty: since must be earlier than until.");

        return new RawFilter(
            Machine: NonBlank(machine),
            Client: NonBlank(client),
            Cwd: NonBlank(cwd),
            SinceUtc: sinceAt is null ? null : TranscriptCollector.Iso(sinceAt.Value),
            UntilExclusiveUtc: untilExclusiveAt is null ? null : TranscriptCollector.Iso(untilExclusiveAt.Value));
    }

    public static DateTimeOffset ParseBound(string text, bool isUntil, TimeProvider time)
    {
        if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            if (day.Year is <= 1 or >= 9999)
                throw new TacitException(TacitError.RequestInvalid, $"\"{text}\" is out of range for a date (YYYY-MM-DD).");
            var boundary = isUntil ? day.AddDays(1) : day;
            return LocalMidnight(boundary, time.LocalTimeZone);
        }

        var match = RelativeRegex().Match(text);
        if (match.Success)
        {
            if (!long.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
                throw new TacitException(TacitError.RequestInvalid, $"\"{text}\" must use a positive duration (e.g. 12h, 7d, 2w).");

            var unit = char.ToLowerInvariant(match.Groups[2].Value[0]);
            var now = time.GetUtcNow();
            long hours;
            try
            {
                hours = unit switch
                {
                    'h' => amount,
                    'd' => checked(amount * 24L),
                    'w' => checked(amount * 24L * 7L),
                    _ => throw new TacitException(TacitError.RequestInvalid, $"\"{text}\" is not a valid time."),
                };
            }
            catch (OverflowException)
            {
                throw new TacitException(TacitError.RequestInvalid, $"\"{text}\" duration is too large.");
            }

            // Cap against TimeSpan.MaxValue and DateTimeOffset.MinValue so subtracting never overflows.
            var maxHours = (long)Math.Floor((now - DateTimeOffset.MinValue).TotalHours);
            if (hours > maxHours || hours > (long)TimeSpan.MaxValue.TotalHours)
                throw new TacitException(TacitError.RequestInvalid, $"\"{text}\" duration is out of range.");
            return now - TimeSpan.FromHours(hours);
        }

        throw new TacitException(TacitError.RequestInvalid, $"\"{text}\" is not a valid time (use YYYY-MM-DD, <n>h, <n>d or <n>w).");
    }

    /// <summary>Formats a session's start/end UTC timestamps into local YYYY-MM-DD or YYYY-MM-DD..YYYY-MM-DD, or null.</summary>
    public static string? FormatSessionDate(string startedUtc, string endedUtc, TimeZoneInfo zone)
    {
        var startDay = ParseLocalDate(startedUtc, zone);
        var endDay = ParseLocalDate(endedUtc, zone);
        if (startDay is null && endDay is null)
            return null;
        if (startDay is { } s && endDay is { } e && s != e)
            return $"{s.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}..{e.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
        return (endDay ?? startDay)!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Formats a chunk's own UTC timestamps into local <c>YYYY-MM-DD HH:mm</c> (or <c>YYYY-MM-DD..YYYY-MM-DD HH:mm</c>
    /// when a single chunk spans midnight). Returns null when the chunk has no valid timestamps so callers never
    /// fabricate a chunk clock time from session-level metadata.
    /// </summary>
    public static string? FormatChunkDateTime(string tsFromUtc, string tsToUtc, TimeZoneInfo zone)
    {
        var start = ParseLocalDateTime(tsFromUtc, zone);
        var end = ParseLocalDateTime(tsToUtc, zone);
        if (start is null && end is null)
            return null;
        var primary = (end ?? start)!.Value;
        if (start is { } s && end is { } e && DateOnly.FromDateTime(s) != DateOnly.FromDateTime(e))
            return $"{s.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}..{e.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}";
        return primary.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    private static DateOnly? ParseLocalDate(string utcIso, TimeZoneInfo zone) =>
        ParseLocalDateTime(utcIso, zone) is { } dt ? DateOnly.FromDateTime(dt) : null;

    private static DateTime? ParseLocalDateTime(string utcIso, TimeZoneInfo zone)
    {
        if (utcIso.Length == 0
            || !DateTimeOffset.TryParse(utcIso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
            return null;
        return TimeZoneInfo.ConvertTime(parsed, zone).DateTime;
    }

    private static DateTimeOffset LocalMidnight(DateOnly date, TimeZoneInfo zone)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        // Where a DST spring-forward skips midnight, the day starts at the first local time that exists.
        while (zone.IsInvalidTime(local))
            local = local.AddMinutes(30);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }

    private static string? NonBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    [GeneratedRegex(@"^(\d+)([hHdDwW])$")]
    private static partial Regex RelativeRegex();
}
