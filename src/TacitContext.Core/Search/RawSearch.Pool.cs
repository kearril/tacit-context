using System.Globalization;
using System.Text.RegularExpressions;
using TacitContext.Core.Index;

namespace TacitContext.Core.Search;

/// <summary>
/// Raw transcript search helpers: reserve-then-expand multi-chunk pool selection, session-level probability merging,
/// compact tool digests for decision options, and lexical tool-line hit matching.
/// </summary>
internal sealed partial class RawSearch
{
    internal const int RawPoolSize = 24;
    internal const int RawReserveSessions = 16;
    internal const int RawMaxChunksPerSession = 2;
    internal const double SecondaryChunkMinProbability = 0.05;
    internal const int MaxToolDigestLength = 160;

    private static string RawOption(RawSearchItem item)
    {
        var meta = new List<string>(3);
        if (item.Date is { Length: > 0 } date)
            meta.Add(date);
        meta.Add($"{item.Machine}/{item.Client}");
        if (item.Project is { Length: > 0 } project)
            meta.Add(project);
        var title = item.Title is { Length: > 0 } t ? $" {t}" : "";
        var fullChunkText = item.ContextPrefix is { Length: > 0 } prefix
            ? prefix + "\n" + item.ChunkText
            : item.ChunkText;
        var body = FormatOptionChunkText(fullChunkText, item.ToolText);
        return $"[raw {string.Join(" | ", meta)}]{title}\n{body}";
    }

    /// <summary>
    /// Enriches a decision-option body with a compact tool digest (&lt;= 160 chars) built from <paramref name="toolText"/>.
    /// Replaces only the first standalone <c>[N tools]</c> line so multi-turn chunks do not bloat and inline dialogue mentions
    /// stay intact; appends a line when absent.
    /// </summary>
    internal static string FormatOptionChunkText(string chunkText, string? toolText)
    {
        var digest = BuildCompactToolDigest(toolText);
        if (digest is null)
            return chunkText;

        var match = StandaloneToolPlaceholder().Match(chunkText);
        if (match.Success)
            return string.Concat(chunkText.AsSpan(0, match.Index), digest, chunkText.AsSpan(match.Index + match.Length));

        return chunkText.Length == 0 ? digest : $"{chunkText}\n{digest}";
    }

    private static string? BuildCompactToolDigest(string? toolText)
    {
        if (string.IsNullOrWhiteSpace(toolText))
            return null;

        var entries = new List<string>();
        foreach (var rawLine in toolText.Split('\n'))
        {
            var line = IndexText.CollapseWhitespace(rawLine);
            if (line.Length > 0)
                entries.Add(line);
        }

        if (entries.Count == 0)
            return null;

        const string prefix = "[tools: ";
        const string suffix = "]";
        var included = new List<string>();
        var bodyLength = 0;

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var remainingAfter = entries.Count - i - 1;
            var moreTail = remainingAfter > 0
                ? string.Create(CultureInfo.InvariantCulture, $" (+{remainingAfter} more)")
                : "";
            var sep = included.Count > 0 ? 2 : 0; // "; "
            var candidateTotal = prefix.Length + bodyLength + sep + entry.Length + moreTail.Length + suffix.Length;
            if (candidateTotal <= MaxToolDigestLength)
            {
                included.Add(entry);
                bodyLength += sep + entry.Length;
                continue;
            }

            if (included.Count == 0)
            {
                var maxFirstLen = MaxToolDigestLength - prefix.Length - moreTail.Length - suffix.Length;
                included.Add(TruncateWithEllipsis(entry, maxFirstLen));
            }
            break;
        }

