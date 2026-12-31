using System.Text.RegularExpressions;
using TacitContext.Core.Index;

namespace TacitContext.Core.Search;

/// <summary>Corpus-wide term document frequencies in <c>raw_fts.dialogue</c> for IDF-weighted excerpt selection.</summary>
internal sealed record ExcerptIdfContext(
    int TotalChunks,
    IReadOnlyDictionary<string, int> DialogueDocFreqs);

/// <summary>Snippet anchoring, IDF-weighted query-character coverage scoring, and CJK/ASCII boundary truncation for raw search cards.</summary>
internal sealed partial class RawSearch
{
    private const double SingleCjkFallbackWeight = 0.25;
    private const double ScoreEpsilon = 1e-9;
    private const int SnapStartWindow = 24;
    private const int SnapEndWindow = 36;

    private readonly record struct ExcerptAnchor(int Start, int MustKeepStart, int MustKeepEnd);

    private sealed record NonCjkQueryUnit(string Normalized, double Weight);

    private sealed record SingleCjkQueryUnit(string CharText, double Weight);

    private sealed record CjkRunQueryUnit(string RunText, IReadOnlyList<(string Bigram, double Weight)> Bigrams);

    private sealed record NaturalQueryPlan(
        IReadOnlyList<NonCjkQueryUnit> NonCjkUnits,
        IReadOnlyList<SingleCjkQueryUnit> SingleCjkUnits,
        IReadOnlyList<CjkRunQueryUnit> CjkRunUnits);

