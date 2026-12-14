using TacitContext.Core.Formats;

namespace TacitContext.Core.Documents;

/// <summary>A list item of persona.md. <see cref="Text"/> holds the item without its marker or tags, with continuation lines.</summary>
internal sealed record PersonaRule(string Text, ApplyTags? Tags, int Line);

internal sealed record RuleSection(string Name, int Line, string Body, IReadOnlyList<PersonaRule> Rules);

internal sealed record RuleDomain(string Slug, int Line, string? Trigger, IReadOnlyList<RuleSection> Sections);

internal sealed record PersonaText(IReadOnlyList<RuleSection> Sections, IReadOnlyList<RuleDomain> Domains, IReadOnlyList<FormatIssue> Problems)
{
    public const string Must = "Must";
    public const string Defaults = "Defaults";
    public const string AboutMe = "About me";
    public const string Capabilities = "Capabilities";
    public static readonly IReadOnlyList<string> SectionNames = [Must, Defaults, AboutMe, Capabilities];

    private const string DomainPrefix = "Domain:";
    private const string TriggerPrefix = "Trigger:";

    public RuleSection? Section(string name) => Sections.FirstOrDefault(section => Same(section.Name, name));

    public RuleDomain? Domain(string slug) => Domains.FirstOrDefault(domain => domain.Slug == slug);

    public static PersonaText Parse(string text)
    {
        var lines = Markdown.Lines(text);
        var sections = new List<RuleSection>();
        var domains = new List<RuleDomain>();
        var problems = new List<FormatIssue>();

        var tops = Markdown.Sections(lines, 0, lines.Length, level: 2);
        var preamble = Enumerable.Range(0, tops.Count > 0 ? tops[0].Line : lines.Length)
            .FirstOrDefault(i => lines[i].Trim().Length > 0 && !lines[i].StartsWith("# ", StringComparison.Ordinal), -1);
        if (preamble >= 0)
            problems.Add(FormatIssue.AtLine(preamble + 1, "outside sections",
                "Text before the first \"## \" heading belongs to no section and is never used; move it into one."));

        foreach (var top in tops)
        {
            if (top.Name.StartsWith(DomainPrefix, StringComparison.OrdinalIgnoreCase))
            {
                domains.Add(ReadDomain(lines, top, problems));
                continue;
            }

            if (SectionNames.FirstOrDefault(name => Same(name, top.Name)) is not { } known)
            {
                problems.Add(FormatIssue.AtLine(top.Line + 1, "unknown section",
                    $"\"## {top.Name}\" is not a persona section; use {string.Join(", ", SectionNames)} or Domain: <slug>."));
                continue;
            }

            if (sections.Any(section => section.Name == known))
                problems.Add(FormatIssue.AtLine(top.Line + 1, "duplicate section", $"Section \"{known}\" appears more than once."));
            sections.Add(new RuleSection(known, top.Line, top.Body, Rules(lines, top.From, top.To, skip: null)));
        }

        return new PersonaText(sections, domains, problems);
    }

    private static RuleDomain ReadDomain(string[] lines, MarkdownSection top, List<FormatIssue> problems)
    {
        var slug = top.Name[DomainPrefix.Length..].Trim();
        if (!Markdown.IsSlug(slug))
            problems.Add(FormatIssue.AtLine(top.Line + 1, "domain name",
                $"Domain \"{slug}\" must use only a-z, 0-9 and '-', starting with a letter or digit."));

        var subs = Markdown.Sections(lines, top.From, top.To, level: 3);
        var preambleEnd = subs.Count > 0 ? subs[0].Line : top.To;
        int? triggerLine = null;
        string? trigger = null;
        var first = Enumerable.Range(top.From, preambleEnd - top.From).FirstOrDefault(i => lines[i].Trim().Length > 0, -1);
        if (first >= 0 && lines[first].StartsWith(TriggerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            triggerLine = first;
            trigger = lines[first][TriggerPrefix.Length..].Trim();
        }

        if (string.IsNullOrEmpty(trigger))
            problems.Add(FormatIssue.AtLine(top.Line + 1, "domain trigger", $"Domain \"{slug}\" needs a \"Trigger: <condition>\" line right under its heading."));

        var sections = new List<RuleSection>();
        var loose = Rules(lines, top.From, preambleEnd, triggerLine);
        if (loose.Count > 0)
            sections.Add(new RuleSection("", top.Line, Markdown.Join(lines, (triggerLine ?? top.Line) + 1, preambleEnd), loose));
        sections.AddRange(subs.Select(sub => new RuleSection(sub.Name, sub.Line, sub.Body, Rules(lines, sub.From, sub.To, skip: null))));
        return new RuleDomain(slug, top.Line, trigger, sections);
    }

    // A rule is a "- " item at the start of a line. Indented lines below it continue it, fenced code included, and keep
    // their indentation past the item's two columns so code survives; anything else ends it.
    private static List<PersonaRule> Rules(string[] lines, int from, int to, int? skip)
    {
        var rules = new List<PersonaRule>();
        var at = -1;
        var text = new List<string>();

        void End()
        {
            if (at >= 0)
            {
                var (tags, first) = ApplyTags.Split(text[0]);
                rules.Add(new PersonaRule(string.Join('\n', [first, .. text.Skip(1)]).TrimEnd('\n'), tags, at));
            }

            at = -1;
            text = [];
        }

        foreach (var (i, inCode) in Markdown.CodeFlags(lines, from, to))
        {
            var line = lines[i].TrimEnd();
            var indented = line.Length > 0 && char.IsWhiteSpace(line[0]);
            if (at >= 0 && (indented || (inCode && line.Length == 0)))
            {
                text.Add(line.StartsWith("  ", StringComparison.Ordinal) ? line[2..] : line.TrimStart());
            }
            else if (!inCode && i != skip && line.StartsWith("- ", StringComparison.Ordinal))
            {
                End();
                at = i;
                text.Add(line[2..].Trim());
            }
            else
            {
                End();
            }
        }

        End();
        return rules;
    }

    private static bool Same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
