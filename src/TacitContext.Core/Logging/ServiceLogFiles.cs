using System.Globalization;
using System.Text.RegularExpressions;

namespace TacitContext.Core.Logging;

internal static partial class ServiceLogFiles
{
    public const string OutputTemplate = "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} {Level:u3} {Message:lj}{NewLine}{Exception}";

    public const int RetainedDays = 14;

    public static string DirectoryOf(string tacitHome) => Path.Combine(tacitHome, "logs");

    public static string RollingPathOf(string tacitHome) => Path.Combine(DirectoryOf(tacitHome), "tacit-.log");

    internal static string PathOf(string tacitHome, DateOnly day) =>
        Path.Combine(DirectoryOf(tacitHome), $"tacit-{day.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.log");

    internal static DateOnly? DayOf(string fileName)
    {
        var match = FileName().Match(fileName);
        return match.Success && DateOnly.TryParseExact(match.Groups[1].Value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? day
            : null;
    }

    [GeneratedRegex(@"^(\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3} [+-]\d{2}:\d{2}) (VRB|DBG|INF|WRN|ERR|FTL) (.*)$")]
    internal static partial Regex EventLine();

    internal const string TimeFormat = "yyyy-MM-dd HH:mm:ss.fff zzz";

    [GeneratedRegex(@"^tacit-(\d{8})\.log$")]
    private static partial Regex FileName();
}
