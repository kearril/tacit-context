using System.Globalization;
using System.Text;

namespace TacitContext.Core.Index;

/// <summary>One normalized clause of a lexical `raw find` query.</summary>
internal sealed record FindClause(
    string FtsExpression,
    bool NeedsParensInOr,
    bool IsSinglePhrase,
    bool IsTrailingPrefix,
    IReadOnlyList<string> BodyTerms,
    IReadOnlyList<string> ExcerptTerms);

/// <summary>Parsed `raw find` lexical query driving FTS5 matching, body-hit ranking and excerpt selection.</summary>
internal sealed record FindQuery(
    string FtsMatch,
    IReadOnlyList<FindClause> Clauses);

// FTS5 unicode61 treats a CJK run as one token; split into overlapping bigrams plus trailing char so single-char prefix queries match.
internal static class IndexText
{
    public static string ForIndex(string text)
    {
        var output = new StringBuilder(text.Length * 3);
        foreach (var (run, isCjk) in Runs(text))
        {
            output.Append(' ').Append(isCjk ? string.Join(' ', Bigrams(run)) : run).Append(' ');
            if (isCjk && run.Length > 1)
                output.Append(run[^1]).Append(' ');
        }

        return output.ToString();
    }

    public static string? ForQuery(string query)
    {
        var terms = new List<string>();
        foreach (var (run, isCjk) in Runs(query))
        {
            if (isCjk)
                terms.AddRange(run.Length > 1 ? Bigrams(run).Select(Phrase) : [Phrase(run) + "*"]);
            else
                terms.AddRange(run.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(word => word.Any(char.IsLetterOrDigit)).Select(Phrase));
        }

        return terms.Count == 0 ? null : string.Join(" OR ", terms.Distinct(StringComparer.Ordinal));
    }

    /// <summary>
    /// Parses a `raw find` query into an FTS5 MATCH expression plus normalized body/excerpt terms.
    /// Closed double-quoted segments become adjacent phrase clauses; remaining whitespace-separated segments default to
    /// AND (or OR with <paramref name="matchAny"/>). Returns null when no indexable tokens exist.
    /// </summary>
    public static FindQuery? ForFind(string query, bool matchAny = false)
    {
        var cleaned = SanitizeControls(query);
        var clauses = new List<FindClause>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (segment, quoted) in SplitFindSegments(cleaned))
        {
            var clause = quoted ? BuildQuotedClause(segment) : BuildUnquotedClause(segment);
            if (clause is null)
                continue;
            if (seen.Add(clause.FtsExpression))
                clauses.Add(clause);
        }

        if (clauses.Count == 0)
            return null;

        var fts = matchAny
            ? string.Join(" OR ", clauses.Select(clause => clause.NeedsParensInOr ? $"({clause.FtsExpression})" : clause.FtsExpression))
            : string.Join(" AND ", clauses.Select(clause => clause.FtsExpression));

