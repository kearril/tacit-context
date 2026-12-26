using System.Text.RegularExpressions;

namespace TacitContext.Core.Transcripts;

/// <summary>Path and display-title formatting helpers for raw/*.jsonl transcripts.</summary>
internal static partial class TranscriptFiles
{
    public const int TitleLength = 160;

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

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
