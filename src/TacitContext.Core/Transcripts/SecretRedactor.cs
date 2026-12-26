using System.Text;
using Picket.Compat;
using Picket.Engine;
using Picket.Rules;

namespace TacitContext.Core.Transcripts;

internal sealed record RedactionResult(IReadOnlyList<string> Texts, IReadOnlyList<int> Counts)
{
    public int Total => Counts.Sum();
}

/// <summary>
/// Masks credentials before a transcript reaches the raw repository, using the embedded Gitleaks rules loaded through
/// Picket plus the local supplements in secret-rules.toml. A batch is joined into one scan; findings map back by line,
/// and any finding whose secret cannot be located verbatim (for example a decoded match) masks its whole source line.
/// </summary>
internal sealed class SecretRedactor
{
    public const string Mask = "[REDACTED]";
    private const string RulesResource = "TacitContext.Core.Transcripts.secret-rules.toml";
    private static readonly Lazy<CompiledRuleSet> s_defaultRules = new(LoadEmbeddedRules, LazyThreadSafetyMode.ExecutionAndPublication);

    public static SecretRedactor Default { get; } = new();

    private readonly Lazy<CompiledRuleSet> _rules;

    public SecretRedactor() => _rules = s_defaultRules;

    internal SecretRedactor(string rulesToml, string sourceName = "test-rules.toml")
    {
        ArgumentNullException.ThrowIfNull(rulesToml);
        _rules = new(() => Compile(GitleaksConfigLoader.FromToml(rulesToml, sourceName)));
    }

    public RedactionResult Redact(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(texts);
        if (texts.Count == 0)
            return new RedactionResult([], []);

        var compiled = _rules.Value;
        var fieldStartLine = new int[texts.Count];
        var fieldLineCount = new int[texts.Count];
        var lineFields = new List<int>();
        var joined = new StringBuilder();
        for (var i = 0; i < texts.Count; i++)
        {
            var text = texts[i];
            fieldStartLine[i] = lineFields.Count;
            fieldLineCount[i] = CountLineBreaks(text) + 1;
            for (var line = 0; line < fieldLineCount[i]; line++)
                lineFields.Add(i);
            joined.Append(text);
            if (i < texts.Count - 1)
                joined.Append('\n');
        }

        var findings = SecretScanner.Scan(new ScanRequest(
            Encoding.UTF8.GetBytes(joined.ToString()),
            "capture.jsonl",
            compiled,
            ignoreGitleaksAllow: true,
            cancellationToken: cancellationToken));
        if (findings.Count == 0)
            return new RedactionResult([.. texts], new int[texts.Count]);

        var edits = new List<Edit>?[texts.Count];
        var linesByField = new FieldLines?[texts.Count];
        foreach (var finding in findings)
        {
            if (lineFields.Count == 0)
                continue;
            var startLine = Math.Clamp(finding.StartLine - 1, 0, lineFields.Count - 1);
            // Picket reports EndLine/EndColumn as the match start when a multi-line match reaches EOF, so derive the
            // extra lines from the matched text as well.
            var matchedLines = Math.Max(CountLineBreaks(finding.Match), CountLineBreaks(finding.Secret));
            var endLine = Math.Clamp(Math.Max(finding.EndLine - 1, startLine + matchedLines), startLine, lineFields.Count - 1);
            for (var field = lineFields[startLine]; field <= lineFields[endLine]; field++)
            {
                var globalStart = fieldStartLine[field];
                var globalEnd = globalStart + fieldLineCount[field] - 1;
                var fieldLines = linesByField[field] ??= FieldLines.Parse(texts[field]);
                var localStart = Math.Clamp(Math.Max(startLine, globalStart) - globalStart, 0, fieldLines.Starts.Length - 1);
                var localEnd = Math.Clamp(Math.Min(endLine, globalEnd) - globalStart, localStart, fieldLines.Starts.Length - 1);
                var rangeStart = fieldLines.Starts[localStart];
                var rangeLength = fieldLines.Starts[localEnd] + fieldLines.Lengths[localEnd] - rangeStart;
                var secret = finding.Secret;
                var found = false;
                var decoded = finding.Tags.Any(tag => tag.StartsWith("decoded:", StringComparison.Ordinal));
                if (!decoded && secret.Length > 0 && rangeLength >= secret.Length)
                {
                    var range = texts[field].Substring(rangeStart, rangeLength);
                    var index = 0;
                    while (index <= range.Length - secret.Length
                        && (index = range.IndexOf(secret, index, StringComparison.Ordinal)) >= 0)
                    {
                        AddEdit(edits, field, rangeStart + index, secret.Length);
                        found = true;
                        index += secret.Length;
                    }
                }
                if (!found)
                    for (var line = localStart; line <= localEnd; line++)
                        if (fieldLines.Lengths[line] > 0)
                            AddEdit(edits, field, fieldLines.Starts[line], fieldLines.Lengths[line]);
            }
        }

        var result = new string[texts.Count];
        var counts = new int[texts.Count];
        for (var field = 0; field < texts.Count; field++)
        {
            var fieldEdits = edits[field];
            if (fieldEdits is not { Count: > 0 })
            {
                result[field] = texts[field];
                continue;
            }
            var spans = Merge(fieldEdits);
            var text = new StringBuilder(texts[field]);
            for (var i = spans.Count - 1; i >= 0; i--)
            {
                var (start, end) = spans[i];
                text.Remove(start, end - start).Insert(start, Mask);
            }
            result[field] = text.ToString();
            counts[field] = spans.Count;
        }
        return new RedactionResult(result, counts);
    }

