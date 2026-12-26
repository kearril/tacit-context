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
/// Picket plus the local supplements in secret-rules.toml. A batch is joined into one scan with a blank line between
/// fields; each finding maps back to the field and exact match span in its source, and any finding without a literal
/// source match (for example a decoded match) masks the source lines it covers within the first field it starts in.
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
        var fieldStarts = new int[texts.Count];
        var fieldEnds = new int[texts.Count];
        var joined = new StringBuilder();
        for (var i = 0; i < texts.Count; i++)
        {
            // A blank line owns the boundary so a rule matching a leading newline cannot attribute the next field's
            // secret to the previous field.
            if (i > 0)
                joined.Append("\n\n");
            fieldStarts[i] = joined.Length;
            joined.Append(texts[i]);
            fieldEnds[i] = joined.Length;
        }

        var joinedText = joined.ToString();
        var lineStarts = new List<int> { 0 };
        for (var i = 0; i < joinedText.Length; i++)
        {
            if (joinedText[i] == '\n' && i + 1 < joinedText.Length)
                lineStarts.Add(i + 1);
        }

        var lineFields = new int[lineStarts.Count];
        var fieldFirstLine = new int[texts.Count];
        Array.Fill(fieldFirstLine, -1);
        var nextField = 0;
        for (var line = 0; line < lineStarts.Count; line++)
        {
            var offset = lineStarts[line];
            while (nextField < texts.Count && offset >= fieldEnds[nextField])
                nextField++;
            var field = nextField < texts.Count && offset >= fieldStarts[nextField] ? nextField : -1;
            lineFields[line] = field;
            if (field >= 0 && fieldFirstLine[field] < 0)
                fieldFirstLine[field] = line;
        }

        var findings = SecretScanner.Scan(new ScanRequest(
            Encoding.UTF8.GetBytes(joinedText),
            "capture.jsonl",
            compiled,
            ignoreGitleaksAllow: true,
            cancellationToken: cancellationToken)
        {
            PositionKind = FindingPositionKind.UnicodeCodePointsExclusive,
        });
        if (findings.Count == 0)
            return new RedactionResult([.. texts], new int[texts.Count]);

        var edits = new List<Edit>?[texts.Count];
        var linesByField = new FieldLines?[texts.Count];
        foreach (var finding in findings)
        {
            if (lineStarts.Count == 0)
                continue;

            var decoded = finding.Tags.Any(tag => tag.StartsWith("decoded:", StringComparison.Ordinal));
            if (!decoded
                && finding.StartLine >= 1 && finding.StartLine <= lineStarts.Count
                && finding.Match.Length > 0
                && TryLocateMatch(joinedText, lineStarts[finding.StartLine - 1], finding, out var matchStart))
            {
                var secretIndex = finding.Secret.Length > 0
                    ? finding.Match.LastIndexOf(finding.Secret, StringComparison.Ordinal)
                    : -1;
                if (secretIndex >= 0)
                {
                    var sourceStart = matchStart + secretIndex;
                    var sourceEnd = sourceStart + finding.Secret.Length;
                    var field = FindField(fieldStarts, fieldEnds, sourceStart);
                    if (field < 0)
                    {
                        // The match started on a separator newline; assign the secret to the first field it overlaps.
                        for (var candidate = 0; candidate < texts.Count; candidate++)
                        {
                            if (fieldStarts[candidate] < sourceEnd && fieldEnds[candidate] > sourceStart)
                            {
                                field = candidate;
                                break;
                            }
                        }
                    }
                    if (field >= 0)
                    {
                        var start = Math.Max(sourceStart, fieldStarts[field]);
                        var end = Math.Min(sourceEnd, fieldEnds[field]);
                        AddEdit(edits, field, start - fieldStarts[field], end - start);
                        continue;
                    }
                }
            }

            MaskSourceLines(finding, decoded, texts, lineStarts.Count, lineFields, fieldFirstLine, edits, linesByField);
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

    private static bool TryLocateMatch(string joined, int lineStart, Finding finding, out int matchStart)
    {
        var column = Math.Max(0, finding.StartColumn - 1);
        var index = lineStart;
        while (column > 0 && index < joined.Length && joined[index] != '\n')
        {
            index += char.IsHighSurrogate(joined[index]) && index + 1 < joined.Length && char.IsLowSurrogate(joined[index + 1]) ? 2 : 1;
            column--;
        }
        if (Matches(joined, index, finding.Match))
        {
            matchStart = index;
            return true;
        }
        // Picket can report the start of a match at the leading separator newline while Match begins after it.
        while (index < joined.Length && char.IsWhiteSpace(joined[index]))
        {
            index++;
            if (Matches(joined, index, finding.Match))
            {
                matchStart = index;
                return true;
            }
        }
        matchStart = index;
        return false;
    }

    private static bool Matches(string joined, int index, string match) =>
        index + match.Length <= joined.Length && string.CompareOrdinal(joined, index, match, 0, match.Length) == 0;

    private static int FindField(int[] fieldStarts, int[] fieldEnds, int offset)
    {
        for (var field = 0; field < fieldStarts.Length; field++)
            if (offset >= fieldStarts[field] && offset < fieldEnds[field])
                return field;
        return -1;
    }

    private static void MaskSourceLines(
        Finding finding,
        bool decoded,
        IReadOnlyList<string> texts,
        int lineCount,
        int[] lineFields,
        int[] fieldFirstLine,
        List<Edit>?[] edits,
        FieldLines?[] linesByField)
    {
        var startLine = Math.Clamp(finding.StartLine - 1, 0, lineCount - 1);
        var endLine = Math.Clamp(finding.EndLine - 1, startLine, lineCount - 1);
        if (!decoded)
        {
            // Picket reports EndLine/EndColumn as the match start when a multi-line match reaches EOF, so derive the
            // extra lines from the matched text as well.
            var matchedLines = CountLineBreaks(finding.Match);
            endLine = Math.Clamp(Math.Max(endLine, startLine + matchedLines), startLine, lineCount - 1);
        }

        var firstOwned = startLine;
        while (firstOwned <= endLine && lineFields[firstOwned] < 0)
            firstOwned++;
        if (firstOwned > endLine)
            return;

        var field = lineFields[firstOwned];
        var fieldLines = linesByField[field] ??= FieldLines.Parse(texts[field]);
        for (var line = firstOwned; line <= endLine; line++)
        {
            if (lineFields[line] != field)
                continue;
            var local = line - fieldFirstLine[field];
            if (local >= 0 && local < fieldLines.Starts.Length && fieldLines.Lengths[local] > 0)
                AddEdit(edits, field, fieldLines.Starts[local], fieldLines.Lengths[local]);
        }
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
