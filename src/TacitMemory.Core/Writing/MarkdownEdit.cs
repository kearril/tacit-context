using System.Text.Json;
using System.Text.RegularExpressions;
using TacitMemory.Core.Documents;

namespace TacitMemory.Core.Writing;

/// <summary>Text changes shared by the page and workstream writers. Every file is written with LF line ends.</summary>
internal static partial class MarkdownEdit
{
    public static string Join(IEnumerable<string> lines) => string.Join('\n', lines).TrimEnd('\n') + "\n";

    /// <summary>The body lines of text, after its YAML header.</summary>
    public static List<string> Body(string text)
    {
        var lines = Markdown.Lines(text);
        return lines.Skip(Markdown.ReadFrontMatter(lines).BodyStart).ToList();
    }

    /// <summary>Replaces the body of the first "## name" section, or appends the section when there is none.</summary>
    public static List<string> SetSection(List<string> body, string name, string content)
    {
        var lines = body.ToList();
        var section = Markdown.Sections(lines, 0, lines.Count, level: 2)
            .FirstOrDefault(found => string.Equals(found.Name, name, StringComparison.OrdinalIgnoreCase));
        List<string> replacement = string.IsNullOrWhiteSpace(content) ? [] : Lines(content);
        if (section is null)
        {
            TrimEnd(lines);
            if (lines.Count > 0)
                lines.Add("");
            lines.Add("## " + name);
            lines.AddRange(replacement);
            return lines;
        }

        var end = section.To;
        // The blank line before the next section stays where it is.
        while (end > section.From && lines[end - 1].Trim().Length == 0)
            end--;
        lines.RemoveRange(section.From, end - section.From);
        lines.InsertRange(section.From, replacement);
        return lines;
    }

    public static List<string> Lines(string content) => content.ReplaceLineEndings("\n").Trim('\n').Split('\n').Select(line => line.TrimEnd()).ToList();

    public static void TrimEnd(List<string> lines)
    {
        while (lines.Count > 0 && lines[^1].Trim().Length == 0)
            lines.RemoveAt(lines.Count - 1);
    }

    /// <summary>A YAML scalar, double-quoted (JSON is valid YAML) unless it reads back unchanged as a plain one.</summary>
    public static string Scalar(string value) =>
        PlainScalar().IsMatch(value)
            ? value
            : JsonSerializer.Serialize(value, JsonOptions.For<string>());

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        TypeInfoResolver = CoreJson.Default,
    };

    [GeneratedRegex(@"^(?![-?:,\[\]{}#&*!|>'""%@`\s])(?!.*(: |\s#|:$))(?!(?i:true|false|yes|no|on|off|null|~)$)[^""'\r\n\t]*(?<!\s)$")]
    private static partial Regex PlainScalar();
}