    private static CompiledRuleSet LoadEmbeddedRules()
    {
        using var stream = typeof(SecretRedactor).Assembly.GetManifestResourceStream(RulesResource)
            ?? throw new InvalidOperationException($"Missing embedded redaction rules {RulesResource}.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return Compile(GitleaksConfigLoader.FromToml(reader.ReadToEnd(), "secret-rules.toml"));
    }

    private static CompiledRuleSet Compile(RuleSet rules) => CompiledRuleSet.Compile(rules);

    private static void AddEdit(List<Edit>?[] edits, int field, int start, int length)
    {
        if (length <= 0)
            return;
        (edits[field] ??= new List<Edit>()).Add(new Edit(start, length));
    }

    private static List<(int Start, int End)> Merge(List<Edit> edits)
    {
        edits.Sort((left, right) => left.Start != right.Start
            ? left.Start.CompareTo(right.Start)
            : right.Length.CompareTo(left.Length));
        var merged = new List<(int Start, int End)>();
        foreach (var edit in edits)
        {
            var end = edit.Start + edit.Length;
            if (merged.Count > 0 && edit.Start < merged[^1].End)
            {
                if (end > merged[^1].End)
                    merged[^1] = (merged[^1].Start, end);
            }
            else
            {
                merged.Add((edit.Start, end));
            }
        }
        return merged;
    }

    private static int CountLineBreaks(string text)
    {
        var lines = 0;
        foreach (var ch in text)
            if (ch == '\n')
                lines++;
        return lines;
    }

    private sealed record Edit(int Start, int Length);

    private sealed record FieldLines(int[] Starts, int[] Lengths)
    {
        public static FieldLines Parse(string text)
        {
            var starts = new List<int>();
            var lengths = new List<int>();
            var lineStart = 0;
            while (true)
            {
                var newline = text.IndexOf('\n', lineStart);
                var contentEnd = newline < 0 ? text.Length : newline;
                var length = contentEnd - lineStart;
                if (newline >= 0 && length > 0 && text[contentEnd - 1] == '\r')
                    length--;
                starts.Add(lineStart);
                lengths.Add(length);
                if (newline < 0)
                    break;
                lineStart = newline + 1;
            }
            return new FieldLines([.. starts], [.. lengths]);
        }
    }
}
