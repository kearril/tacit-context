using System.Globalization;
using System.Text;

namespace TacitContext.Core.Logging;

internal static class ServiceLogReader
{
    public static IReadOnlyList<DateOnly> Days(string tacitHome)
    {
        var directory = ServiceLogFiles.DirectoryOf(tacitHome);
        if (!Directory.Exists(directory))
            return [];
        return [.. Directory.EnumerateFiles(directory)
            .Select(path => ServiceLogFiles.DayOf(Path.GetFileName(path)))
            .OfType<DateOnly>()
            .OrderDescending()];
    }

    public static IReadOnlyList<ServiceLogEntry>? Read(string tacitHome, DateOnly day)
    {
        string text;
        try
        {
            // The service holds the file open for writing; Serilog's shared mode lets others read and roll it meanwhile.
            using var stream = new FileStream(
                ServiceLogFiles.PathOf(tacitHome, day), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            text = reader.ReadToEnd();
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
        return Parse(text);
    }

    // Drop an unterminated final line because the writer may still be flushing it.
    private static List<ServiceLogEntry> Parse(string text)
    {
        var entries = new List<ServiceLogEntry>();
        var end = text.LastIndexOf('\n');
        if (end < 0)
            return entries;
        DateTimeOffset? time = null;
        var level = ServiceLogLevel.Information;
        StringBuilder? message = null;

        foreach (var raw in text[..end].Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var start = ServiceLogFiles.EventLine().Match(line);
            if (start.Success
                && DateTimeOffset.TryParseExact(
                    start.Groups[1].Value, ServiceLogFiles.TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedTime))
            {
                Flush();
                time = parsedTime;
                level = LevelOf(start.Groups[2].Value);
                message = new StringBuilder(start.Groups[3].Value);
            }
            else if (message is null)
            {
                if (line.Length == 0)
                    continue;
                message = new StringBuilder(line);
            }
            else
            {
                message.Append('\n').Append(line);
            }
        }
        Flush();
        return entries;

        void Flush()
        {
            if (message is not null)
                entries.Add(new ServiceLogEntry(time, level, message.ToString().TrimEnd('\n')));
            message = null;
        }
    }

    private static ServiceLogLevel LevelOf(string code) => code switch
    {
        "WRN" => ServiceLogLevel.Warning,
        "ERR" or "FTL" => ServiceLogLevel.Error,
        _ => ServiceLogLevel.Information,
    };
}
