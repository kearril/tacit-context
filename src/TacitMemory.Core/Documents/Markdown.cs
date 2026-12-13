using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace TacitMemory.Core.Documents;

/// <summary>A heading and its body. <see cref="Line"/> is the 0-based line of the heading.</summary>
internal sealed record MarkdownSection(string Name, int Line, int From, int To, string Body);

/// <summary>The YAML header of a page or workstream. <see cref="Root"/> is null when the header is missing or broken.</summary>
internal sealed record FrontMatter(YamlMappingNode? Root, int BodyStart)
{
    public IEnumerable<string> Keys => Root?.Children.Keys.OfType<YamlScalarNode>().Select(key => key.Value ?? "") ?? [];

    public YamlNode? Node(string key) =>
        Root is not null && Root.Children.TryGetValue(new YamlScalarNode(key), out var node) ? node : null;

    public string? Scalar(string key) => (Node(key) as YamlScalarNode)?.Value;

    public IReadOnlyList<string> List(string key) => Node(key) switch
    {
        YamlSequenceNode sequence => sequence.Children.OfType<YamlScalarNode>()
            .Select(item => item.Value?.Trim() ?? "").Where(item => item.Length > 0).ToList(),
        YamlScalarNode { Value: { Length: > 0 } single } => [single.Trim()],
        _ => [],
    };
}

internal static partial class Markdown
{
    public static string[] Lines(string text) => text.TrimStart('\uFEFF').ReplaceLineEndings("\n").Split('\n');

    /// <summary>True text line count of <see cref="Lines"/> without counting the empty element after a trailing LF.</summary>
    public static int LineCount(IReadOnlyList<string> lines) =>
        lines.Count > 0 && lines[^1].Length == 0 ? lines.Count - 1 : lines.Count;

    public static FrontMatter ReadFrontMatter(IReadOnlyList<string> lines)
    {
        if (lines.Count == 0 || lines[0].TrimEnd() != "---")
            return new FrontMatter(null, 0);
        var close = -1;
        for (var i = 1; i < lines.Count && close < 0; i++)
            if (lines[i].TrimEnd() is "---" or "...")
                close = i;
        if (close < 0)
            return new FrontMatter(null, 0);

        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(string.Join('\n', lines.Skip(1).Take(close - 1))));
            var root = stream.Documents.Count == 1 ? stream.Documents[0].RootNode as YamlMappingNode : null;
            return new FrontMatter(root, close + 1);
        }
        catch (Exception exception) when (exception is YamlException or InvalidOperationException)
        {
            // The scanner reports some broken flow sequences as InvalidOperationException rather than YamlException.
            return new FrontMatter(null, close + 1);
        }
    }

    public static IEnumerable<int> OutsideFences(IReadOnlyList<string> lines, int from, int to) =>
        CodeFlags(lines, from, to).Where(line => !line.InCode).Select(line => line.Index);

    /// <summary>Each line with whether it belongs to fenced code; the fence lines themselves count as code.</summary>
    public static IEnumerable<(int Index, bool InCode)> CodeFlags(IReadOnlyList<string> lines, int from, int to)
    {
        string? fence = null;
        for (var i = from; i < to; i++)
        {
            var match = FenceLine().Match(lines[i]);
            if (!match.Success)
            {
                yield return (i, fence is not null);
                continue;
            }

            var marker = match.Groups[1].Value;
            if (fence is null)
                fence = marker;
            else if (marker[0] == fence[0] && marker.Length >= fence.Length)
                fence = null;
            yield return (i, true);
        }
    }

    /// <summary>Splits lines <paramref name="from"/>..<paramref name="to"/> at headings of the given level, skipping fenced code.</summary>
    public static List<MarkdownSection> Sections(IReadOnlyList<string> lines, int from, int to, int level)
    {
        var prefix = new string('#', level) + " ";
        var headings = OutsideFences(lines, from, to).Where(i => lines[i].StartsWith(prefix, StringComparison.Ordinal)).ToList();
        var sections = new List<MarkdownSection>();
        for (var k = 0; k < headings.Count; k++)
        {
            var line = headings[k];
            var end = k + 1 < headings.Count ? headings[k + 1] : to;
            sections.Add(new MarkdownSection(lines[line][prefix.Length..].Trim(), line, line + 1, end, Join(lines, line + 1, end)));
        }

        return sections;
    }

    public static string Join(IReadOnlyList<string> lines, int from, int to) =>
        string.Join('\n', lines.Skip(from).Take(to - from).Select(line => line.TrimEnd())).Trim('\n');

    /// <summary>Targets of <c>[[slug]]</c> and <c>[[slug|label]]</c>, in order of first use, outside code.</summary>
    public static IReadOnlyList<string> WikilinkTargets(IReadOnlyList<string> lines, int from, int to) =>
        OutsideFences(lines, from, to)
            .SelectMany(i => Wikilink().Matches(InlineCode().Replace(lines[i], "")))
            .Select(match => match.Groups[1].Value.Trim())
            .Where(target => target.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    public static bool IsSlug(string text) => Slug().IsMatch(text);

    [GeneratedRegex(@"^ {0,3}(`{3,}|~{3,})")]
    private static partial Regex FenceLine();

    [GeneratedRegex(@"(`+).+?\1")]
    private static partial Regex InlineCode();

    [GeneratedRegex(@"\[\[([^\[\]|]+)(?:\|[^\[\]]*)?\]\]")]
    private static partial Regex Wikilink();

    [GeneratedRegex("^[a-z0-9][a-z0-9-]*$")]
    private static partial Regex Slug();
}