        var remaining = entries.Count - included.Count;
        var joined = string.Join("; ", included);
        return remaining > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{prefix}{joined} (+{remaining} more){suffix}")
            : $"{prefix}{joined}{suffix}";
    }

    private static string TruncateWithEllipsis(string text, int maxLength)
    {
        if (maxLength <= 0)
            return "";
        if (text.Length <= maxLength)
            return text;
        if (maxLength == 1)
            return "…";

        var cut = maxLength - 1;
        if (char.IsHighSurrogate(text[cut - 1]))
            cut--;
        return cut > 0 ? text[..cut].TrimEnd() + "…" : "…";
    }

    private static List<RawSearchItem> BestItemPerSession(IReadOnlyList<RawSearchItem> items)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return items.Where(item => seen.Add(item.Source)).ToList();
    }

    internal readonly record struct PoolCandidate(
        long ChunkId,
        string Source,
        int Ordinal,
        int? LineFrom,
        int? LineTo,
        double Rrf);

    internal static List<PoolCandidate> SelectRawPoolCandidates(
        IReadOnlyList<PoolCandidate> hits,
        int poolSize = RawPoolSize,
        int reserveSessions = RawReserveSessions,
        int maxPerSession = RawMaxChunksPerSession)
    {
        var indices = SelectRawPoolIndices(
            hits.Count,
            i => hits[i].Source,
            (a, b) => IsStronglyOverlapping(hits[a].Ordinal, hits[a].LineFrom, hits[a].LineTo, hits[b].Ordinal, hits[b].LineFrom, hits[b].LineTo),
            poolSize,
            reserveSessions,
            maxPerSession);
        return indices.Select(i => hits[i]).ToList();
    }

    /// <summary>
    /// Reserve-then-Expand controlled multi-chunk pool selection for raw search:
    /// Phase A reserves up to <paramref name="reserveSessions"/> distinct sessions (top-1 chunk each);
    /// Phase B expands remaining slots with non-strongly-overlapping second chunks of reserved sessions (up to
    /// <paramref name="maxPerSession"/> per session);
    /// Phase C fills any remaining slots with additional distinct sessions.
    /// Selected hits are returned in their original RRF order.
    /// </summary>
    internal static List<ChunkHit> SelectRawPool(
        IReadOnlyList<ChunkHit> hits,
        int poolSize = RawPoolSize,
        int reserveSessions = RawReserveSessions,
        int maxPerSession = RawMaxChunksPerSession)
    {
        var indices = SelectRawPoolIndices(
            hits.Count,
            i => hits[i].Source,
            (a, b) => IsStronglyOverlapping(hits[a], hits[b]),
            poolSize,
            reserveSessions,
            maxPerSession);
        return indices.Select(i => hits[i]).ToList();
    }

    private static List<int> SelectRawPoolIndices(
        int hitCount,
        Func<int, string> sourceOf,
        Func<int, int, bool> stronglyOverlaps,
        int poolSize,
        int reserveSessions,
        int maxPerSession)
    {
        if (hitCount == 0 || poolSize <= 0)
            return [];

        var reserveTarget = Math.Min(Math.Max(0, reserveSessions), poolSize);
        var selectedIndices = new List<int>(Math.Min(poolSize, hitCount));
        var chosen = new HashSet<int>();
        var perSession = new Dictionary<string, List<int>>(StringComparer.Ordinal);

        // Phase A: distinct-session reserve (top-1 chunk per session).
        for (var i = 0; i < hitCount && selectedIndices.Count < reserveTarget; i++)
        {
            var source = sourceOf(i);
            if (perSession.ContainsKey(source))
                continue;
            perSession[source] = [i];
            selectedIndices.Add(i);
            chosen.Add(i);
        }

        // Phase B: controlled second-chunk expansion for already-reserved sessions.
        if (selectedIndices.Count < poolSize && maxPerSession > 1)
        {
            for (var i = 0; i < hitCount && selectedIndices.Count < poolSize; i++)
            {
                if (chosen.Contains(i))
                    continue;
                var source = sourceOf(i);
                if (!perSession.TryGetValue(source, out var existing) || existing.Count >= maxPerSession)
                    continue;
                var overlaps = false;
                for (var e = 0; e < existing.Count; e++)
                {
                    if (stronglyOverlaps(existing[e], i))
                    {
                        overlaps = true;
                        break;
                    }
                }
                if (overlaps)
                    continue;
                existing.Add(i);
                selectedIndices.Add(i);
                chosen.Add(i);
            }
        }

        // Phase C: backfill any remaining slots with additional distinct sessions.
        if (selectedIndices.Count < poolSize)
        {
            for (var i = 0; i < hitCount && selectedIndices.Count < poolSize; i++)
            {
                if (chosen.Contains(i))
                    continue;
                var source = sourceOf(i);
                if (perSession.ContainsKey(source))
                    continue;
                perSession[source] = [i];
                selectedIndices.Add(i);
                chosen.Add(i);
            }
        }

        selectedIndices.Sort();
        return selectedIndices;
    }

    /// <summary>
    /// Returns true when two chunks of the same session overlap by at least 50% of the shorter chunk's line span.
    /// Under exchange-aware chunking this also prevents multiple continuations split from a single oversized line
    /// (sharing the same <c>[L, L]</c> span) from consuming both decision slots of a session, reserving the second slot
    /// for a distinct turn.
    /// </summary>
    internal static bool IsStronglyOverlapping(ChunkHit a, ChunkHit b) =>
        IsStronglyOverlapping(a.Ordinal, a.LineFrom, a.LineTo, b.Ordinal, b.LineFrom, b.LineTo);

    internal static bool IsStronglyOverlapping(
        int aOrdinal, int? aLineFrom, int? aLineTo,
        int bOrdinal, int? bLineFrom, int? bLineTo)
    {
        if (aLineFrom is not { } aFrom || aLineTo is not { } aTo || bLineFrom is not { } bFrom || bLineTo is not { } bTo)
            return aOrdinal == bOrdinal;

        var overlapStart = Math.Max(aFrom, bFrom);
        var overlapEnd = Math.Min(aTo, bTo);
        if (overlapEnd < overlapStart)
            return false;

        var overlapLines = overlapEnd - overlapStart + 1;
        var minSpan = Math.Min(Math.Max(1, aTo - aFrom + 1), Math.Max(1, bTo - bFrom + 1));
        return overlapLines * 2 >= minSpan;
    }

    /// <summary>
    /// Aggregates mutually-exclusive Softmax probabilities across chunks of the same session by summing them,
    /// selects the highest-probability chunk as the card's primary anchor, and attaches a secondary line range when
    /// the runner-up chunk scores at least <see cref="SecondaryChunkMinProbability"/> on a distinct line span.
    /// </summary>
    internal static List<RawSearchItem> MergeRawDecisions(
        IReadOnlyList<RawSearchItem> items,
        IReadOnlyDictionary<string, double> probabilities)
    {
        var merged = new List<(RawSearchItem Item, double TotalProb, int PrimaryRrfIndex)>();

        foreach (var group in items.Select((item, index) => (Item: item, Prob: probabilities.GetValueOrDefault(Key(index)), RrfIndex: index))
            .GroupBy(entry => entry.Item.Source, StringComparer.Ordinal))
        {
            var ordered = group
                .OrderByDescending(entry => entry.Prob)
                .ThenBy(entry => entry.RrfIndex)
                .ToList();
            var totalProb = ordered.Sum(entry => entry.Prob);
            if (!double.IsFinite(totalProb) || totalProb < MinOption)
                continue;

            var primary = ordered[0];
            RawLineRange? secondaryRange = null;
            if (ordered.Count > 1)
            {
                var second = ordered[1];
                if (second.Prob >= SecondaryChunkMinProbability
                    && second.Item.LineFrom is { } sFrom
                    && second.Item.LineTo is { } sTo
                    && (sFrom != primary.Item.LineFrom || sTo != primary.Item.LineTo))
                {
                    secondaryRange = new RawLineRange(sFrom, sTo);
                }
            }

            merged.Add((primary.Item with { Probability = totalProb, SecondaryRange = secondaryRange }, totalProb, primary.RrfIndex));
        }

        return merged
            .OrderByDescending(entry => entry.TotalProb)
            .ThenBy(entry => entry.PrimaryRrfIndex)
            .Select(entry => entry.Item)
            .ToList();
    }

    private static string? FindMatchedToolLine(
        string? toolText, string? headerText, string dialogueText, IReadOnlyList<FindClause> clauses)
    {
        if (string.IsNullOrWhiteSpace(toolText) || clauses.Count == 0)
            return null;

        var hasHeader = !string.IsNullOrWhiteSpace(headerText);
        var hasDialogue = !string.IsNullOrWhiteSpace(dialogueText);
        var headerTokens = hasHeader ? IndexText.TokenizeForLexicalMatch(headerText!) : [];
        var dialogueTokens = hasDialogue ? IndexText.TokenizeForLexicalMatch(dialogueText) : [];

        var missingFromBody = new HashSet<int>();
        for (var i = 0; i < clauses.Count; i++)
        {
            var inHeader = hasHeader && IndexText.ClauseMatches(headerTokens, clauses[i]);
            var inDialogue = hasDialogue && IndexText.ClauseMatches(dialogueTokens, clauses[i]);
            if (!inHeader && !inDialogue)
                missingFromBody.Add(i);
        }

        string? bestLine = null;
        var bestMissing = 0;
        var bestClauses = 0;
        var bestExact = 0;

        foreach (var rawLine in toolText.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
                continue;
            var lineTokens = IndexText.TokenizeForLexicalMatch(line);
            var matchedMissing = 0;
            var matchedClauses = 0;
            var exactMatches = 0;
            for (var i = 0; i < clauses.Count; i++)
            {
                var clause = clauses[i];
                if (!IndexText.ClauseMatches(lineTokens, clause))
                    continue;
                matchedClauses++;
                if (missingFromBody.Contains(i))
                    matchedMissing++;
                if (clause.ExcerptTerms.Count > 0 && line.Contains(clause.ExcerptTerms[0], StringComparison.OrdinalIgnoreCase))
                    exactMatches++;
            }

            // Only surface a tool line when it satisfies all clauses or supplies a clause absent from header/dialogue.
            if (matchedClauses < clauses.Count && matchedMissing == 0)
                continue;

            if (matchedMissing > bestMissing
                || (matchedMissing == bestMissing && matchedClauses > bestClauses)
                || (matchedMissing == bestMissing && matchedClauses == bestClauses && exactMatches > bestExact))
            {
                bestMissing = matchedMissing;
                bestClauses = matchedClauses;
                bestExact = exactMatches;
                bestLine = line;
            }
        }

        return bestLine is null ? null : IndexText.CollapseWhitespace(bestLine);
    }

    [GeneratedRegex(@"^\[\d+ tools?\]$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex StandaloneToolPlaceholder();
}
