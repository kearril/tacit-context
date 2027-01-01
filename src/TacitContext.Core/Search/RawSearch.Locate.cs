using System.Text;
using TacitContext.Core.Index;
using TacitContext.Core.Injection;
using TacitContext.Core.Transcripts;

namespace TacitContext.Core.Search;

/// <summary>
/// Direct single-session JSONL lexical turn scanner for <see cref="RawSearch.LocateRaw"/>: groups entries into logical
/// turns aligned with <c>raw outline</c>/<c>raw show --around</c>, finds the shortest covering physical line span per
/// matching turn, and scores relevance with positive Lucene-IDF BM25F over all turns in the session.
/// </summary>
internal sealed partial class RawSearch
{
    private const double LocateBm25K1 = 1.2;
    private const double LocateBm25B = 0.75;
    private const double LocateDialogueWeight = 1.0;
    private const double LocateToolsWeight = 0.55;

    private sealed class LocateTurn
    {
        public List<TranscriptChunker.ParsedTranscriptLine> Entries { get; } = [];
        public List<List<string>> DialogueEntryTokens { get; } = [];
        public List<List<string>> ToolEntryTokens { get; } = [];
        public int DialogueTokenCount { get; set; }
        public int ToolTokenCount { get; set; }
        public string? TsFrom { get; set; }
        public string? TsTo { get; set; }
    }

    private sealed record MatchedLocateTurn(
        LocateTurn Turn,
        int LineFrom,
        int LineTo,
        double Relevance);

