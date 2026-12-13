namespace TacitContext.Core;

internal sealed record ServiceLogDays(DateOnly Today, IReadOnlyList<DateOnly> Dates);

internal sealed record ServiceLogDay(DateOnly Date, DateOnly Today, IReadOnlyList<ServiceLogEntry> Entries, int Next);

internal sealed record ServiceLogEntry(DateTimeOffset? Time, ServiceLogLevel Level, string Message);

internal enum ServiceLogLevel
{
    Information,
    Warning,
    Error,
}
