using System.Text.RegularExpressions;

namespace TacitContext.Core.Documents;

/// <summary>
/// The leading <c>{expr}</c> of a persona rule: commas join AND clauses, a bar joins OR options in a clause.
/// A rule applies when every clause names the current machine or client.
/// </summary>
internal sealed partial record ApplyTags(IReadOnlyList<IReadOnlyList<string>> Clauses)
{
    public static (ApplyTags? Tags, string Text) Split(string text)
    {
        var match = Prefix().Match(text);
        if (!match.Success)
            return (null, text);
        var clauses = match.Groups[1].Value.ToLowerInvariant().Split(',')
            .Select(clause => (IReadOnlyList<string>)clause.Split('|'))
            .ToList();
        return (new ApplyTags(clauses), text[match.Length..]);
    }

    public bool Matches(string machine, string client) =>
        Clauses.All(clause => clause.Any(tag => tag.Equals(machine, StringComparison.OrdinalIgnoreCase) || tag.Equals(client, StringComparison.OrdinalIgnoreCase)));

    public override string ToString() => "{" + string.Join(',', Clauses.Select(clause => string.Join('|', clause))) + "}";

    // No spaces inside the braces, so JSON or template text such as {"foo": "bar"} stays part of the rule.
    [GeneratedRegex(@"^\{([a-z0-9-]+(?:[,|][a-z0-9-]+)*)\}\s+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Prefix();
}
