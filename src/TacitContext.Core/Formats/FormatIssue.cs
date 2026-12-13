namespace TacitContext.Core.Formats;

internal sealed record FormatIssue(string Location, string Kind, string Description, int? Line = null)
{
    public static FormatIssue AtLine(int line, string kind, string description) =>
        new($"line {line}", kind, description, line);
}