    /// <summary>
    /// Zero-model lexical turn lookup inside a single transcript, reading raw JSONL directly from disk so unindexed
    /// canonical ids work with zero lag and synthetic chunk prefixes or session headers never cause false matches.
    /// </summary>
    public RawSearchAnswer LocateRaw(string id, string query, int limit = DefaultFindLimit, bool any = false, string? sort = null)
    {
        if (ValidateQuery(query, limit) is { } problem)
            throw new ArgumentException(problem, nameof(query));
        if (!TryParseLocateSort(sort, out var parsedSort, out var sortError))
            throw new TacitException(TacitError.RequestInvalid, sortError!);
        if (!RawIndex.TryParseRawTarget(id, allowLineRange: false, out var target, out var sessionError, "Transcript locate"))
            throw new TacitException(TacitError.RequestInvalid, sessionError);

        var resolution = index.ResolveRawId(target.BareId, _time.LocalTimeZone);
        var canonicalId = resolution.Kind switch
        {
            RawIdResolutionKind.Found => resolution.CanonicalId!,
            RawIdResolutionKind.NotFound => throw new TacitException(TacitError.ContextNotFound, $"There is no transcript {id}."),
            RawIdResolutionKind.Ambiguous => throw new TacitException(TacitError.RawIdAmbiguous, RawIndex.FormatAmbiguousIdMessage(id, resolution.Candidates!)),
            _ => throw new TacitException(TacitError.RequestInvalid, $"\"{id}\" is not a valid transcript id."),
        };

        var filePath = Path.Combine(index.RawPath, canonicalId + ".jsonl");
        if (!File.Exists(filePath))
            throw new TacitException(TacitError.ContextNotFound, $"There is no transcript {id}.");

        var bytes = TextFile.ReadSharedBytes(filePath);
        if (TextFile.Decode(bytes) is not { } decoded)
            throw new TacitException(TacitError.ContextNotFound, $"There is no transcript {id}.");

        var lines = TranscriptScanner.SplitPhysicalLines(decoded.Text);
        var parts = canonicalId.Split('/');
        var machine = parts.Length >= 1 ? parts[0] : "";
        var client = parts.Length >= 2 ? parts[1] : "";
        var (row, parsedLines) = RawIndex.ParseRawSession(canonicalId, machine, client, lines);

        var zone = _time.LocalTimeZone;
        var shortId = index.ShortIdOf(canonicalId);
        var sessionDate = RawTimeRange.FormatSessionDate(row.Started, row.Ended, zone);
        var project = row.Cwd.Length > 0 ? TranscriptFiles.ProjectName(row.Cwd) : null;
        var title = row.Title.Length > 0 ? row.Title : null;
        var sessionHeader = new RawSessionHeader(canonicalId, shortId, sessionDate, row.Machine, row.Client, project, title);
        var handle = FormatSessionHandle(sessionHeader.Source, sessionHeader.ShortId);

        var parsed = IndexText.ForFind(query, any);
        if (parsed is null)
            return new RawSearchAnswer([], 0, [FormatLocateNoIndexableTermsHint(handle)], NoMatchingTurns, sessionHeader);

        var turns = GroupLocateTurns(parsedLines);
        if (turns.Count == 0)
        {
            var emptyHint = any ? FormatLocateZeroMatchesAnyHint(handle) : FormatLocateZeroMatchesAndHint(handle);
            return new RawSearchAnswer([], 0, [emptyHint], NoMatchingTurns, sessionHeader);
        }

        var clauses = parsed.Clauses;
        var needRelevanceTokens = parsedSort == RawLocateSort.Relevance;
        var matched = new List<MatchedLocateTurn>();

        // Pre-tokenize every turn and evaluate clause coverage per entry; only retain per-entry token bags when
        // BM25F relevance sorting actually needs them.
        foreach (var turn in turns)
        {
            var turnClauseMatched = new bool[clauses.Count];
            var entryHits = new List<(int LineNumber, List<int> Clauses)>();

            foreach (var entry in turn.Entries)
            {
                if (entry.Text.Length == 0)
                    continue;
                var tokens = IndexText.TokenizeForLexicalMatch(entry.Text);
                if (needRelevanceTokens)
                {
                    if (entry.Role == "tool")
                    {
                        turn.ToolEntryTokens.Add(tokens);
                        turn.ToolTokenCount += tokens.Count;
                    }
                    else
                    {
                        turn.DialogueEntryTokens.Add(tokens);
                        turn.DialogueTokenCount += tokens.Count;
                    }
                }

                List<int>? matchedInEntry = null;
                for (var c = 0; c < clauses.Count; c++)
                {
                    if (!IndexText.ClauseMatches(tokens, clauses[c]))
                        continue;
                    turnClauseMatched[c] = true;
                    matchedInEntry ??= [];
                    matchedInEntry.Add(c);
                }

                if (matchedInEntry is not null)
                    entryHits.Add((entry.LineNumber, matchedInEntry));
            }

            var distinctClauses = 0;
            for (var c = 0; c < clauses.Count; c++)
            {
                if (turnClauseMatched[c])
                    distinctClauses++;
            }

            var turnMatches = any ? distinctClauses > 0 : distinctClauses == clauses.Count;
            if (!turnMatches || entryHits.Count == 0)
                continue;

            var targetClauses = any ? distinctClauses : clauses.Count;
            var (lineFrom, lineTo) = FindShortestCoveringSpan(entryHits, clauses.Count, targetClauses);
            matched.Add(new MatchedLocateTurn(turn, lineFrom, lineTo, Relevance: 0));
        }

        if (matched.Count == 0)
        {
            var emptyHint = any ? FormatLocateZeroMatchesAnyHint(handle) : FormatLocateZeroMatchesAndHint(handle);
            return new RawSearchAnswer([], 0, [emptyHint], NoMatchingTurns, sessionHeader);
        }

        List<MatchedLocateTurn> ordered;
        if (parsedSort == RawLocateSort.Relevance)
        {
            var phrases = clauses.SelectMany(clause => clause.MatchPhrases).ToList();
            var scores = ComputeLocalBm25Scores(turns, matched, phrases);
            ordered = matched
                .Select((m, idx) => m with { Relevance = scores[idx] })
                .OrderByDescending(m => m.Relevance)
                .ThenBy(m => m.LineFrom)
                .ThenBy(m => m.LineTo)
                .ToList();
        }
        else
        {
            ordered = matched
                .OrderBy(m => m.LineFrom)
                .ThenBy(m => m.LineTo)
                .ToList();
        }

        var total = ordered.Count;
        var items = new List<RawSearchItem>(Math.Min(limit, total));
        foreach (var hit in ordered.Take(limit))
        {
            var (spanDisplay, spanDialogue, spanToolText, spanTsFrom, spanTsTo) = BuildSpanContent(hit.Turn, hit.LineFrom, hit.LineTo);
            var itemDate = RawTimeRange.FormatSessionDate(spanTsFrom ?? hit.Turn.TsFrom ?? "", spanTsTo ?? hit.Turn.TsTo ?? "", zone)
                ?? sessionDate;
            var matchedTool = FindMatchedToolLine(spanToolText, headerText: null, spanDialogue, clauses);
            var excerpt = MatchExcerpt(
                spanDisplay,
                query,
                RawMatchLength,
                RawMatchLead,
                clauses,
                allowToolPlaceholder: matchedTool is { Length: > 0 },
                idfContext: null);

            items.Add(new RawSearchItem(
                canonicalId,
                hit.LineFrom,
                hit.LineTo,
                itemDate,
                project,
                title,
                excerpt,
                Probability: null,
                ChunkText: spanDisplay,
                row.Machine,
                row.Client,
                SessionHits: null,
                shortId,
                matchedTool,
                SecondaryRange: null,
                ToolText: spanToolText));
        }

        return new RawSearchAnswer(items, total, [], NoMatchingTurns, sessionHeader);
    }

