using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TacitContext.Core.Transcripts;

internal sealed record TranscriptHeadTail(DateTimeOffset Started, DateTimeOffset Ended, string Title);

/// <summary>
/// Reads titles and start/end timestamps from normalized raw/*.jsonl files without parsing middle turns.
/// </summary>
internal static partial class TranscriptFiles
{
    public const int TitleLength = 160;
    private const int SmallFileBytes = 8192;
    private const int TailChunkBytes = 4096;

    /// <summary>
    /// Reads start time, end time and display title (meta.title or first user turn) using O(1) head/tail IO on large
    /// files. Returns null when the file cannot be read or carries no usable timestamp and title.
    /// </summary>
    public static TranscriptHeadTail? ReadHeadTail(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length == 0)
                return null;
            if (stream.Length <= SmallFileBytes)
                return ReadSmallHeadTail(stream);

            var (started, title) = ReadHead(stream);
            if (started is null || title is null)
                return null;
            var ended = ReadTailTimestamp(stream)?.At ?? started.Value;
            return new TranscriptHeadTail(started.Value, ended, title);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Shortens a leading user home directory prefix to "~" and normalizes separators to "/".</summary>
    public static string ShortenHome(string path)
    {
        var normalized = path.Trim().Replace('\\', '/');
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).Replace('\\', '/').TrimEnd('/');
        if (home.Length == 0)
            return normalized;
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        if (string.Equals(normalized.TrimEnd('/'), home, comparison))
            return "~";
        if (normalized.StartsWith(home + "/", comparison))
            return "~" + normalized[home.Length..];
        return normalized;
    }

    /// <summary>The final path segment of a working directory (project name), or null for home/root-only paths.</summary>
    public static string? ProjectName(string? cwd)
    {
        if (string.IsNullOrWhiteSpace(cwd))
            return null;
        var segments = cwd.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        for (var i = segments.Length - 1; i >= 0; i--)
        {
            var segment = segments[i].Trim();
            if (segment.Length > 0 && segment != "~" && !segment.EndsWith(':'))
                return segment;
        }

        return null;
    }

    public static string Cut(string text)
    {
        var flat = Whitespace().Replace(text, " ").Trim();
        if (flat.Length <= TitleLength)
            return flat;
        var cut = TitleLength - 1;
        if (char.IsHighSurrogate(flat[cut - 1]))
            cut--;
        return flat[..cut] + "…";
    }

    private static TranscriptHeadTail? ReadSmallHeadTail(FileStream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        DateTimeOffset? started = null;
        DateTimeOffset? ended = null;
        string? metaTitle = null;
        string? firstUser = null;
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || ParseLine(line) is not { } parsed)
                continue;
            var at = TryParseTime(parsed.Ts);
            started ??= at;
            if (parsed.Role == "meta")
            {
                metaTitle ??= NonBlank(parsed.Title);
                continue;
            }

            if (at is not null)
                ended = at;
            if (metaTitle is null && firstUser is null && parsed.Role == "user" && NonBlank(parsed.Text) is { } words)
                firstUser = Cut(words);
        }

        var title = metaTitle is not null ? Cut(metaTitle) : firstUser;
        if (started is null || title is null)
            return null;
        return new TranscriptHeadTail(started.Value, ended ?? started.Value, title);
    }

    private static (DateTimeOffset? Started, string? Title) ReadHead(FileStream stream)
    {
        stream.Seek(0, SeekOrigin.Begin);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 2048, leaveOpen: true);
        DateTimeOffset? started = null;
        string? metaTitle = null;
        string? firstUser = null;
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || ParseLine(line) is not { } parsed)
                continue;
            started ??= TryParseTime(parsed.Ts);
            if (parsed.Role == "meta")
            {
                metaTitle ??= NonBlank(parsed.Title);
                if (started is not null && metaTitle is not null)
                    return (started, Cut(metaTitle));
                continue;
            }

            if (metaTitle is null && firstUser is null && parsed.Role == "user" && NonBlank(parsed.Text) is { } words)
                firstUser = Cut(words);
            if (started is not null && (metaTitle is not null || firstUser is not null))
                return (started, metaTitle is not null ? Cut(metaTitle) : firstUser);
        }

        return (started, metaTitle is not null ? Cut(metaTitle) : firstUser);
    }

    private static (string Raw, DateTimeOffset At)? ReadTailTimestamp(FileStream stream)
    {
        var length = stream.Length;
        long window = TailChunkBytes;
        while (true)
        {
            var offset = Math.Max(0, length - window);
            var size = (int)(length - offset);
            stream.Seek(offset, SeekOrigin.Begin);
            var buffer = new byte[size];
            var read = 0;
            while (read < size)
            {
                var n = stream.Read(buffer, read, size - read);
                if (n == 0)
                    break;
                read += n;
            }

            // Skip a potentially split UTF-8 line at the start of the chunk unless reading from byte 0.
            var start = 0;
            if (offset > 0)
            {
                var newline = Array.IndexOf(buffer, (byte)'\n', 0, read);
                start = newline >= 0 ? newline + 1 : read;
            }

            if (start < read)
            {
                var text = Encoding.UTF8.GetString(buffer, start, read - start);
                var lines = text.Split('\n');
                for (var i = lines.Length - 1; i >= 0; i--)
                    if (TryReadNonMetaTimestamp(lines[i]) is { } found)
                        return found;
            }

            if (offset == 0)
                return null;
            window = Math.Min(length, window * 4);
        }
    }

    private static (string Raw, DateTimeOffset At)? TryReadNonMetaTimestamp(string line)
    {
        if (line.Trim().Length == 0 || ParseLine(line) is not { } parsed || parsed.Role == "meta")
            return null;
        return parsed.Ts is { } raw && TryParseTime(raw) is { } at ? (raw, at) : null;
    }

    private readonly record struct ParsedLine(string? Ts, string? Role, string? Text, string? Title);

    private static ParsedLine? ParseLine(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            return new ParsedLine(
                StringOf(root, "ts"),
                StringOf(root, "role"),
                StringOf(root, "text"),
                StringOf(root, "title"));
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string? NonBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static string? StringOf(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            return null;
        try
        {
            return value.GetString();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static DateTimeOffset? TryParseTime(string? text) =>
        text is not null && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
