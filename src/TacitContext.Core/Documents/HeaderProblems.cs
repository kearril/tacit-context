using TacitContext.Core.Formats;

namespace TacitContext.Core.Documents;

internal static class HeaderProblems
{
    public static List<FormatIssue> Of(FrontMatter header, IReadOnlyList<string> allowed)
    {
        if (header.Root is null)
            return [Issue("yaml header", "The YAML header between the --- lines is missing or cannot be parsed.")];
        return header.Keys.Where(key => !allowed.Contains(key))
            .Select(key => Issue("unknown key", $"\"{key}\" is not a header key; allowed: {string.Join(", ", allowed)}."))
            .ToList();
    }

    public static FormatIssue Issue(string kind, string description) => new("YAML header", kind, description);
}
