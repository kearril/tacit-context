using System.Text.RegularExpressions;

namespace TacitContext.Core.Configuration;

internal static partial class MachineName
{
    public const int MaxLength = 32;

    public const string Fallback = "machine";

    public static bool IsValid(string value) => Valid().IsMatch(value);

    public static string FromHost(string? hostName)
    {
        var head = (hostName ?? "").Trim();
        var dot = head.IndexOf('.');
        if (dot >= 0)
            head = head[..dot];
        var cleaned = NonName().Replace(head.ToLowerInvariant(), "-");
        var collapsed = Hyphens().Replace(cleaned, "-").Trim('-');
        if (collapsed.Length > MaxLength)
            collapsed = collapsed[..MaxLength].TrimEnd('-');
        return collapsed.Length == 0 ? Fallback : collapsed;
    }

    [GeneratedRegex(@"\A[a-z0-9-]{1,32}\z")]
    private static partial Regex Valid();

    [GeneratedRegex(@"[^a-z0-9-]+")]
    private static partial Regex NonName();

    [GeneratedRegex(@"-{2,}")]
    private static partial Regex Hyphens();
}