    private static readonly HashSet<string> NaturalExcerptStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "about", "an", "and", "are", "as", "at", "be", "been", "being", "but", "by",
        "can", "could", "did", "do", "does", "for", "from", "had", "has", "have", "he",
        "her", "here", "him", "his", "how", "i", "if", "in", "into", "is", "it", "its",
        "me", "my", "no", "not", "of", "on", "or", "our", "she", "should", "so", "that",
        "the", "their", "them", "then", "there", "these", "they", "this", "to", "us",
        "was", "we", "were", "what", "when", "where", "which", "who", "why", "will",
        "with", "would", "you", "your",
    };

    /// <summary>
    /// Extracts the normalized non-CJK tokens and CJK bigrams needed from <c>raw_fts_vocab(col='dialogue')</c> for one
    /// <c>raw search</c> query. Single-character CJK runs are intentionally excluded because the index only records
    /// bigrams plus trailing characters, making single-char vocabulary counts unreliable.
    /// </summary>
    internal static IReadOnlyList<string> ExtractVocabLookupTerms(string query)
    {
        var (nonCjk, _, cjkRuns) = ParseNaturalQueryTokens(IndexText.CollapseWhitespace(query));
        var terms = new List<string>(nonCjk.Count + cjkRuns.Count * 2);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var run in cjkRuns)
        {
            foreach (var bigram in IndexText.Bigrams(run))
            {
                if (seen.Add(bigram))
                    terms.Add(bigram);
            }
        }

        foreach (var (_, normalized) in nonCjk)
        {
            if (seen.Add(normalized))
                terms.Add(normalized);
        }

        return terms;
    }

    internal static string MatchExcerpt(
        string chunkText,
        string query,
        int maxLength = RawMatchLength,
        int lead = RawMatchLead,
        IReadOnlyList<FindClause>? findClauses = null,
        bool allowToolPlaceholder = false,
        ExcerptIdfContext? idfContext = null)
    {
        var folded = IndexText.CollapseWhitespace(chunkText);
        if (folded.Length <= maxLength)
            return folded;

        var anchor = FindBestAnchor(folded, query, maxLength, lead, findClauses, allowToolPlaceholder, idfContext);
        int start;
        int end;
        if (anchor is { } hit)
        {
            start = Math.Max(0, hit.Start);
            end = Math.Min(folded.Length, start + maxLength);
            if (end == folded.Length)
                start = Math.Max(0, end - maxLength);
            if (start > 0)
                start = SnapStart(folded, start, hit.MustKeepStart);
            if (end < folded.Length)
                end = SnapEnd(folded, end, hit.MustKeepEnd);
        }
        else
        {
            start = 0;
            end = SnapEnd(folded, maxLength, 1);
        }

        var snippet = folded[start..end].Trim();
        var prefix = start > 0 ? "..." : "";
        var suffix = end < folded.Length ? "..." : "";
        return prefix + snippet + suffix;
    }

    private static ExcerptAnchor? FindBestAnchor(
        string folded,
        string query,
        int maxLength,
        int lead,
        IReadOnlyList<FindClause>? findClauses,
        bool allowToolPlaceholder,
        ExcerptIdfContext? idfContext)
    {
        if (findClauses is { Count: >= 1 })
        {
            if (FindMultiClauseWindow(folded, findClauses, maxLength, lead) is { } multi)
                return multi;

            // Lexical queries never fall back to natural-language tokenization; only anchor to `[N tools]`
            // when a tool summary line actually matched.
            if (allowToolPlaceholder)
            {
                var toolPlaceholder = ToolPlaceholder().Match(folded);
                if (toolPlaceholder.Success)
                    return new ExcerptAnchor(toolPlaceholder.Index - lead, toolPlaceholder.Index, toolPlaceholder.Index + toolPlaceholder.Length);
            }

            return null;
        }

        var trimmed = IndexText.CollapseWhitespace(query);
        if (trimmed.Length >= 2 && !IsPureAsciiWord(trimmed) && FindDirectMatch(folded, trimmed) is { } direct)
            return new ExcerptAnchor(direct - lead, direct, Math.Min(folded.Length, direct + trimmed.Length));

        var plan = BuildNaturalQueryPlan(trimmed, idfContext);
        if (FindWeightedNaturalWindow(folded, plan, maxLength, lead) is { } natural)
            return natural;

        return null;
    }

    private static ExcerptAnchor? FindMultiClauseWindow(
        string folded,
        IReadOnlyList<FindClause> clauses,
        int maxLength,
        int lead)
    {
        // Collect occurrences per clause (preferring its highest-specificity matching term), then pick the window
        // covering the most distinct clauses with the tightest span.
        var events = new List<(int Pos, int End, int GroupIndex)>();
        List<(int Start, int End, string Normalized)>? positionedTokens = null;

        for (var c = 0; c < clauses.Count; c++)
        {
            var foundAny = false;
            foreach (var term in clauses[c].ExcerptTerms)
            {
                var pos = 0;
                var count = 0;
                while (count < 32 && (pos = folded.IndexOf(term, pos, StringComparison.OrdinalIgnoreCase)) >= 0)
                {
                    events.Add((pos, pos + term.Length, c));
                    pos += Math.Max(1, term.Length);
                    count++;
                    foundAny = true;
                }

                if (foundAny)
                    break;
            }

            // Fallback for diacritic-folded non-CJK tokens (e.g. query "café" matching folded "cafe").
            if (!foundAny)
            {
                positionedTokens ??= IndexText.ExtractPositionedNonCjkTokens(folded);
                foreach (var phrase in clauses[c].MatchPhrases)
                {
                    for (var i = 0; i < phrase.Tokens.Count; i++)
                    {
                        var token = phrase.Tokens[i];
                        if (token.Length == 0 || token.Any(IndexText.IsCjk))
                            continue;
                        var allowPrefix = phrase.TrailingPrefix && i == phrase.Tokens.Count - 1;
                        var count = 0;
                        foreach (var (tStart, tEnd, normalized) in positionedTokens)
                        {
                            var match = allowPrefix
                                ? normalized.StartsWith(token, StringComparison.Ordinal)
                                : normalized.Equals(token, StringComparison.Ordinal);
                            if (!match)
                                continue;
                            events.Add((tStart, tEnd, c));
                            foundAny = true;
                            if (++count >= 32)
                                break;
                        }
                    }
                    if (foundAny)
                        break;
                }
            }
        }

        return SelectDensestClauseWindow(folded.Length, events, clauses.Count, maxLength, lead);
    }

    private static (List<(string Raw, string Normalized)> NonCjk, List<string> SingleCjk, List<string> CjkRuns) ParseNaturalQueryTokens(string query)
    {
        if (query.Length == 0)
            return ([], [], []);

        var nonCjkKept = new List<(string Raw, string Normalized)>();
        var nonCjkKeptSeen = new HashSet<string>(StringComparer.Ordinal);
        var nonCjkAll = new List<(string Raw, string Normalized)>();
        var nonCjkAllSeen = new HashSet<string>(StringComparer.Ordinal);
        var singleCjk = new List<string>();
        var singleCjkSeen = new HashSet<string>(StringComparer.Ordinal);
        var cjkRuns = new List<string>();
        var cjkRunSeen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (run, isCjk) in IndexText.Runs(query))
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

            foreach (var token in IndexText.ExtractUnicode61Tokens(run))
            {
                var normalized = IndexText.NormalizeUnicode61NonCjkToken(token);
                if (normalized.Length == 0)
                    continue;
                if (nonCjkAllSeen.Add(normalized))
                    nonCjkAll.Add((token, normalized));

                var asciiWord = IsPureAsciiWord(token);
                if (asciiWord && (token.Length == 1 || NaturalExcerptStopWords.Contains(token)))
                    continue;
                if (nonCjkKeptSeen.Add(normalized))
                    nonCjkKept.Add((token, normalized));
            }
        }

        var chosenNonCjk = nonCjkKept.Count > 0 || singleCjk.Count > 0 || cjkRuns.Count > 0
            ? nonCjkKept
            : nonCjkAll;
        return (chosenNonCjk, singleCjk, cjkRuns);
    }

    private static NaturalQueryPlan BuildNaturalQueryPlan(string query, ExcerptIdfContext? idfContext)
    {
        var (chosenNonCjk, singleCjk, cjkRunTexts) = ParseNaturalQueryTokens(query);

        var nonCjkUnits = chosenNonCjk
            .Select(item => new NonCjkQueryUnit(item.Normalized, ComputeTermWeight(item.Normalized, item.Raw, isCjk: false, idfContext)))
            .ToList();
        var singleCjkUnits = singleCjk
            .Select(text => new SingleCjkQueryUnit(text, SingleCjkFallbackWeight))
            .ToList();
        var cjkRunUnits = cjkRunTexts
            .Select(run =>
            {
                var bigrams = IndexText.Bigrams(run)
                    .Select(bigram => (bigram, ComputeTermWeight(bigram, rawToken: bigram, isCjk: true, idfContext)))
                    .ToList();
                return new CjkRunQueryUnit(run, bigrams);
            })
            .ToList();

        return new NaturalQueryPlan(nonCjkUnits, singleCjkUnits, cjkRunUnits);
    }

    internal static double ComputeSquaredLuceneIdf(int totalChunks, int docFreq)
    {
        if (totalChunks <= 0)
            return 1.0;
        var df = Math.Clamp(docFreq, 0, totalChunks);
        var idf = Math.Log(1.0 + (totalChunks - df + 0.5) / (df + 0.5));
        return idf * idf;
    }

    private static double ComputeTermWeight(string normalizedTerm, string rawToken, bool isCjk, ExcerptIdfContext? idfContext)
    {
        if (idfContext is { TotalChunks: > 0 })
        {
            var df = idfContext.DialogueDocFreqs.GetValueOrDefault(normalizedTerm, 0);
            return ComputeSquaredLuceneIdf(idfContext.TotalChunks, df);
        }

        // Index-free fallback weight table: longer ASCII/digit technical tokens outrank single CJK bigrams,
        // while single-char CJK stays at SingleCjkFallbackWeight.
        if (isCjk)
            return 1.0;

        var len = normalizedTerm.Length;
        var weight = len switch
        {
            <= 2 => 1.2,
            3 => 1.6,
            _ => 2.2 + Math.Min(1.8, (len - 4) * 0.25),
        };
        if (HasDigitOrInternalUpper(rawToken))
            weight += 0.5;
        return weight;
    }

    private static bool HasDigitOrInternalUpper(string token)
    {
        for (var i = 0; i < token.Length; i++)
        {
            var c = token[i];
            if (char.IsAsciiDigit(c) || (i > 0 && char.IsAsciiLetterUpper(c)))
                return true;
        }
        return false;
    }

    private static ExcerptAnchor? FindWeightedNaturalWindow(
        string folded,
        NaturalQueryPlan plan,
        int maxLength,
        int lead)
    {
        if (plan.NonCjkUnits.Count == 0 && plan.SingleCjkUnits.Count == 0 && plan.CjkRunUnits.Count == 0)
            return null;

        // Assign each matchable term (non-CJK unit, single CJK char, or bigram inside a CJK run) a dense termId.
        var events = new List<(int Pos, int End, int TermId)>();
        var nextTermId = 0;

        // 1. Non-CJK units: match via unicode61-normalized positioned tokens so case and Latin diacritics match cleanly
        //    with strict word boundaries (never touching CJK/kana).
        var nonCjkTermIds = new int[plan.NonCjkUnits.Count];
        if (plan.NonCjkUnits.Count > 0)
        {
            var indexByNormalized = new Dictionary<string, int>(plan.NonCjkUnits.Count, StringComparer.Ordinal);
            for (var i = 0; i < plan.NonCjkUnits.Count; i++)
            {
                var termId = nextTermId++;
                nonCjkTermIds[i] = termId;
                indexByNormalized[plan.NonCjkUnits[i].Normalized] = termId;
            }

            var perTermHits = new Dictionary<int, int>();
            foreach (var (tStart, tEnd, normalized) in IndexText.ExtractPositionedNonCjkTokens(folded))
            {
                if (!indexByNormalized.TryGetValue(normalized, out var termId))
                    continue;
                var count = perTermHits.GetValueOrDefault(termId);
                if (count >= 32)
                    continue;
                perTermHits[termId] = count + 1;
                events.Add((tStart, tEnd, termId));
            }
        }

        // 2. Single-char CJK units (ordinal match; Japanese kana dakuten preserved).
        var singleCjkTermIds = new int[plan.SingleCjkUnits.Count];
        for (var i = 0; i < plan.SingleCjkUnits.Count; i++)
        {
            var termId = nextTermId++;
            singleCjkTermIds[i] = termId;
            CollectOrdinalMatches(folded, plan.SingleCjkUnits[i].CharText, termId, events);
        }

        // 3. CJK run units (length >= 2): each bigram gets its own termId; scoring aggregates by query-character position.
        var cjkRunTermStarts = new int[plan.CjkRunUnits.Count];
        for (var r = 0; r < plan.CjkRunUnits.Count; r++)
        {
            cjkRunTermStarts[r] = nextTermId;
            var run = plan.CjkRunUnits[r];
            for (var b = 0; b < run.Bigrams.Count; b++)
            {
                var termId = nextTermId++;
                CollectOrdinalMatches(folded, run.Bigrams[b].Bigram, termId, events);
            }
        }

        if (events.Count == 0)
            return null;

        events.Sort((a, b) => a.Pos != b.Pos
            ? a.Pos.CompareTo(b.Pos)
            : a.End != b.End ? a.End.CompareTo(b.End) : a.TermId.CompareTo(b.TermId));

        var counts = new int[nextTermId];
        var bestScore = -1.0;
        var bestSpan = int.MaxValue;
        var bestFirstPos = 0;
        var bestLastEnd = 0;
        var bestHitUnits = 0;

        var left = 0;
        for (var right = 0; right < events.Count; right++)
        {
            counts[events[right].TermId]++;

            while (left < right && events[right].End - events[left].Pos > maxLength)
            {
                counts[events[left].TermId]--;
                left++;
            }

            // Trim redundant duplicate hits from the left to tighten the span without changing term presence or score.
            while (left < right && counts[events[left].TermId] > 1)
            {
                counts[events[left].TermId]--;
                left++;
            }

            var (score, hitUnits) = ScoreWindow(plan, nonCjkTermIds, singleCjkTermIds, cjkRunTermStarts, counts);
            var windowEnd = MaxEventEnd(events, left, right);
            var span = windowEnd - events[left].Pos;
            if (score > bestScore + ScoreEpsilon
                || (Math.Abs(score - bestScore) <= ScoreEpsilon && span < bestSpan))
            {
                bestScore = score;
                bestSpan = span;
                bestFirstPos = events[left].Pos;
                bestLastEnd = windowEnd;
                bestHitUnits = hitUnits;
            }
        }

        var margin = Math.Max(0, (maxLength - bestSpan) / 2);
        var windowStart = bestHitUnits >= 2
            ? bestFirstPos - Math.Min(lead, margin)
            : bestFirstPos - lead;
        return new ExcerptAnchor(windowStart, bestFirstPos, Math.Min(folded.Length, bestLastEnd));
    }

    private static (double Score, int HitUnits) ScoreWindow(
        NaturalQueryPlan plan,
        int[] nonCjkTermIds,
        int[] singleCjkTermIds,
        int[] cjkRunTermStarts,
        int[] counts)
    {
        var score = 0.0;
        var hitUnits = 0;

        for (var i = 0; i < plan.NonCjkUnits.Count; i++)
        {
            if (counts[nonCjkTermIds[i]] > 0)
            {
                score += plan.NonCjkUnits[i].Weight;
                hitUnits++;
            }
        }

        for (var i = 0; i < plan.SingleCjkUnits.Count; i++)
        {
            if (counts[singleCjkTermIds[i]] > 0)
            {
                score += plan.SingleCjkUnits[i].Weight;
                hitUnits++;
            }
        }

        // Query-character coverage model for CJK runs (length >= 2):
        // each character position i covered by at least one hit bigram contributes once: 0.5 * max(w(b) for hit b covering i).
        for (var r = 0; r < plan.CjkRunUnits.Count; r++)
        {
            var run = plan.CjkRunUnits[r];
            var baseTermId = cjkRunTermStarts[r];
            var charLen = run.RunText.Length;
            var runHit = false;

            for (var pos = 0; pos < charLen; pos++)
            {
                var bestCovering = 0.0;
                if (pos > 0 && counts[baseTermId + pos - 1] > 0)
                    bestCovering = Math.Max(bestCovering, run.Bigrams[pos - 1].Weight);
                if (pos < run.Bigrams.Count && counts[baseTermId + pos] > 0)
                    bestCovering = Math.Max(bestCovering, run.Bigrams[pos].Weight);
                if (bestCovering > 0)
                {
                    score += 0.5 * bestCovering;
                    runHit = true;
                }
            }

            if (runHit)
                hitUnits++;
        }

        return (score, hitUnits);
    }

    private static void CollectOrdinalMatches(
        string folded,
        string term,
        int termId,
        List<(int Pos, int End, int TermId)> events)
    {
        var pos = 0;
        var count = 0;
        while (count < 32 && (pos = folded.IndexOf(term, pos, StringComparison.Ordinal)) >= 0)
        {
            events.Add((pos, pos + term.Length, termId));
            pos += Math.Max(1, term.Length);
            count++;
        }
    }

    private static ExcerptAnchor? SelectDensestClauseWindow(
        int textLength,
        List<(int Pos, int End, int GroupIndex)> events,
        int groupCount,
        int maxLength,
        int lead)
    {
        if (events.Count == 0)
            return null;

        events.Sort((a, b) => a.Pos != b.Pos ? a.Pos.CompareTo(b.Pos) : a.GroupIndex.CompareTo(b.GroupIndex));

        var counts = new int[groupCount];
        var distinct = 0;
        var bestDistinct = 0;
        var bestSpan = int.MaxValue;
        var bestFirstPos = 0;
        var bestLastEnd = 0;

        var left = 0;
        for (var right = 0; right < events.Count; right++)
        {
            if (counts[events[right].GroupIndex]++ == 0)
                distinct++;

            while (left < right && events[right].End - events[left].Pos > maxLength)
            {
                if (--counts[events[left].GroupIndex] == 0)
                    distinct--;
                left++;
            }

            // Trim redundant duplicate hits from the left to tighten the span inside the window.
            while (left < right && counts[events[left].GroupIndex] > 1)
            {
                counts[events[left].GroupIndex]--;
                left++;
            }

            var windowEnd = MaxEventEnd(events, left, right);
            var span = windowEnd - events[left].Pos;
            if (distinct > bestDistinct || (distinct == bestDistinct && span < bestSpan))
            {
                bestDistinct = distinct;
                bestSpan = span;
                bestFirstPos = events[left].Pos;
                bestLastEnd = windowEnd;
            }
        }

        var margin = Math.Max(0, (maxLength - bestSpan) / 2);
        var windowStart = bestDistinct >= 2
            ? bestFirstPos - Math.Min(lead, margin)
            : bestFirstPos - lead;
        return new ExcerptAnchor(windowStart, bestFirstPos, Math.Min(textLength, bestLastEnd));
    }

    private static int MaxEventEnd(List<(int Pos, int End, int GroupOrTerm)> events, int left, int right)
    {
        var maxEnd = events[right].End;
        for (var i = left; i < right; i++)
        {
            if (events[i].End > maxEnd)
                maxEnd = events[i].End;
        }
        return maxEnd;
    }

    private static int? FindDirectMatch(string folded, string phrase)
    {
        var needStartBound = IsAsciiWord(phrase[0]);
        var needEndBound = IsAsciiWord(phrase[^1]);
        var pos = 0;
        while ((pos = folded.IndexOf(phrase, pos, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            var end = pos + phrase.Length;
            var startOk = !needStartBound || pos == 0 || !IsAsciiWord(folded[pos - 1]);
            var endOk = !needEndBound || end >= folded.Length || !IsAsciiWord(folded[end]);
            if (startOk && endOk)
                return pos;
            pos++;
        }
        return null;
    }

    private static bool IsPureAsciiWord(string text)
    {
        if (text.Length == 0)
            return false;
        foreach (var c in text)
        {
            if (!IsAsciiWord(c))
                return false;
        }
        return true;
    }

    internal static int SnapStart(string text, int start, int maxStart)
    {
        if (start < text.Length && char.IsLowSurrogate(text[start]))
            start++;
        if (start <= 0 || start >= text.Length)
            return start;

        var cap = Math.Min(text.Length, Math.Max(start, maxStart));

        // Skip orphaned closing quotes/brackets at the start when doing so does not intrude into MustKeep.
        if (TranscriptChunker.IsClosingQuoteOrBracket(text[start]))
        {
            var skipped = AdvancePastClosing(text, start, cap);
            if (skipped > start)
                return skipped;
        }

        // Already at a natural boundary (whitespace or immediately after CJK break/closing punctuation): do not shrink.
        if (char.IsWhiteSpace(text[start])
            || char.IsWhiteSpace(text[start - 1])
            || TranscriptChunker.IsCjkBreakPunctuation(text[start - 1])
            || TranscriptChunker.IsClosingQuoteOrBracket(text[start - 1]))
            return start;

        var limit = Math.Min(cap, start + SnapStartWindow);
        if (limit <= start)
            return start;

        var sentenceEndPos = -1;
        var pausePos = -1;
        var spacePos = -1;

        for (var i = start; i < limit; i++)
        {
            var c = text[i];
            if (sentenceEndPos < 0 && TranscriptChunker.IsCjkSentenceEnd(c))
            {
                var cand = AdvancePastClosing(text, i + 1, cap);
                if (cand <= cap)
                    sentenceEndPos = cand;
            }
            else if (pausePos < 0 && TranscriptChunker.IsCjkPause(c))
            {
                var cand = AdvancePastClosing(text, i + 1, cap);
                if (cand <= cap)
                    pausePos = cand;
            }
            else if (spacePos < 0 && c == ' ' && i + 1 <= cap)
            {
                spacePos = i + 1;
            }
        }

        if (sentenceEndPos >= 0)
            return sentenceEndPos;
        if (pausePos >= 0 && spacePos >= 0)
            return Math.Min(pausePos, spacePos);
        if (pausePos >= 0)
            return pausePos;
        if (spacePos >= 0)
            return spacePos;
        return start;
    }

    internal static int SnapEnd(string text, int end, int minEnd)
    {
        if (end > 0 && end < text.Length && char.IsHighSurrogate(text[end - 1]))
            end--;
        if (end <= 0 || end >= text.Length)
            return end;

        // Already at a natural boundary (whitespace or immediately after CJK break/closing punctuation): do not shrink.
        if (char.IsWhiteSpace(text[end]) || char.IsWhiteSpace(text[end - 1]))
            return end;
        if (TranscriptChunker.IsCjkBreakPunctuation(text[end - 1]) || TranscriptChunker.IsClosingQuoteOrBracket(text[end - 1]))
            return AdvancePastClosing(text, end, text.Length);

        var floor = Math.Max(minEnd, end - SnapEndWindow);
        if (floor >= end)
            return end;

        var sentenceEndPos = -1;
        var pausePos = -1;
        var spacePos = -1;

        for (var i = end - 1; i >= floor; i--)
        {
            var c = text[i];
            if (TranscriptChunker.IsCjkSentenceEnd(c))
            {
                var cand = AdvancePastClosing(text, i + 1, end);
                if (cand >= minEnd)
                {
                    sentenceEndPos = cand;
                    break;
                }
            }
            else if (pausePos < 0 && TranscriptChunker.IsCjkPause(c))
            {
                var cand = AdvancePastClosing(text, i + 1, end);
                if (cand >= minEnd)
                    pausePos = cand;
            }
            else if (spacePos < 0 && c == ' ' && i >= minEnd)
            {
                spacePos = i;
            }
        }

        if (sentenceEndPos >= 0)
            return sentenceEndPos;
        if (pausePos >= 0 && spacePos >= 0)
            return Math.Max(pausePos, spacePos);
        if (pausePos >= 0)
            return pausePos;
        if (spacePos >= 0)
            return spacePos;
        return end;
    }

    private static int AdvancePastClosing(string text, int index, int limit)
    {
        while (index < limit && TranscriptChunker.IsClosingQuoteOrBracket(text[index]))
            index++;
        return index;
    }

    private static bool IsAsciiWord(char c) => char.IsAsciiLetterOrDigit(c);

    [GeneratedRegex(@"\[\d+ tools?\]", RegexOptions.CultureInvariant)]
    private static partial Regex ToolPlaceholder();
}
