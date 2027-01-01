using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;
using TacitContext.Core.Index;
using TacitContext.Core.Search;

namespace TacitContext.Core.Tests;

public sealed class RawSearchRefinementTests : IDisposable
{
    private readonly TestHome _home = new();

    public void Dispose() => _home.Dispose();

    private string RawDir => _home.PathFor("raw");
    private string IndexDb => _home.PathFor("cache/index.db");

    private void WriteTranscript(string id, IEnumerable<string> lines)
    {
        var path = Path.Combine(RawDir, id + ".jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Join('\n', lines) + "\n");
    }

    [Fact]
    public void Idle_gap_of_one_hour_splits_chunks_across_normal_and_oversized_paths_with_rollback_and_undated_guards()
    {
        // 1. Normal exchanges: 59m stays in the same window; 60m flushes and blocks cross-gap short follow-up carry.
        var normal = TranscriptChunker.TranscriptWithExchanges([
            """{"ts":"2026-12-10T09:00:00Z","role":"user","text":"Start topic alpha."}""",
            """{"ts":"2026-12-10T09:01:00Z","role":"assistant","text":"Alpha reply within window."}""",
            """{"ts":"2026-12-10T10:00:00Z","role":"user","text":"Still under one hour."}""",
            """{"ts":"2026-12-10T10:00:30Z","role":"assistant","text":"Packed together because 59m < 60m."}""",
            """{"ts":"2026-12-10T11:00:30Z","role":"user","text":"Why?"}""",
            """{"ts":"2026-12-10T11:01:00Z","role":"assistant","text":"Fresh session after exact 60m idle gap."}""",
        ]);

        Assert.Equal(2, normal.Chunks.Count);
        Assert.Contains("Still under one hour.", normal.Chunks[0].Text, StringComparison.Ordinal);
        Assert.StartsWith("user: Why?", normal.Chunks[1].Text, StringComparison.Ordinal);
        Assert.Null(normal.Chunks[1].ContextPrefix);

        // 2. Oversized exchange followed by a short prompt: <1h carries tail; >=1h clears carry.
        var bigReply = string.Join("\n\n", Enumerable.Range(1, 10).Select(i => $"Block {i}: " + new string('a', 200)));
        var oversized = TranscriptChunker.TranscriptWithExchanges([
            """{"ts":"2026-12-10T09:00:00Z","role":"user","text":"Big oversized exchange."}""",
            $$"""{"ts":"2026-12-10T09:05:00Z","role":"assistant","text":{{JsonSerializer.Serialize(bigReply)}}}""",
            """{"ts":"2026-12-10T09:30:00Z","role":"user","text":"Quick follow-up?"}""",
            """{"ts":"2026-12-10T09:31:00Z","role":"assistant","text":"Within one hour so tail carried."}""",
            """{"ts":"2026-12-10T10:35:00Z","role":"user","text":"Later?"}""",
            $$"""{"ts":"2026-12-10T10:36:00Z","role":"assistant","text":{{JsonSerializer.Serialize(bigReply)}}}""",
        ]);

        var nearFollowUp = Assert.Single(oversized.Chunks, c => c.Text.Contains("Quick follow-up?", StringComparison.Ordinal));
        Assert.NotNull(nearFollowUp.ContextPrefix);
        Assert.StartsWith("assistant: …", nearFollowUp.ContextPrefix!, StringComparison.Ordinal);

        var laterOversizedFirst = oversized.Chunks.First(c => c.Text.Contains("Later?", StringComparison.Ordinal));
        Assert.Null(laterOversizedFirst.ContextPrefix);

        // 2b. Oversized exchange followed DIRECTLY by a short follow-up >= 1h later (empty window -> must rely on
        //     prevExchangeLastTs updated after EmitOversizedExchange).
        var directAfterOversized = TranscriptChunker.TranscriptWithExchanges([
            """{"ts":"2026-12-10T09:00:00Z","role":"user","text":"Oversized exchange before idle gap."}""",
            $$"""{"ts":"2026-12-10T09:05:00Z","role":"assistant","text":{{JsonSerializer.Serialize(bigReply)}}}""",
            """{"ts":"2026-12-10T10:05:00Z","role":"user","text":"Still there?"}""",
            """{"ts":"2026-12-10T10:06:00Z","role":"assistant","text":"Fresh chunk with no carry after 60m."}""",
        ]);
        var directFollowUp = Assert.Single(directAfterOversized.Chunks, c => c.Text.Contains("Still there?", StringComparison.Ordinal));
        Assert.Null(directFollowUp.ContextPrefix);

        // 3. Clock rollback (-90m signed diff) must NOT trigger a false idle split.
        var rollback = TranscriptChunker.TranscriptWithExchanges([
            """{"ts":"2026-12-10T12:00:00Z","role":"user","text":"Before clock adjustment."}""",
            """{"ts":"2026-12-10T12:01:00Z","role":"assistant","text":"Reply before rollback."}""",
            """{"ts":"2026-12-10T10:30:00Z","role":"user","text":"After NTP stepped clock back."}""",
            """{"ts":"2026-12-10T10:31:00Z","role":"assistant","text":"Still packed together."}""",
        ]);
        Assert.Single(rollback.Chunks);

        // 4. Undated lines preserve continuous window packing.
        var undated = TranscriptChunker.TranscriptWithExchanges([
            """{"role":"user","text":"First undated turn."}""",
            """{"role":"assistant","text":"First undated reply."}""",
            """{"role":"user","text":"Second undated turn."}""",
            """{"role":"assistant","text":"Second undated reply."}""",
        ]);
        Assert.Single(undated.Chunks);
    }

    [Fact]
    public void Unified_sentence_snapping_handles_english_ends_numbered_lists_abbreviations_and_safe_snap_start()
    {
        // Sentence-end detector checks: real English endings vs non-boundaries.
        Assert.True(TranscriptChunker.IsSentenceEndAt("Use HTTP/2. Next step.", "Use HTTP/2".Length));
        Assert.True(TranscriptChunker.IsSentenceEndAt("Ask devs. Next step.", "Ask devs".Length));
        Assert.True(TranscriptChunker.IsSentenceEndAt("Ready? Next.", "Ready".Length));
        Assert.True(TranscriptChunker.IsSentenceEndAt("Done! Next.", "Done".Length));

        Assert.False(TranscriptChunker.IsSentenceEndAt("1. First item", 1));
        Assert.False(TranscriptChunker.IsSentenceEndAt("Items\n12. Second item", "Items\n12".Length));
        Assert.False(TranscriptChunker.IsSentenceEndAt("Use e.g. SQLite", "Use e.g".Length));
        Assert.False(TranscriptChunker.IsSentenceEndAt("That i.e. WAL mode", "That i.e".Length));
        Assert.False(TranscriptChunker.IsSentenceEndAt("FTS vs. vector", "FTS vs".Length));
        Assert.False(TranscriptChunker.IsSentenceEndAt("Wait... next", 4));
        Assert.False(TranscriptChunker.IsSentenceEndAt("Wait... next", 6));
        Assert.False(TranscriptChunker.IsSentenceEndAt("Version v1.2 works", "Version v1".Length));

        // Cut prefers English sentence end over closer space and strips trailing spaces before the next piece.
        var engSentenceLine = new string('a', 68) + " sentence.   word1 word2 " + new string('b', 80);
        var pieces = TranscriptChunker.Cut(engSentenceLine, max: 100).ToList();
        Assert.Equal(2, pieces.Count);
        Assert.EndsWith("sentence.", pieces[0], StringComparison.Ordinal);
        Assert.StartsWith("word1", pieces[1], StringComparison.Ordinal);

        // SnapStart must NOT treat a dot inside "v1.2" as a natural boundary, and MUST skip the space after English ". ".
        const string versionText = "check v1.2345678901234567890 next token";
        var afterDot = versionText.IndexOf('2');
        Assert.NotEqual(afterDot, RawSearch.SnapStart(versionText, afterDot, versionText.Length));

        const string twoSentences = "prefix words here. Target starts cleanly after the period.";
        var targetIdx = twoSentences.IndexOf("Target", StringComparison.Ordinal);
        var snapped = RawSearch.SnapStart(twoSentences, start: 8, maxStart: targetIdx);
        Assert.Equal(targetIdx, snapped);

        // When a closing quote sits right at cap after English '.', SnapStart must not land on the orphaned quote.
        const string quotedAtCap = "prefix words \"done.\" Next sentence";
        var closingQuoteIdx = quotedAtCap.IndexOf(".\"", StringComparison.Ordinal) + 1;
        var quotedSnapped = RawSearch.SnapStart(quotedAtCap, start: 7, maxStart: closingQuoteIdx);
        Assert.NotEqual(closingQuoteIdx, quotedSnapped);
        Assert.NotEqual('"', quotedAtCap[quotedSnapped]);

        // SnapEnd prefers English sentence end over a closer space.
        const string endText = "First clause ends cleanly. Second clause keeps going with words";
        var endSnapped = RawSearch.SnapEnd(endText, end: 48, minEnd: 10);
        Assert.Equal("First clause ends cleanly.", endText[..endSnapped]);
    }

    [Fact]
    public void BuildToolText_uses_3000_cap_and_samples_head_and_tail_alternating_in_original_order()
    {
        Assert.Equal(3000, TranscriptChunker.MaxToolFtsLength);

        var tools = new List<string>();
        for (var i = 1; i <= 40; i++)
            tools.Add($"Bash: command_{i:D2}_" + new string('x', 95));
        for (var i = 1; i <= 10; i++)
            tools.Add($"Edit: file_{i:D2}_" + new string('y', 95));

        var toolText = TranscriptChunker.BuildToolText(tools);
        Assert.NotNull(toolText);
        Assert.InRange(toolText!.Length, 2500, TranscriptChunker.MaxToolFtsLength);

        // Both initial and final commands survive truncation for each tool type, and original order is preserved.
        Assert.Contains("command_01_", toolText, StringComparison.Ordinal);
        Assert.Contains("command_40_", toolText, StringComparison.Ordinal);
        Assert.Contains("file_01_", toolText, StringComparison.Ordinal);
        Assert.Contains("file_10_", toolText, StringComparison.Ordinal);

        var lines = toolText.Split('\n');
        var originalIndices = lines.Select(line => tools.IndexOf(line)).ToList();
        Assert.All(originalIndices, idx => Assert.True(idx >= 0));
        Assert.Equal(originalIndices.OrderBy(i => i).ToList(), originalIndices);

        // Oversized tail entry must not prematurely halt packing smaller remaining entries.
        var mixed = new List<string>
        {
            "Bash: first_short",
            "Bash: second_short",
            "Bash: third_short",
            "Bash: " + new string('z', 2995),
        };
        var mixedText = TranscriptChunker.BuildToolText(mixed);
        Assert.NotNull(mixedText);
        Assert.Contains("first_short", mixedText!, StringComparison.Ordinal);
        Assert.Contains("second_short", mixedText!, StringComparison.Ordinal);
        Assert.Contains("third_short", mixedText!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Channel_top3_deduplicates_same_single_line_continuations_in_both_fts_and_vector_channels()
    {
        const string id = "workstation/claude/2026-12/oversized-dedup";
        // Line 2 is one huge assistant reply (~5,500 chars) split into 4+ [2, 2] continuations, all containing "zephyr".
        var megaLine = string.Join("\n\n", Enumerable.Range(1, 20).Select(i =>
            $"Section {i:D2}: zephyr diagnostics paragraph " + new string((char)('a' + (i % 20)), 220)));
        WriteTranscript(id, [
            """{"ts":"2026-12-10T09:00:00Z","role":"user","text":"Explain zephyr internals in detail."}""",
            $$"""{"ts":"2026-12-10T09:00:30Z","role":"assistant","text":{{JsonSerializer.Serialize(megaLine)}}}""",
            """{"ts":"2026-12-10T09:05:00Z","role":"user","text":"Second turn asks about zephyr retry."}""",
            """{"ts":"2026-12-10T09:05:30Z","role":"assistant","text":"Second turn zephyr retry conclusion."}""",
            """{"ts":"2026-12-10T09:10:00Z","role":"user","text":"Third turn checks zephyr metrics."}""",
            """{"ts":"2026-12-10T09:10:30Z","role":"assistant","text":"Third turn zephyr metrics confirmed."}""",
        ]);

        using var index = new RawIndex(IndexDb, RawDir, "embed-v1");
        index.Sync();

        // Assign distinct vectors: all [2, 2] continuations score very high (0.99..0.96), while turns 2 and 3 score 0.80 and 0.70.
        await index.FillVectorsAsync((texts, _) =>
        {
            var vecs = new float[texts.Count][];
            for (var i = 0; i < texts.Count; i++)
            {
                var t = texts[i];
                if (t.Contains("Section 15", StringComparison.Ordinal))
                    vecs[i] = [1.0f, 0.0f];
                else if (t.Contains("Section ", StringComparison.Ordinal))
                    vecs[i] = [0.95f, 0.31f];
                else if (t.Contains("Second turn", StringComparison.Ordinal))
                    vecs[i] = [0.80f, 0.60f];
                else
                    vecs[i] = [0.70f, 0.71f];
            }
            return Task.FromResult<float[][]?>(vecs);
        }, CancellationToken.None);

        // 1. Vector-only channel: [2, 2] continuations collapse into 1 slot (winner = Section 15), leaving slots 2 & 3 for other turns.
        var vecHits = index.SearchRaw("", [1.0f, 0.0f], new RawFilter());
        var singleLineVecHits = vecHits.Where(h => h.LineFrom == 2 && h.LineTo == 2).ToList();
        Assert.Single(singleLineVecHits);
        Assert.Contains("Section 15", singleLineVecHits[0].Text, StringComparison.Ordinal);
        Assert.Contains(vecHits, h => h.Text.Contains("Second turn", StringComparison.Ordinal));
        Assert.Contains(vecHits, h => h.Text.Contains("Third turn", StringComparison.Ordinal));

        // 2. FTS-only channel: [2, 2] continuations also occupy at most 1 slot, preserving both later turns.
        var ftsHits = index.SearchRaw("zephyr", null, new RawFilter());
        Assert.True(ftsHits.Count(h => h.LineFrom == 2 && h.LineTo == 2) <= 1);
        Assert.Contains(ftsHits, h => h.Text.Contains("Second turn", StringComparison.Ordinal));
        Assert.Contains(ftsHits, h => h.Text.Contains("Third turn", StringComparison.Ordinal));
    }

    [Fact]
    public void Fts5_strips_standard_user_and_assistant_prefixes_while_preserving_embed_and_named_speakers()
    {
        const string stdId = "workstation/claude/2026-12/std-roles";
        var pad = new string('p', 1180);
        WriteTranscript(stdId, [
            """{"ts":"2026-12-10T09:00:00Z","role":"user","text":"Explain cache eviction."}""",
            $$"""{"ts":"2026-12-10T09:01:00Z","role":"assistant","text":"{{pad}} tail_marker"}""",
            """{"ts":"2026-12-10T09:02:00Z","role":"user","text":"Why?"}""",
            """{"ts":"2026-12-10T09:02:30Z","role":"assistant","text":"Because memory reached limit."}""",
        ]);

        const string partyId = "workstation/locomo/2026-12/multi-party";
        WriteTranscript(partyId, [
            """{"ts":"2026-12-10T10:00:00Z","role":"Caroline","text":"Planning a hiking trip next week."}""",
            """{"ts":"2026-12-10T10:01:00Z","role":"Melanie","text":"Sounds wonderful!"}""",
        ]);

        using var index = new RawIndex(IndexDb, RawDir, null);
        index.Sync();

        using var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = IndexDb, Pooling = false }.ToString());
        conn.Open();
        var stdEmbeds = conn.Query<string>("SELECT embed FROM chunks WHERE source = @id", new { id = stdId }).ToList();
        Assert.All(stdEmbeds, embed => Assert.Contains("user: ", embed, StringComparison.Ordinal));
        Assert.All(stdEmbeds, embed => Assert.Contains("assistant: ", embed, StringComparison.Ordinal));

        var stdFts = conn.Query<(string Context, string Dialogue)>(
            "SELECT f.context, f.dialogue FROM raw_fts f JOIN chunks c ON c.id = f.rowid WHERE c.source = @id",
            new { id = stdId }).ToList();
        Assert.All(stdFts, row =>
        {
            Assert.DoesNotContain("user", row.Dialogue, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("assistant", row.Dialogue, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("assistant", row.Context, StringComparison.OrdinalIgnoreCase);
        });

        var (_, freqs) = index.GetDialogueDocumentFrequencies(["user", "assistant", "caroline", "melanie"]);
        Assert.False(freqs.ContainsKey("user"));
        Assert.False(freqs.ContainsKey("assistant"));
        Assert.Equal(1, freqs["caroline"]);
        Assert.Equal(1, freqs["melanie"]);

        var search = new RawSearch(index, (_, _) => Task.FromResult<float[][]?>(null), (_, _, _, _) => Task.FromResult<IReadOnlyDictionary<string, double>?>(null), time: _home.Clock);
        Assert.Empty(search.FindRaw("assistant").Items);
        Assert.Single(search.FindRaw("Caroline").Items);

        // Cross-field `raw find` with a role word ("assistant") in the tool line must still surface Tool:, because
        // FindMatchedToolLine strips synthetic "user:"/"assistant:" prefixes to match raw_fts.dialogue.
        const string roleToolId = "workstation/claude/2026-12/find-role-tool";
        WriteTranscript(roleToolId, [
            """{"ts":"2026-12-10T11:00:00Z","role":"user","text":"Run curl diagnostic now."}""",
            """{"ts":"2026-12-10T11:00:05Z","role":"tool","summary":"Bash: my-assistant-cli --check"}""",
            """{"ts":"2026-12-10T11:00:10Z","role":"assistant","text":"Diagnostic finished cleanly."}""",
        ]);
        index.Sync();
        var roleToolHit = Assert.Single(search.FindRaw("assistant curl").Items);
        Assert.Equal("Bash: my-assistant-cli --check", roleToolHit.MatchedTool);
    }

    [Fact]
    public void Natural_query_retains_single_digits_and_prunes_high_df_terms_above_half_with_floor()
    {
        var parsed = IndexText.ParseNaturalQuery("HTTP/2 ZSTD level 3 a b");
        var normalized = parsed.NonCjk.Select(t => t.Normalized).ToList();
        Assert.Contains("2", normalized);
        Assert.Contains("3", normalized);
        Assert.DoesNotContain("a", normalized);
        Assert.DoesNotContain("b", normalized);

        // Below 32 chunks: no high-DF pruning.
        var df = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["1"] = 25,
            ["的"] = 28,
            ["quasar"] = 1,
        };
        var smallCorpus = IndexText.ForQuery(IndexText.ParseNaturalQuery("quasar 1 的"), totalChunks: 31, df);
        Assert.Contains("\"1\"", smallCorpus, StringComparison.Ordinal);
        Assert.Contains("\"的\"*", smallCorpus, StringComparison.Ordinal);

        // At >= 32 chunks: terms with df >= 50% (including bare-char SingleCjk "的" and digit "1") are pruned.
        var pruned = IndexText.ForQuery(IndexText.ParseNaturalQuery("quasar 1 的"), totalChunks: 40, df);
        Assert.Equal("\"quasar\"", pruned);

        // When every term exceeds 50%, retain the single lowest-DF term as a floor.
        var allHighDf = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["1"] = 30,
            ["2"] = 22,
            ["的"] = 35,
        };
        var floor = IndexText.ForQuery(IndexText.ParseNaturalQuery("1 2 的"), totalChunks: 40, allHighDf);
        Assert.Equal("\"2\"", floor);

        // End-to-end FTS5 verification: high-DF "1" in 34 chunks does not flood results when querying "quasar 1".
        for (var i = 1; i <= 34; i++)
        {
            var extra = i == 7 ? " quasar engine" : "";
            WriteTranscript($"workstation/claude/2026-12/df-{i:D2}", [
                $$"""{"ts":"2026-12-10T09:{{i % 60:D2}}:00Z","role":"user","text":"1. Generic numbered step {{i}}{{extra}}"}""",
            ]);
        }

        using var index = new RawIndex(IndexDb, RawDir, null);
        index.Sync();
        var hit = Assert.Single(index.SearchRaw("quasar 1", null, new RawFilter()));
        Assert.Equal("workstation/claude/2026-12/df-07", hit.Source);
    }

    [Fact]
    public void ExtractPositionedNonCjkTokens_handles_unpaired_utf16_surrogates_without_throwing()
    {
        const string malformed = "alpha\uD800beta \uDC00gamma\uD83D";
        var tokens = IndexText.ExtractPositionedNonCjkTokens(malformed);
        Assert.Equal(["alpha", "beta", "gamma"], tokens.Select(t => t.Normalized).ToList());
        Assert.Equal((0, 5), (tokens[0].Start, tokens[0].End));
        Assert.Equal((6, 10), (tokens[1].Start, tokens[1].End));
    }

    [Fact]
    public void Excerpt_uses_cjk_df_plus_3_smoothing_256_occurrence_cap_and_no_natural_direct_shortcut()
    {
        // 1. End-to-end MatchExcerpt verification of CJK bigram df+3.0 smoothing:
        //    N=100, non-CJK rareterm (df=1) has idf²=17.72; 2-char CJK phantom bigram "幻影" (df=0) has
        //    idf²=12.54 under df+3.0 (loses to rareterm), whereas df+0.5 would give 28.18 (would wrongly win).
        var smoothingIdf = new ExcerptIdfContext(
            TotalChunks: 100,
            DialogueDocFreqs: new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["rareterm"] = 1,
                ["幻影"] = 0,
            });
        var smoothingText = "前半段意外出现跨词边界幻影两字。" + new string('x', 420) + "后半段详细讨论 rareterm 核心根因。";
        var excerptSmooth = RawSearch.MatchExcerpt(smoothingText, "rareterm 幻影", maxLength: 140, lead: 40, idfContext: smoothingIdf);
        Assert.Contains("rareterm 核心根因", excerptSmooth, StringComparison.Ordinal);

        // 2. Occurrence cap raised from 32 to 256: a dense multi-term match after 40 earlier repetitions still wins.
        var repeated = string.Concat(Enumerable.Repeat("alpha filler ", 45));
        var longText = repeated + new string('z', 420) + "Target cluster has alpha and beta together here.";
        var excerptCap = RawSearch.MatchExcerpt(longText, "alpha beta", maxLength: 140, lead: 40, idfContext: null);
        Assert.Contains("alpha and beta together", excerptCap, StringComparison.Ordinal);

        // 3. Natural-language direct-match shortcut removed: tighter contiguous "同步机制" (span 4) at tail beats
        //    early spaced verbatim "同步 机制" (span 5) that FindDirectMatch would have returned immediately.
        var spacedVsContiguous = "开头顺带提到同步 机制而已。" + new string('甲', 450) + "后文详细展开同步机制的核心设计。";
        var excerptNatural = RawSearch.MatchExcerpt(spacedVsContiguous, "同步 机制", maxLength: 120, lead: 30, idfContext: null);
        Assert.Contains("同步机制的核心设计", excerptNatural, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RawOption_shows_chunk_hhmm_only_when_chunk_has_timestamps_and_uses_balanced_instructions()
    {
        const string datedId = "workstation/claude/2026-12/dated-chunk";
        WriteTranscript(datedId, [
            """{"ts":"2026-12-10T09:00:00Z","role":"meta","title":"Dated session","cwd":"/work/my-app"}""",
            """{"ts":"2026-12-10T09:15:00Z","role":"user","text":"Check quasar_dated status."}""",
            """{"ts":"2026-12-10T09:16:00Z","role":"assistant","text":"quasar_dated confirmed healthy."}""",
        ]);

        // Meta carries a timestamp (so session has row.Started), but dialogue lines are undated -> chunk TsFrom/TsTo are null.
        const string undatedChunkId = "workstation/claude/2026-12/undated-chunk";
        WriteTranscript(undatedChunkId, [
            """{"ts":"2026-12-10T08:00:00Z","role":"meta","title":"Undated dialogue","cwd":"/work/my-app"}""",
            """{"role":"user","text":"Check quasar_undated status."}""",
            """{"role":"assistant","text":"quasar_undated has no line timestamp."}""",
        ]);

        using var index = new RawIndex(IndexDb, RawDir, null);
        index.Sync();

        var captured = new List<(string Instructions, IReadOnlyDictionary<string, string> Options)>();
        var search = new RawSearch(
            index,
            (_, _) => Task.FromResult<float[][]?>(null),
            (_, instructions, options, _) =>
            {
                captured.Add((instructions, options));
                return Task.FromResult<IReadOnlyDictionary<string, double>?>(new Dictionary<string, double> { ["o1"] = 0.95, ["none"] = 0.05 });
            },
            time: _home.Clock);

        await search.SearchRawAsync("quasar_dated", 5, CancellationToken.None);
        var (instructions, datedOpts) = captured[^1];
        Assert.Contains("[raw 2026-12-10 09:16 | workstation/claude | my-app] Dated session\n", datedOpts["o1"], StringComparison.Ordinal);
        Assert.Contains("prefer a direct answer over a newer excerpt", instructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Only when multiple excerpts directly answer", instructions, StringComparison.OrdinalIgnoreCase);

        await search.SearchRawAsync("quasar_undated", 5, CancellationToken.None);
        var undatedOpts = captured[^1].Options;
        Assert.Contains("[raw 2026-12-10 | workstation/claude | my-app] Undated dialogue\n", undatedOpts["o1"], StringComparison.Ordinal);
        Assert.DoesNotContain("08:00", undatedOpts["o1"], StringComparison.Ordinal);
    }
}