    private static List<LocateTurn> GroupLocateTurns(IReadOnlyList<TranscriptChunker.ParsedTranscriptLine> parsedLines)
    {
        var turns = new List<LocateTurn>();
        LocateTurn? current = null;

        foreach (var entry in parsedLines)
        {
            if (entry.Role == "user")
            {
                current = new LocateTurn();
                turns.Add(current);
            }
            else if (current is null)
            {
                current = new LocateTurn();
                turns.Add(current);
            }

            current.Entries.Add(entry);
            MergeLocateTimestamp(current, entry.Ts);
        }

        return turns;
    }

    private static void MergeLocateTimestamp(LocateTurn turn, string? ts)
    {
        if (string.IsNullOrEmpty(ts))
            return;
        if (turn.TsFrom is null || string.CompareOrdinal(ts, turn.TsFrom) < 0)
            turn.TsFrom = ts;
        if (turn.TsTo is null || string.CompareOrdinal(ts, turn.TsTo) > 0)
            turn.TsTo = ts;
    }

    private static (int LineFrom, int LineTo) FindShortestCoveringSpan(
        IReadOnlyList<(int LineNumber, List<int> Clauses)> entryHits,
        int totalClauses,
        int targetClauses)
    {
        var counts = new int[totalClauses];
        var covered = 0;
        var bestSpan = int.MaxValue;
        var bestFrom = entryHits[0].LineNumber;
        var bestTo = entryHits[^1].LineNumber;

        var left = 0;
        for (var right = 0; right < entryHits.Count; right++)
        {
            foreach (var c in entryHits[right].Clauses)
            {
                if (counts[c]++ == 0)
                    covered++;
            }

            while (covered == targetClauses && left <= right)
            {
                var span = entryHits[right].LineNumber - entryHits[left].LineNumber;
                if (span < bestSpan)
                {
                    bestSpan = span;
                    bestFrom = entryHits[left].LineNumber;
                    bestTo = entryHits[right].LineNumber;
                }

                // Check whether we can advance left while still covering all targetClauses.
                var canDrop = true;
                foreach (var c in entryHits[left].Clauses)
                {
                    if (counts[c] == 1)
                    {
                        canDrop = false;
                        break;
                    }
                }
                if (!canDrop)
                    break;

                foreach (var c in entryHits[left].Clauses)
                    counts[c]--;
                left++;
            }
        }

        return (bestFrom, bestTo);
    }

