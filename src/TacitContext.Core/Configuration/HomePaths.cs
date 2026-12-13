namespace TacitContext.Core.Configuration;

internal static class HomePaths
{
    public static string Expand(string path, string userHome) =>
        Path.GetFullPath(ExpandHomePrefix(path, userHome));

    /// <summary>Expands only a leading "~", "~/" or "~\" segment; leaves non-tilde values (such as command names or flags) untouched.</summary>
    public static string ExpandHomePrefix(string value, string userHome) =>
        value == "~" ? userHome
        : value.StartsWith("~/", StringComparison.Ordinal) || value.StartsWith("~\\", StringComparison.Ordinal) ? Path.Combine(userHome, value[2..])
        : value;
}
