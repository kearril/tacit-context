using System.Globalization;
using System.Text;

namespace TacitContext.Core.Index;

/// <summary>One contiguous token sequence (optionally with a trailing prefix wildcard) matching <see cref="IndexText.TokenizeForLexicalMatch"/>.</summary>
internal sealed record LexicalPhrase(IReadOnlyList<string> Tokens, bool TrailingPrefix);

/// <summary>One normalized clause of a lexical `raw find` / `raw locate` query.</summary>
internal sealed record FindClause(
    string FtsExpression,
    bool IsSinglePhrase,
    IReadOnlyList<string> ExcerptTerms,
    IReadOnlyList<LexicalPhrase> MatchPhrases);

/// <summary>Parsed `raw find` / `raw locate` lexical query driving FTS5 matching, in-memory turn matching and excerpt selection.</summary>
internal sealed record FindQuery(
    string FtsMatch,
    IReadOnlyList<FindClause> Clauses);

/// <summary>Normalized natural-language query terms shared by FTS5 semantic search and excerpt scoring.</summary>
internal sealed record NaturalQueryTokens(
    IReadOnlyList<(string Raw, string Normalized)> NonCjk,
    IReadOnlyList<string> SingleCjk,
    IReadOnlyList<string> CjkRuns);

// FTS5 unicode61 treats a CJK run as one token; split into overlapping bigrams plus trailing char so single-char prefix queries match.
internal static class IndexText
{
    private static readonly HashSet<string> EnglishStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "about", "an", "and", "are", "as", "at", "be", "been", "being", "but", "by",
        "can", "could", "did", "do", "does", "for", "from", "had", "has", "have", "he",
        "her", "here", "him", "his", "how", "i", "if", "in", "into", "is", "it", "its",
        "me", "my", "no", "not", "of", "on", "or", "our", "she", "should", "so", "that",
        "the", "their", "them", "then", "there", "these", "they", "this", "to", "us",
        "was", "we", "were", "what", "when", "where", "which", "who", "why", "will",
        "with", "would", "you", "your",
    };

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

    /// <summary>Minimum corpus chunk count before DF-based high-frequency term pruning activates in FTS5 natural queries.</summary>
    internal const int HighDfPruningMinChunks = 32;

    /// <summary>
    /// Splits a natural-language query into deduplicated non-CJK tokens (filtering single ASCII letters and English
    /// stop words while retaining standalone digits, falling back to all non-CJK tokens when nothing else survives)
    /// plus single-char and multi-char CJK runs.
    /// </summary>
    public static NaturalQueryTokens ParseNaturalQuery(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return new NaturalQueryTokens([], [], []);

        var nonCjkKept = new List<(string Raw, string Normalized)>();
        var nonCjkKeptSeen = new HashSet<string>(StringComparer.Ordinal);
        var nonCjkAll = new List<(string Raw, string Normalized)>();
        var nonCjkAllSeen = new HashSet<string>(StringComparer.Ordinal);
        var singleCjk = new List<string>();
        var singleCjkSeen = new HashSet<string>(StringComparer.Ordinal);
        var cjkRuns = new List<string>();
        var cjkRunSeen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (run, isCjk) in Runs(query))
        {
            if (isCjk)
            {
                if (run.Length == 1)
                {
                    if (singleCjkSeen.Add(run))
                        singleCjk.Add(run);
                }
                else if (cjkRunSeen.Add(run))
                {
                    cjkRuns.Add(run);
                }
                continue;
            }

            foreach (var token in ExtractUnicode61Tokens(run))
            {
                var normalized = NormalizeUnicode61NonCjkToken(token);
                if (normalized.Length == 0)
                    continue;
                if (nonCjkAllSeen.Add(normalized))
                    nonCjkAll.Add((token, normalized));

                if (IsPureAsciiWord(token) && ((token.Length == 1 && char.IsAsciiLetter(token[0])) || EnglishStopWords.Contains(token)))
                    continue;
                if (nonCjkKeptSeen.Add(normalized))
                    nonCjkKept.Add((token, normalized));
            }
        }

        var chosenNonCjk = nonCjkKept.Count > 0 || singleCjk.Count > 0 || cjkRuns.Count > 0
            ? nonCjkKept
            : nonCjkAll;
        return new NaturalQueryTokens(chosenNonCjk, singleCjk, cjkRuns);
    }

    public static string? ForQuery(string query) =>
        ForQuery(ParseNaturalQuery(query), totalChunks: 0, dialogueDf: null);

    public static string? ForQuery(
        NaturalQueryTokens parsed,
        int totalChunks,
        IReadOnlyDictionary<string, int>? dialogueDf)
    {
        var candidates = new List<(string FtsExpr, string DfKey)>(
            parsed.NonCjk.Count + parsed.SingleCjk.Count + parsed.CjkRuns.Count * 2);

        if (parsed.CjkRuns.Count > 0)
        {
            var seenBigrams = new HashSet<string>(StringComparer.Ordinal);
            foreach (var run in parsed.CjkRuns)
            {
                foreach (var bigram in Bigrams(run))
                {
                    if (seenBigrams.Add(bigram))
                        candidates.Add((Phrase(bigram), bigram));
                }
            }
        }

        foreach (var ch in parsed.SingleCjk)
            candidates.Add((Phrase(ch) + "*", ch));

        foreach (var (raw, normalized) in parsed.NonCjk)
            candidates.Add((Phrase(raw), normalized));

        if (candidates.Count == 0)
            return null;

        if (totalChunks < HighDfPruningMinChunks || dialogueDf is null || candidates.Count == 1)
            return string.Join(" OR ", candidates.Select(c => c.FtsExpr));

        // Skip terms present in >= 50% of dialogue chunks (where SQLite FTS5 clamps BM25 IDF to ~1e-6), keeping at
        // least the lowest-DF term so a query composed solely of ubiquitous terms never turns empty.
        var kept = new List<string>(candidates.Count);
        var minDf = int.MaxValue;
        var minDfExpr = candidates[0].FtsExpr;
        foreach (var (ftsExpr, dfKey) in candidates)
        {
            var df = dialogueDf.GetValueOrDefault(dfKey, 0);
            if (df < minDf)
            {
                minDf = df;
                minDfExpr = ftsExpr;
            }
            if ((long)df * 2 < totalChunks)
                kept.Add(ftsExpr);
        }

        return kept.Count > 0 ? string.Join(" OR ", kept) : minDfExpr;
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
            ? string.Join(" OR ", clauses.Select(clause => !clause.IsSinglePhrase ? $"({clause.FtsExpression})" : clause.FtsExpression))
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
        var matchTokens = new List<string>();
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
                    matchTokens.Add(pendingCjkTail);
                    pendingCjkTail = null;
                }

                AddDistinctIgnoreCase(excerptTerms, run);
                if (run.Length == 1)
                {
                    phraseTokens.Add(run);
                    matchTokens.Add(run);
                    trailingSingleCjk = true;
                }
                else
                {
                    foreach (var bigram in Bigrams(run))
                    {
                        phraseTokens.Add(bigram);
                        matchTokens.Add(bigram);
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
                    matchTokens.Add(pendingCjkTail);
                    pendingCjkTail = null;
                }

                foreach (var token in tokens)
                {
                    var normalized = NormalizeUnicode61NonCjkToken(token);
                    phraseTokens.Add(token);
                    matchTokens.Add(normalized);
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
            IsSinglePhrase: true,
            excerptTerms,
            [new LexicalPhrase(matchTokens, trailingSingleCjk)]);
    }

    private static FindClause? BuildUnquotedClause(string segment)
    {
        var parts = new List<string>();
        var matchPhrases = new List<LexicalPhrase>();
        var excerptTerms = new List<string>();
        var subwordExcerpts = new List<string>();

        var trimmed = segment.Trim();
        var runs = Runs(trimmed);
        if (runs.Count > 1 && trimmed.Length > 0)
            AddDistinctIgnoreCase(excerptTerms, trimmed);

        foreach (var (run, isCjk) in runs)
        {
            if (isCjk)
            {
                AddDistinctIgnoreCase(excerptTerms, run);
                if (run.Length == 1)
                {
                    parts.Add(Phrase(run) + "*");
                    matchPhrases.Add(new LexicalPhrase([run], TrailingPrefix: true));
                }
                else
                {
                    var bigrams = Bigrams(run).ToList();
                    parts.Add(Phrase(string.Join(' ', bigrams)));
                    matchPhrases.Add(new LexicalPhrase(bigrams, TrailingPrefix: false));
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
                var normalizedTokens = new List<string>(tokens.Count);
                foreach (var token in tokens)
                {
                    normalizedTokens.Add(NormalizeUnicode61NonCjkToken(token));
                    AddDistinctIgnoreCase(subwordExcerpts, token);
                }
                matchPhrases.Add(new LexicalPhrase(normalizedTokens, isPrefixWildcard));
                var cleanRun = isPrefixWildcard ? run[..^1].Trim() : run.Trim();
                if (cleanRun.Length > 0 && cleanRun.IndexOf('"') < 0)
                    AddDistinctIgnoreCase(excerptTerms, cleanRun);
            }
        }

        if (parts.Count == 0)
            return null;

        foreach (var sub in subwordExcerpts.OrderByDescending(term => term.Length))
            AddDistinctIgnoreCase(excerptTerms, sub);

        return new FindClause(
            string.Join(" AND ", parts),
            IsSinglePhrase: parts.Count == 1,
            excerptTerms,
            matchPhrases);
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
    /// Normalizes a non-CJK token to match SQLite FTS5's default unicode61 tokenizer: decomposes diacritics (FormD),
    /// removes NonSpacingMark characters, and lowercases. Must never be called on CJK or Japanese kana runs because
    /// SQLite preserves kana dakuten marks.
    /// </summary>
    internal static string NormalizeUnicode61NonCjkToken(string token)
    {
        var asciiOnly = true;
        foreach (var c in token)
        {
            if (c > 0x7F)
            {
                asciiOnly = false;
                break;
            }
        }
        if (asciiOnly)
            return token.ToLowerInvariant();

        var decomposed = token.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                builder.Append(c);
        }
        return builder.ToString().ToLowerInvariant();
    }

    /// <summary>
    /// Produces the exact normalized token stream that <see cref="ForIndex"/> + SQLite FTS5 <c>unicode61</c> produces
    /// for <paramref name="text"/>, enabling exact in-memory lexical matching aligned with FTS5.
    /// </summary>
    internal static List<string> TokenizeForLexicalMatch(string text)
    {
        var tokens = new List<string>();
        foreach (var (run, isCjk) in Runs(text))
        {
            if (isCjk)
            {
                if (run.Length == 1)
                {
                    tokens.Add(run);
                }
                else
                {
                    foreach (var bigram in Bigrams(run))
                        tokens.Add(bigram);
                    tokens.Add(run[^1].ToString());
                }
                continue;
            }

            foreach (var token in ExtractUnicode61Tokens(run))
                tokens.Add(NormalizeUnicode61NonCjkToken(token));
        }

        return tokens;
    }

    /// <summary>
    /// Extracts the distinct FTS5 <c>unicode61</c> term set from text already transformed by <see cref="ForIndex"/>
    /// (such as <c>raw_fts.dialogue</c>), preserving CJK/kana characters without applying Latin diacritic folding.
    /// </summary>
    internal static void CollectDistinctIndexedTerms(string indexedText, HashSet<string> target)
    {
        target.Clear();
        var i = 0;
        var len = indexedText.Length;
        while (i < len)
        {
            if (IsCjk(indexedText[i]))
            {
                var start = i;
                i++;
                while (i < len && IsCjk(indexedText[i]))
                    i++;
                target.Add(indexedText[start..i]);
                continue;
            }

            if (!Rune.TryGetRuneAt(indexedText, i, out var rune))
            {
                i++;
                continue;
            }
            if (!IsUnicode61TokenRune(rune))
            {
                i += rune.Utf16SequenceLength;
                continue;
            }

            var tokenStart = i;
            i += rune.Utf16SequenceLength;
            while (i < len && !IsCjk(indexedText[i]))
            {
                if (!Rune.TryGetRuneAt(indexedText, i, out var next))
                    break;
                if (IsUnicode61TokenRune(next) || Rune.GetUnicodeCategory(next) == UnicodeCategory.NonSpacingMark)
                    i += next.Utf16SequenceLength;
                else
                    break;
            }

            var normalized = NormalizeUnicode61NonCjkToken(indexedText[tokenStart..i]);
            if (normalized.Length > 0)
                target.Add(normalized);
        }
    }

    /// <summary>
    /// Extracts positioned, unicode61-normalized non-CJK tokens from <paramref name="text"/> with their original
    /// UTF-16 character spans, skipping CJK runs.
    /// </summary>
    internal static List<(int Start, int End, string Normalized)> ExtractPositionedNonCjkTokens(string text)
    {
        var result = new List<(int Start, int End, string Normalized)>();
        var i = 0;
        var len = text.Length;
        while (i < len)
        {
            if (IsCjk(text[i]))
            {
                i++;
                continue;
            }

            if (!Rune.TryGetRuneAt(text, i, out var rune))
            {
                i++;
                continue;
            }
            if (!IsUnicode61TokenRune(rune))
            {
                i += rune.Utf16SequenceLength;
                continue;
            }

            var tokenStart = i;
            i += rune.Utf16SequenceLength;
            while (i < len && !IsCjk(text[i]))
            {
                if (!Rune.TryGetRuneAt(text, i, out var next))
                    break;
                if (IsUnicode61TokenRune(next) || Rune.GetUnicodeCategory(next) == UnicodeCategory.NonSpacingMark)
                    i += next.Utf16SequenceLength;
                else
                    break;
            }

            var raw = text[tokenStart..i];
            result.Add((tokenStart, i, NormalizeUnicode61NonCjkToken(raw)));
        }

        return result;
    }

    internal static bool ClauseMatches(IReadOnlyList<string> textTokens, FindClause clause)
    {
        if (clause.MatchPhrases.Count == 0)
            return false;
        foreach (var phrase in clause.MatchPhrases)
        {
            if (!PhraseMatches(textTokens, phrase))
                return false;
        }
        return true;
    }

    internal static bool PhraseMatches(IReadOnlyList<string> textTokens, LexicalPhrase phrase)
    {
        var count = phrase.Tokens.Count;
        if (count == 0 || textTokens.Count < count)
            return false;
        for (var start = 0; start <= textTokens.Count - count; start++)
        {
            var matched = true;
            for (var k = 0; k < count; k++)
            {
                var allowPrefix = phrase.TrailingPrefix && k == count - 1;
                var ok = allowPrefix
                    ? textTokens[start + k].StartsWith(phrase.Tokens[k], StringComparison.Ordinal)
                    : textTokens[start + k].Equals(phrase.Tokens[k], StringComparison.Ordinal);
                if (!ok)
                {
                    matched = false;
                    break;
                }
            }
            if (matched)
                return true;
        }
        return false;
    }

    internal static int CountPhraseMatches(IReadOnlyList<string> textTokens, LexicalPhrase phrase)
    {
        var count = phrase.Tokens.Count;
        if (count == 0 || textTokens.Count < count)
            return 0;
        var hits = 0;
        for (var start = 0; start <= textTokens.Count - count; start++)
        {
            var matched = true;
            for (var k = 0; k < count; k++)
            {
                var allowPrefix = phrase.TrailingPrefix && k == count - 1;
                var ok = allowPrefix
                    ? textTokens[start + k].StartsWith(phrase.Tokens[k], StringComparison.Ordinal)
                    : textTokens[start + k].Equals(phrase.Tokens[k], StringComparison.Ordinal);
                if (!ok)
                {
                    matched = false;
                    break;
                }
            }
            if (matched)
                hits++;
        }
        return hits;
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

    internal static IEnumerable<string> Bigrams(string run)
    {
        if (run.Length == 1)
        {
            yield return run;
            yield break;
        }

        for (var i = 0; i + 1 < run.Length; i++)
            yield return run.Substring(i, 2);
    }

    internal static List<(string Text, bool IsCjk)> Runs(string text)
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

    internal static bool IsPureAsciiWord(string text)
    {
        if (text.Length == 0)
            return false;
        foreach (var c in text)
        {
            if (!char.IsAsciiLetterOrDigit(c))
                return false;
        }
        return true;
    }

    public static bool IsCjk(char c) =>
        CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.OtherLetter
        && c is (>= '\u3040' and <= '\u30FF') or (>= '\u3400' and <= '\u4DBF') or (>= '\u4E00' and <= '\u9FFF')
            or (>= '\uAC00' and <= '\uD7AF') or (>= '\uF900' and <= '\uFAFF');
}