        return new FindQuery(fts, clauses);
    }

    private static string SanitizeControls(string text)
    {
        var hasControl = false;
        foreach (var c in text)
        {
            if (char.IsControl(c))
            {
                hasControl = true;
                break;
            }
        }
        if (!hasControl)
            return text;

        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
            builder.Append(char.IsControl(c) ? ' ' : c);
        return builder.ToString();
    }

    private static IEnumerable<(string Segment, bool Quoted)> SplitFindSegments(string text)
    {
        var i = 0;
        var length = text.Length;
        while (i < length)
        {
            while (i < length && char.IsWhiteSpace(text[i]))
                i++;
            if (i >= length)
                break;

            if (text[i] == '"')
            {
                var close = text.IndexOf('"', i + 1);
                if (close > i)
                {
                    var inner = text[(i + 1)..close];
                    if (!string.IsNullOrWhiteSpace(inner))
                        yield return (inner, true);
                    i = close + 1;
                    continue;
                }

                // Unmatched quote: treat as a separator and keep scanning.
                i++;
                continue;
            }

            var start = i;
            while (i < length && !char.IsWhiteSpace(text[i]))
                i++;
            yield return (text[start..i], false);
        }
    }

    private static FindClause? BuildQuotedClause(string segment)
    {
        var phraseTokens = new List<string>();
        var bodyTerms = new List<string>();
        var excerptTerms = new List<string>();
        var subwordExcerpts = new List<string>();

        var trimmed = CollapseWhitespace(segment);
        if (trimmed.Length > 0)
            excerptTerms.Add(trimmed);

        // Mirror ForIndex token emission: a CJK run of length > 1 emits its bigrams plus trailing single char.
        // Only emit that trailing char when another token follows so end-of-phrase CJK runs still match inside longer words.
        string? pendingCjkTail = null;
        var trailingSingleCjk = false;

        foreach (var (run, isCjk) in Runs(segment))
        {
            if (isCjk)
            {
                if (pendingCjkTail is not null)
                {
                    phraseTokens.Add(pendingCjkTail);
                    pendingCjkTail = null;
                }

                AddDistinctIgnoreCase(bodyTerms, run);
                AddDistinctIgnoreCase(excerptTerms, run);
                if (run.Length == 1)
                {
                    phraseTokens.Add(run);
                    trailingSingleCjk = true;
                }
                else
                {
                    foreach (var bigram in Bigrams(run))
                    {
                        phraseTokens.Add(bigram);
                        AddDistinctIgnoreCase(subwordExcerpts, bigram);
                    }
                    pendingCjkTail = run[^1].ToString();
                    trailingSingleCjk = false;
                }
            }
            else
            {
                var tokens = ExtractUnicode61Tokens(run);
                if (tokens.Count == 0)
                    continue;
                if (pendingCjkTail is not null)
                {
                    phraseTokens.Add(pendingCjkTail);
                    pendingCjkTail = null;
                }

                foreach (var token in tokens)
                {
                    phraseTokens.Add(token);
                    AddDistinctIgnoreCase(bodyTerms, token.ToLowerInvariant());
                    AddDistinctIgnoreCase(subwordExcerpts, token);
                }
                trailingSingleCjk = false;
            }
        }

        if (phraseTokens.Count == 0)
            return null;

        // Longer subwords must precede 1-char subwords (e.g. "record" before "a") so excerpt lookup does not latch onto noise.
        foreach (var sub in subwordExcerpts.OrderByDescending(term => term.Length))
            AddDistinctIgnoreCase(excerptTerms, sub);

        var expression = Phrase(string.Join(' ', phraseTokens)) + (trailingSingleCjk ? "*" : "");
        return new FindClause(
            expression,
            NeedsParensInOr: false,
            IsSinglePhrase: true,
            IsTrailingPrefix: trailingSingleCjk,
            bodyTerms,
            excerptTerms);
    }

    private static FindClause? BuildUnquotedClause(string segment)
    {
        var parts = new List<string>();
        var bodyTerms = new List<string>();
        var excerptTerms = new List<string>();
        var subwordExcerpts = new List<string>();

        var trimmed = segment.Trim();
        var runs = Runs(trimmed);
        if (runs.Count > 1 && trimmed.Length > 0)
            AddDistinctIgnoreCase(excerptTerms, trimmed);

        var lastPartIsPrefix = false;
        foreach (var (run, isCjk) in runs)
        {
            if (isCjk)
            {
                AddDistinctIgnoreCase(bodyTerms, run);
                AddDistinctIgnoreCase(excerptTerms, run);
                if (run.Length == 1)
                {
                    parts.Add(Phrase(run) + "*");
                    lastPartIsPrefix = true;
                }
                else
                {
                    var bigrams = Bigrams(run).ToList();
                    parts.Add(Phrase(string.Join(' ', bigrams)));
                    lastPartIsPrefix = false;
                    if (run.Length > 2)
                        foreach (var bigram in bigrams)
                            AddDistinctIgnoreCase(subwordExcerpts, bigram);
                }
            }
            else
            {
                var tokens = ExtractUnicode61Tokens(run);
                if (tokens.Count == 0)
                    continue;
                var isPrefixWildcard = IsTrailingAsciiPrefixWildcard(run, tokens);
                parts.Add(Phrase(string.Join(' ', tokens)) + (isPrefixWildcard ? "*" : ""));
                lastPartIsPrefix = isPrefixWildcard;
                var cleanRun = isPrefixWildcard ? run[..^1].Trim() : run.Trim();
                if (cleanRun.Length > 0 && cleanRun.IndexOf('"') < 0)
                    AddDistinctIgnoreCase(excerptTerms, cleanRun);
                foreach (var token in tokens)
                {
                    AddDistinctIgnoreCase(bodyTerms, token.ToLowerInvariant());
                    AddDistinctIgnoreCase(subwordExcerpts, token);
                }
            }
        }

        if (parts.Count == 0)
            return null;

        foreach (var sub in subwordExcerpts.OrderByDescending(term => term.Length))
            AddDistinctIgnoreCase(excerptTerms, sub);

        return new FindClause(
            string.Join(" AND ", parts),
            NeedsParensInOr: parts.Count > 1,
            IsSinglePhrase: parts.Count == 1,
            IsTrailingPrefix: lastPartIsPrefix,
            bodyTerms,
            excerptTerms);
    }

    // Allows safe trailing FTS5 prefix wildcards (e.g. `migrat*`) only for unquoted ASCII alphanumeric prefixes of length >= 2.
    private static bool IsTrailingAsciiPrefixWildcard(string run, List<string> tokens)
    {
        if (tokens.Count == 0 || !run.EndsWith('*') || run.Length < 3)
            return false;
        var last = tokens[^1];
        if (last.Length < 2 || !run.AsSpan(0, run.Length - 1).EndsWith(last, StringComparison.Ordinal))
            return false;
        foreach (var c in last)
        {
            if (!char.IsAsciiLetterOrDigit(c))
                return false;
        }
        return true;
    }

    /// <summary>
    /// Extracts contiguous runs of SQLite FTS5 unicode61 token characters from a non-CJK slice, skipping characters
    /// such as ModifierLetter (`Lm`, e.g. `々`) that .NET marks as letters but unicode61 treats as separators.
    /// </summary>
    internal static List<string> ExtractUnicode61Tokens(string text)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if (IsUnicode61TokenRune(rune))
            {
                current.Append(rune);
            }
            else if (current.Length > 0 && Rune.GetUnicodeCategory(rune) == UnicodeCategory.NonSpacingMark)
            {
                // Combining diacritics attach to the preceding letter in unicode61 rather than splitting the token.
                current.Append(rune);
            }
            else if (current.Length > 0)
            {
                tokens.Add(current.ToString());
                current.Clear();
            }
        }

        if (current.Length > 0)
            tokens.Add(current.ToString());
        return tokens;
    }

    private static bool IsUnicode61TokenRune(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is
            UnicodeCategory.UppercaseLetter
            or UnicodeCategory.LowercaseLetter
            or UnicodeCategory.TitlecaseLetter
            or UnicodeCategory.OtherLetter
            or UnicodeCategory.DecimalDigitNumber
            or UnicodeCategory.LetterNumber
            or UnicodeCategory.OtherNumber
            or UnicodeCategory.PrivateUse;

    internal static string CollapseWhitespace(string text)
    {
        var builder = new StringBuilder(text.Length);
        var inSpace = true;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                if (!inSpace)
                {
                    builder.Append(' ');
                    inSpace = true;
                }
            }
            else
            {
                builder.Append(c);
                inSpace = false;
            }
        }

        if (builder.Length > 0 && builder[^1] == ' ')
            builder.Length--;
        return builder.ToString();
    }

    private static void AddDistinctIgnoreCase(List<string> list, string value)
    {
        if (value.Length == 0)
            return;
        foreach (var existing in list)
            if (string.Equals(existing, value, StringComparison.OrdinalIgnoreCase))
                return;
        list.Add(value);
    }

    private static string Phrase(string term) => $"\"{term.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    private static IEnumerable<string> Bigrams(string run)
    {
        if (run.Length == 1)
        {
            yield return run;
            yield break;
        }

        for (var i = 0; i + 1 < run.Length; i++)
            yield return run.Substring(i, 2);
    }

    private static List<(string Text, bool IsCjk)> Runs(string text)
    {
        var runs = new List<(string, bool)>();
        var current = new StringBuilder();
        var currentIsCjk = false;
        foreach (var c in text)
        {
            var isCjk = IsCjk(c);
            if (current.Length > 0 && isCjk != currentIsCjk)
            {
                runs.Add((current.ToString(), currentIsCjk));
                current.Clear();
            }

            currentIsCjk = isCjk;
            current.Append(c);
        }

        if (current.Length > 0)
            runs.Add((current.ToString(), currentIsCjk));
        return runs;
    }

    public static bool IsCjk(char c) =>
        CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.OtherLetter
        && c is (>= '\u3040' and <= '\u30FF') or (>= '\u3400' and <= '\u4DBF') or (>= '\u4E00' and <= '\u9FFF')
            or (>= '\uAC00' and <= '\uD7AF') or (>= '\uF900' and <= '\uFAFF');
}