    private static double[] ComputeLocalBm25Scores(
        IReadOnlyList<LocateTurn> allTurns,
        IReadOnlyList<MatchedLocateTurn> matched,
        IReadOnlyList<LexicalPhrase> phrases)
    {
        var n = allTurns.Count;
        var avgDlg = Math.Max(1.0, allTurns.Average(t => (double)t.DialogueTokenCount));
        var avgTool = Math.Max(1.0, allTurns.Average(t => (double)t.ToolTokenCount));

        // Positive Lucene IDF across all turns in the session prevents negative-IDF inversion on 1-2 turn sessions.
        // Match phrases within individual entries so adjacent entries never fabricate cross-line phrase hits.
        var idfs = new double[phrases.Count];
        for (var p = 0; p < phrases.Count; p++)
        {
            var df = 0;
            foreach (var turn in allTurns)
            {
                if (AnyEntryMatches(turn.DialogueEntryTokens, phrases[p])
                    || AnyEntryMatches(turn.ToolEntryTokens, phrases[p]))
                    df++;
            }
            idfs[p] = Math.Log(1.0 + (n - df + 0.5) / (df + 0.5));
        }

        var scores = new double[matched.Count];
        for (var i = 0; i < matched.Count; i++)
        {
            var turn = matched[i].Turn;
            var dlgNorm = 1.0 - LocateBm25B + LocateBm25B * (turn.DialogueTokenCount / avgDlg);
            var toolNorm = 1.0 - LocateBm25B + LocateBm25B * (turn.ToolTokenCount / avgTool);
            var score = 0.0;

            for (var p = 0; p < phrases.Count; p++)
            {
                var tfDlg = CountEntryMatches(turn.DialogueEntryTokens, phrases[p]);
                var tfTool = CountEntryMatches(turn.ToolEntryTokens, phrases[p]);
                if (tfDlg == 0 && tfTool == 0)
                    continue;
                var effectiveTf = LocateDialogueWeight * (tfDlg / dlgNorm) + LocateToolsWeight * (tfTool / toolNorm);
                score += idfs[p] * ((effectiveTf * (LocateBm25K1 + 1.0)) / (effectiveTf + LocateBm25K1));
            }

            scores[i] = score;
        }

        return scores;
    }

    private static bool AnyEntryMatches(IReadOnlyList<List<string>> entryTokens, LexicalPhrase phrase)
    {
        for (var i = 0; i < entryTokens.Count; i++)
        {
            if (IndexText.PhraseMatches(entryTokens[i], phrase))
                return true;
        }
        return false;
    }

    private static int CountEntryMatches(IReadOnlyList<List<string>> entryTokens, LexicalPhrase phrase)
    {
        var total = 0;
        for (var i = 0; i < entryTokens.Count; i++)
            total += IndexText.CountPhraseMatches(entryTokens[i], phrase);
        return total;
    }

    private static (string DisplayText, string DialogueText, string? ToolText, string? TsFrom, string? TsTo) BuildSpanContent(
        LocateTurn turn, int lineFrom, int lineTo)
    {
        var display = new StringBuilder();
        var dialogue = new StringBuilder();
        var toolSummaries = new List<string>();
        var pendingTools = 0;
        string? tsFrom = null;
        string? tsTo = null;

        void FlushTools()
        {
            if (pendingTools <= 0)
                return;
            var label = pendingTools == 1 ? "[1 tool]" : $"[{pendingTools} tools]";
            if (display.Length > 0)
                display.Append('\n');
            display.Append(label);
            pendingTools = 0;
        }

        foreach (var entry in turn.Entries)
        {
            if (entry.LineNumber < lineFrom || entry.LineNumber > lineTo)
                continue;

            if (!string.IsNullOrEmpty(entry.Ts))
            {
                if (tsFrom is null || string.CompareOrdinal(entry.Ts, tsFrom) < 0)
                    tsFrom = entry.Ts;
                if (tsTo is null || string.CompareOrdinal(entry.Ts, tsTo) > 0)
                    tsTo = entry.Ts;
            }

            if (entry.Role == "tool")
            {
                pendingTools++;
                if (entry.Text.Length > 0)
                    toolSummaries.Add(entry.Text);
                continue;
            }

            if (entry.Text.Length == 0)
                continue;

            FlushTools();
            var formatted = $"{entry.Role}: {entry.Text}";
            if (display.Length > 0)
                display.Append('\n');
            display.Append(formatted);

            // Keep dialogue free of synthetic "user:" / "assistant:" prefixes so FindMatchedToolLine matches the same
            // raw entry text that turn filtering inspected.
            if (dialogue.Length > 0)
                dialogue.Append('\n');
            dialogue.Append(entry.Text);
        }

        FlushTools();
        var toolText = toolSummaries.Count > 0 ? string.Join('\n', toolSummaries) : null;
        return (display.ToString(), dialogue.ToString(), toolText, tsFrom, tsTo);
    }
}
