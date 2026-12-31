using System.Text.Json;
using TacitContext.Core.Index;
using TacitContext.Core.Search;

namespace TacitContext.Core.Tests;

public sealed class RawExcerptAndLocateTests : IDisposable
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

    private static RawSearch CreateSearch(RawIndex index, TimeProvider? clock = null, Decide? decide = null) =>
        new(
            index,
            (_, _) => Task.FromResult<float[][]?>(null),
            decide ?? ((_, _, _, _) => Task.FromResult<IReadOnlyDictionary<string, double>?>(null)),
            time: clock);

    [Fact]
    public async Task Raw_search_excerpt_uses_corpus_squared_idf_to_anchor_rare_tech_term_over_common_cjk_phrases()
    {
        // Seed 24 background sessions that frequently use generic Chinese words "为什么", "问题", "设置", "打不开".
        for (var i = 1; i <= 24; i++)
        {
            WriteTranscript($"workstation/claude/2026-12/bg-{i:D2}", [
                $$"""{"ts":"2026-12-01T09:{{i:D2}}:00Z","role":"user","text":"请问为什么这个界面设置总是打不开，到底是什么问题导致的？编号 {{i}}"}""",
                """{"ts":"2026-12-01T09:00:30Z","role":"assistant","text":"常见原因包括为什么权限设置异常、缓存损坏等问题。"}""",
            ]);
        }

        // Target long chunk (~1,100 chars): rare technical term "MenuBarAgent" in the first paragraph,
        // generic high-frequency Chinese words packed at the tail (> 500 chars away).
        var targetBody =
            "检查启动配置时发现 MenuBarAgent 进程在登录态下无法拉起图标，先确认 LaunchAgent plist 路径。"
            + new string('中', 520)
            + "最后顺便复盘一下为什么设置面板打不开的通用问题，以及为什么设置总是打不开。";
        const string targetId = "workstation/claude/2026-12/target-menubar";
        WriteTranscript(targetId, [
            """{"ts":"2026-12-10T10:00:00Z","role":"meta","title":"MenuBarAgent troubleshooting","cwd":"/work/my-app"}""",
            $$"""{"ts":"2026-12-10T10:00:00Z","role":"user","text":{{JsonSerializer.Serialize(targetBody)}}}""",
        ]);

        using var index = new RawIndex(IndexDb, RawDir, null);
        index.Sync();

        var search = CreateSearch(index, _home.Clock);
        var answer = await search.SearchRawAsync("MenuBarAgent 为什么打不开设置", limit: 5, CancellationToken.None);
        var hit = Assert.Single(answer.Items, item => item.Source == targetId);

        Assert.Contains("MenuBarAgent", hit.Match, StringComparison.Ordinal);
        Assert.DoesNotContain("最后顺便复盘一下", hit.Match, StringComparison.Ordinal);
    }

    [Fact]
    public void Vocab_lookup_normalizes_case_and_latin_diacritics_without_corrupting_japanese_kana_dakuten()
    {
        WriteTranscript("workstation/claude/2026-12/norm1", [
            """{"ts":"2026-12-10T09:00:00Z","role":"user","text":"MenuBarAgent serves café latte and がぎぐ notes."}""",
        ]);
        WriteTranscript("workstation/claude/2026-12/norm2", [
            """{"ts":"2026-12-10T09:05:00Z","role":"user","text":"かきく plain kana without dakuten."}""",
        ]);

        using var index = new RawIndex(IndexDb, RawDir, null);
        index.Sync();

        var lookup = RawSearch.ExtractVocabLookupTerms("MenuBarAgent café がぎぐ 的");
        Assert.Contains("menubaragent", lookup);
        Assert.Contains("cafe", lookup);
        Assert.Contains("がぎ", lookup);
        Assert.Contains("ぎぐ", lookup);
        // Single-char CJK must NEVER be queried from raw_fts_vocab.
        Assert.DoesNotContain("的", lookup);

        var (total, freqs) = index.GetDialogueDocumentFrequencies(lookup);
        Assert.Equal(2, total);
        Assert.Equal(1, freqs["menubaragent"]);
        Assert.Equal(1, freqs["cafe"]);
        Assert.Equal(1, freqs["がぎ"]);
        Assert.Equal(1, freqs["ぎぐ"]);

        // Non-CJK normalization folds Latin diacritics, while CJK/kana stays intact.
        Assert.Equal("cafe", IndexText.NormalizeUnicode61NonCjkToken("café"));
        Assert.Equal("menubaragent", IndexText.NormalizeUnicode61NonCjkToken("MenuBarAgent"));
        var kanaTokens = IndexText.TokenizeForLexicalMatch("がぎぐ");
        Assert.Equal(["がぎ", "ぎぐ", "ぐ"], kanaTokens);
        Assert.DoesNotContain("かき", kanaTokens);
    }

    [Fact]
    public void Single_cjk_fallback_keeps_positive_tiebreak_without_outweighing_core_term()
    {
        // Even if "的" has df=0 or df=1 in vocab, single-char CJK must never outrank a core term.
        var idf = new ExcerptIdfContext(
            TotalChunks: 50,
            DialogueDocFreqs: new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["sqlite"] = 5,
                ["的"] = 1, // artificially low df in vocab; single-char CJK must ignore it
            });

        var filler = new string('x', 420);
        // Part 1 has "SQLite" alone; Part 2 has "SQLite 锁"; Part 3 has many single-char "的".
        var text = $"Part1 mentions SQLite setup. {filler} Part2 discusses SQLite 锁 contention in WAL mode. {filler} Part3 的的的的的的.";

        var excerpt = RawSearch.MatchExcerpt(text, "SQLite 锁 的", idfContext: idf);
        Assert.Contains("SQLite 锁", excerpt, StringComparison.Ordinal);

        // Core term beats standalone single-char CJK even when vocab reports tiny df for the single char.
        var text2 = $"Start has 的的的的 only. {filler} Tail mentions SQLite engine.";
        var excerpt2 = RawSearch.MatchExcerpt(text2, "SQLite 的", idfContext: idf);
        Assert.Contains("SQLite engine", excerpt2, StringComparison.Ordinal);
    }

    [Fact]
    public void Query_character_coverage_curbs_ngram_inflation_and_prefers_contiguous_cjk_phrase_over_scattered()
    {
        var filler = new string('x', 420);

        // 1. Critical regime proving BOTH squared IDF AND query-character coverage are active simultaneously:
        //    N=100, raretoken df=1 -> idf≈4.21, idf²≈17.72; 4-char CJK phrase bigrams df=5 -> idf≈2.91, idf²≈8.47.
        //    - Without squaring (linear IDF): 4.21 < 2.0 * 2.91 = 5.82 -> FAILS (CJK would win).
        //    - Without query-char coverage (3 bigrams summed): 17.72 < 3 * 8.47 = 25.41 -> FAILS (CJK would win).
        //    - With squared IDF + query-char coverage (2.0x): 17.72 > 2.0 * 8.47 = 16.94 -> RareToken wins!
        var idfRareEnglish = new ExcerptIdfContext(
            TotalChunks: 100,
            DialogueDocFreqs: new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["raretoken"] = 1,
                ["配置"] = 5,
                ["置参"] = 5,
                ["参数"] = 5,
            });
        var text1 = $"Front mentions RareToken handler. {filler} Tail mentions 配置参数 tuning.";
        var excerpt1 = RawSearch.MatchExcerpt(text1, "RareToken 配置参数", idfContext: idfRareEnglish);
        Assert.Contains("RareToken handler", excerpt1, StringComparison.Ordinal);

        // 2. Conversely, when the 4-char CJK term is genuinely rarer (df=1) than the English term (df=20), CJK wins.
        var idfRareCjk = new ExcerptIdfContext(
            TotalChunks: 100,
            DialogueDocFreqs: new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["config"] = 20,
                ["双仓"] = 1,
                ["仓同"] = 1,
                ["同步"] = 1,
            });
        var text2 = $"Front mentions config file. {filler} Tail explains 双仓同步 protocol.";
        var excerpt2 = RawSearch.MatchExcerpt(text2, "config 双仓同步", idfContext: idfRareCjk);
        Assert.Contains("双仓同步 protocol", excerpt2, StringComparison.Ordinal);

        // 3. Multi-word query with no verbatim direct match forces FindWeightedNaturalWindow / ScoreWindow:
        //    contiguous "为什么" scores at least as high as scattered "为什...什么" and wins on tighter span.
        var idfEqual = new ExcerptIdfContext(
            TotalChunks: 20,
            DialogueDocFreqs: new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["为什"] = 5,
                ["什么"] = 5,
                ["背景"] = 5,
                ["景词"] = 5,
            });
        var scatteredVsContiguous = $"前半段先提为什然后隔了很长一段文字{new string('甲', 60)}再提什么而已。{filler}后半段直接问为什么失败。";
        var excerpt3 = RawSearch.MatchExcerpt(scatteredVsContiguous, "背景词 为什么", idfContext: idfEqual);
        Assert.Contains("为什么失败", excerpt3, StringComparison.Ordinal);

        // 4. Index-free fallback still favors longer technical ASCII token over a single CJK bigram.
        var text4 = $"前半段提到了普通词语设置面板。{filler}后半段排查 MenuBarAgent 崩溃。";
        var excerpt4 = RawSearch.MatchExcerpt(text4, "MenuBarAgent 设置", idfContext: null);
        Assert.Contains("MenuBarAgent", excerpt4, StringComparison.Ordinal);
    }

    [Fact]
    public void Excerpt_snaps_to_cjk_punctuation_with_closing_quotes_respecting_bounds_and_natural_boundaries()
    {
        // Build a long spaceless Chinese paragraph with sentence-end + closing quote inside both snap windows:
        // TARGET starts at 110 + 6 + 75 + 5 = 196 -> initial window [96, 416].
        // Start snap: "第一句结束。”" sits at 110..116 (20 chars right of 96, within 24).
        // End snap: "第二句收尾！」" sits at 397..404 (12 chars left of 416, within 36).
        var lead = new string('甲', 110) + "第一句结束。”" + new string('乙', 75);
        var core = "核心锚点词TARGET";
        var tail = new string('丙', 195) + "第二句收尾！」" + new string('丁', 120);
        var paragraph = lead + core + tail;

        var excerpt = RawSearch.MatchExcerpt(paragraph, "TARGET", maxLength: 320, lead: 100, idfContext: null);
        Assert.Contains("核心锚点词TARGET", excerpt, StringComparison.Ordinal);
        Assert.StartsWith("...乙", excerpt, StringComparison.Ordinal);
        Assert.EndsWith("第二句收尾！」...", excerpt, StringComparison.Ordinal);

        // Already at a natural boundary (right after '。') must NOT shrink further.
        const string natural = "前句结束。紧接下一句内容，还有更多。";
        var naturalStart = natural.IndexOf('紧');
        Assert.Equal(naturalStart, RawSearch.SnapStart(natural, naturalStart, natural.Length));

        // Must never intrude into MustKeepStart..MustKeepEnd and never shrink past window cap (24 / 36).
        var tight = new string('甲', 40) + "，目标词" + new string('乙', 50);
        var targetPos = tight.IndexOf("目标词", StringComparison.Ordinal);
        var snappedStart = RawSearch.SnapStart(tight, start: 10, maxStart: targetPos);
        Assert.InRange(snappedStart, 10, 10 + 24);
        Assert.True(snappedStart <= targetPos);
    }

    [Fact]
    public void TranscriptChunker_cut_prefers_cjk_sentence_end_over_pause_over_space_and_absorbs_closing_quotes()
    {
        // 1. Sentence-end ('。') with closing quote ('”') outranks closer pause ('，') and ASCII space (' ').
        // Total length 167, max 100 -> target = ceil(167/2) = 84, lookback window = [59, 83].
        // Place "说完这句。”" at 65..71 (inside window) and closer pause/space at 75..83 (also inside window);
        // remainder is 96 <= 100 so exactly 2 pieces are produced.
        var line = new string('甲', 65) + "说完这句。”" + new string('乙', 4) + "继续，and more " + new string('丙', 80);
        var pieces = TranscriptChunker.Cut(line, max: 100).ToList();
        Assert.Equal(2, pieces.Count);
        Assert.EndsWith("说完这句。”", pieces[0], StringComparison.Ordinal);
        Assert.True(pieces[0].Length <= 100);
        Assert.StartsWith("乙", pieces[1], StringComparison.Ordinal);
        Assert.Equal(line, string.Concat(pieces));

        // 2. When no sentence-end is in the lookback window, pause ('，') outranks ASCII space.
        // Total length ~184, max 100 -> target = 92, lookback window = [67, 91].
        var pauseLine = new string('甲', 75) + "停顿，" + "abc def " + new string('丙', 90);
        var pausePieces = TranscriptChunker.Cut(pauseLine, max: 100).ToList();
        Assert.Equal(2, pausePieces.Count);
        Assert.EndsWith("停顿，", pausePieces[0], StringComparison.Ordinal);
        Assert.StartsWith("abc def ", pausePieces[1], StringComparison.Ordinal);

        // 3. Pure English still cuts cleanly at ASCII space.
        var engLine = string.Join(' ', Enumerable.Range(1, 30).Select(i => $"token{i:D2}"));
        var engPieces = TranscriptChunker.Cut(engLine, max: 80).ToList();
        Assert.All(engPieces, p => Assert.True(p.Length <= 80));
        Assert.Equal(engLine.Split(' '), string.Join(' ', engPieces).Split(' '));

        // 4. Closing quote absorption never exceeds max.
        // Total length 199, max 100 -> target = 100; '。' is at index 99 (end=100 == max), so '”' at 100 must NOT be absorbed.
        var capLine = new string('甲', 99) + "。”" + new string('乙', 98);
        var capPieces = TranscriptChunker.Cut(capLine, max: 100).ToList();
        Assert.All(capPieces, p => Assert.True(p.Length <= 100));
        Assert.EndsWith("。", capPieces[0], StringComparison.Ordinal);
        Assert.StartsWith("”", capPieces[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Raw_find_excludes_context_prefix_column_while_raw_search_decision_options_keep_it()
    {
        // Turn 1 ends with unique token "alpha_prev_tail"; Turn 2 is a short follow-up (<=60 chars) that starts a new
        // chunk and carries Turn 1's compact tail into context_prefix.
        const string id = "workstation/claude/2026-12/carry-tail";
        var pad = new string('p', 1180);
        WriteTranscript(id, [
            """{"ts":"2026-12-10T09:00:00Z","role":"meta","title":"Carry test","cwd":"/work/my-app"}""",
            """{"ts":"2026-12-10T09:00:00Z","role":"user","text":"Explain the first pipeline step."}""",
            $$"""{"ts":"2026-12-10T09:01:00Z","role":"assistant","text":"{{pad}} ending with alpha_prev_tail marker."}""",
            """{"ts":"2026-12-10T09:02:00Z","role":"user","text":"What about beta_next_step?"}""",
            """{"ts":"2026-12-10T09:03:00Z","role":"assistant","text":"The beta_next_step runs independently."}""",
        ]);

        using var index = new RawIndex(IndexDb, RawDir, null);
        index.Sync();

        Dictionary<string, string>? seenOptions = null;
        var search = CreateSearch(index, _home.Clock, decide: (_, _, options, _) =>
        {
            seenOptions = new Dictionary<string, string>(options, StringComparer.Ordinal);
            var probs = new Dictionary<string, double>(StringComparer.Ordinal) { ["none"] = 0.05 };
            foreach (var key in options.Keys.Where(k => k != "none"))
                probs[key] = 0.9 / Math.Max(1, options.Count - 1);
            return Task.FromResult<IReadOnlyDictionary<string, double>?>(probs);
        });

        // 1. Single-clause raw find on alpha_prev_tail matches ONLY chunk 0 (sessionHits == 1, not inflated to 2).
        var singleFind = search.FindRaw("alpha_prev_tail");
        var singleHit = Assert.Single(singleFind.Items);
        Assert.Equal(1, singleHit.SessionHits);
        Assert.DoesNotContain("assistant: …", singleHit.Match, StringComparison.Ordinal);

        // 2. Multi-clause AND combining carry-tail word + Turn 2 word must NOT match chunk 1 (outer parens guard context column).
        Assert.Empty(search.FindRaw("alpha_prev_tail beta_next_step").Items);

        // 3. Multi-clause OR must NOT match chunk 1 via context_prefix when only Turn 1 has alpha_prev_tail and neither has gamma_none.
        var orFind = search.FindRaw("alpha_prev_tail gamma_none", options: new RawFindOptions(Any: true));
        Assert.Equal(1, Assert.Single(orFind.Items).SessionHits);

        // 4. Raw search still gives the decision model the synthetic context_prefix in RawOption, while Match: card hides it.
        var semantic = await search.SearchRawAsync("beta_next_step", limit: 5, CancellationToken.None);
        Assert.NotNull(seenOptions);
        Assert.Contains(seenOptions!.Values, opt => opt.Contains("alpha_prev_tail", StringComparison.Ordinal) && opt.Contains("beta_next_step", StringComparison.Ordinal));
        var card = Assert.Single(semantic.Items);
        Assert.DoesNotContain("alpha_prev_tail", card.Match, StringComparison.Ordinal);
        Assert.DoesNotContain("assistant: …", card.Match, StringComparison.Ordinal);
    }

    [Fact]
    public void Raw_locate_scans_jsonl_turns_directly_with_shortest_line_span_no_prefix_or_header_leak_and_zero_sync_lag()
    {
        const string id = "workstation/claude/2026-12/locate-turns";
        var longHead = "Oversized single line part one mentions zebra_start. " + new string('a', 1500);
        var longTail = " Part two on the exact same line mentions zebra_end.";
        WriteTranscript(id, [
            """{"ts":"2026-12-10T09:00:00Z","role":"meta","title":"HeaderOnlyTitle","cwd":"/work/CwdOnlyProject"}""",
            // Line 2: leading tool-only Turn 1
            """{"ts":"2026-12-10T09:00:05Z","role":"tool","summary":"Bash: bootstrap_leading_tool --init"}""",
            // Lines 3..6: Turn 2 (multi-line with tool + huge line)
            """{"ts":"2026-12-10T09:01:00Z","role":"user","text":"Check café latte and \"中文ABC测试\" plus carry_anchor_tail."}""",
            """{"ts":"2026-12-10T09:01:10Z","role":"tool","summary":"Bash: rg tool_only_marker src/"}""",
            $$"""{"ts":"2026-12-10T09:01:20Z","role":"assistant","text":{{JsonSerializer.Serialize(longHead + longTail)}}}""",
            """{"ts":"2026-12-10T09:01:30Z","role":"assistant","text":"Final line of turn 2 mentions zebra_start and zebra_end together."}""",
            // Lines 7..8: Turn 3 (short follow-up that would inherit carry_anchor_tail in chunker)
            """{"ts":"2026-12-11T10:00:00Z","role":"user","text":"What next?"}""",
            """{"ts":"2026-12-11T10:01:00Z","role":"assistant","text":"Turn 3 discusses migration_plan only."}""",
        ]);

        // Intentionally DO NOT call index.Sync() first -> canonical ID must locate directly from disk with zero sync lag.
        using var index = new RawIndex(IndexDb, RawDir, null);
        var search = CreateSearch(index, _home.Clock);

        // 1. Header/cwd-only words never produce false hits in raw locate.
        Assert.Empty(search.LocateRaw(id, "CwdOnlyProject").Items);
        Assert.Empty(search.LocateRaw(id, "HeaderOnlyTitle").Items);

        // 2. Leading tool-only Turn 1 is preserved and outputs [1 tool] + Tool: line.
        var leadingTool = Assert.Single(search.LocateRaw(id, "bootstrap_leading_tool").Items);
        Assert.Equal((2, 2), (leadingTool.LineFrom, leadingTool.LineTo));
        Assert.Equal("[1 tool]", leadingTool.Match);
        Assert.Equal("Bash: bootstrap_leading_tool --init", leadingTool.MatchedTool);

        // 3. Tool-only hit inside Turn 2 (Line 4) outputs #L4-4, [1 tool], and Tool:.
        var midTool = Assert.Single(search.LocateRaw(id, "tool_only_marker").Items);
        Assert.Equal((4, 4), (midTool.LineFrom, midTool.LineTo));
        Assert.Equal("[1 tool]", midTool.Match);
        Assert.Equal("Bash: rg tool_only_marker src/", midTool.MatchedTool);

        // 4. Oversized line + repeated hit inside Turn 2 emits ONLY 1 hit for Turn 2, choosing the shortest covering span (#L5-5 vs #L6-6 -> tie goes to earlier #L5-5).
        var andHit = Assert.Single(search.LocateRaw(id, "zebra_start zebra_end").Items);
        Assert.Equal((5, 5), (andHit.LineFrom, andHit.LineTo));

        // 5. Cross-turn AND never false-matches words from different turns (Turn 2 zebra_start + Turn 3 migration_plan).
        Assert.Empty(search.LocateRaw(id, "zebra_start migration_plan").Items);

        // 6. Short follow-up Turn 3 never inherits Turn 2's carry_anchor_tail.
        var carryHits = search.LocateRaw(id, "carry_anchor_tail").Items;
        var carryHit = Assert.Single(carryHits);
        Assert.Equal((3, 3), (carryHit.LineFrom, carryHit.LineTo));

        // 7. Mixed CJK + Latin quoted phrase enforces contiguity; Latin diacritics fold; prefix* works.
        Assert.Single(search.LocateRaw(id, "\"中文ABC测试\"").Items);
        Assert.Empty(search.LocateRaw(id, "\"中文测试\"").Items);
        Assert.Single(search.LocateRaw(id, "cafe").Items);
        var prefixHit = Assert.Single(search.LocateRaw(id, "migrat*").Items);
        Assert.Equal((8, 8), (prefixHit.LineFrom, prefixHit.LineTo));
        Assert.Equal("2026-12-11", prefixHit.Date);

        // 8. OR (--any) chooses shortest span covering the MOST distinct clauses in Turn 2 (Line 5 covers both zebra_start & zebra_end).
        var orTurn2 = search.LocateRaw(id, "zebra_start zebra_end carry_anchor_tail", any: true).Items;
        var orHit = Assert.Single(orTurn2);
        // Turn 2 covers all 3 clauses across lines 3..5 (span 2) vs 3..6 (span 3) -> chooses 3..5.
        Assert.Equal((3, 5), (orHit.LineFrom, orHit.LineTo));

        // 9. Deleted on disk after Sync returns 404 (ContextNotFound), never 500.
        index.Sync();
        File.Delete(Path.Combine(RawDir, id + ".jsonl"));
        var ex = Assert.Throws<TacitException>(() => search.LocateRaw(id, "zebra_start"));
        Assert.Equal(TacitError.ContextNotFound, ex.Error);
    }

    [Fact]
    public void Raw_locate_short_session_bm25_uses_positive_idf_without_inversion()
    {
        // 2-turn session where BOTH turns contain "lock" (df == N == 2).
        // Classical BM25 IDF would go negative and invert ranking; positive Lucene IDF must rank the denser dialogue turn first.
        const string id = "workstation/claude/2026-12/short-bm25";
        WriteTranscript(id, [
            """{"ts":"2026-12-10T09:00:00Z","role":"user","text":"Check lock once."}""",
            """{"ts":"2026-12-10T09:00:10Z","role":"tool","summary":"Bash: rg lock src/"}""",
            """{"ts":"2026-12-10T09:01:00Z","role":"user","text":"Fix lock lock lock lock in dialogue!"}""",
            """{"ts":"2026-12-10T09:01:10Z","role":"assistant","text":"Resolved lock lock contention."}""",
        ]);

        using var index = new RawIndex(IndexDb, RawDir, null);
        var search = CreateSearch(index, _home.Clock);

        var byRelevance = search.LocateRaw(id, "lock", sort: "relevance");
        Assert.Equal(2, byRelevance.Items.Count);
        Assert.Equal(3, byRelevance.Items[0].LineFrom);
        Assert.Equal(1, byRelevance.Items[1].LineFrom);

        var byLines = search.LocateRaw(id, "lock", sort: "lines");
        Assert.Equal(1, byLines.Items[0].LineFrom);
        Assert.Equal(3, byLines.Items[1].LineFrom);
    }

    [Fact]
    public void Raw_locate_surfaces_tool_for_role_word_avoids_cross_line_phrase_bm25_and_keeps_nested_phrase_intact()
    {
        // 1. Query "hello user" where "user" only appears in the tool summary (dialogue is "hello world", role is "user").
        //    BuildSpanContent must NOT leak "user: " into spanDialogue, so Tool: is preserved.
        const string roleId = "workstation/claude/2026-12/role-tool";
        WriteTranscript(roleId, [
            """{"ts":"2026-12-10T09:00:00Z","role":"user","text":"hello world"}""",
            """{"ts":"2026-12-10T09:00:05Z","role":"tool","summary":"Bash: check user permissions"}""",
        ]);

        // 2. Quoted phrase "SQLite lock" across two turns: Turn 1 has 1 real phrase hit + a false cross-line boundary
        //    ("...SQLite" / "lock..."), Turn 2 has 2 real phrase hits -> Turn 2 must outrank Turn 1 under --sort relevance.
        const string boundaryId = "workstation/claude/2026-12/cross-line-bm25";
        WriteTranscript(boundaryId, [
            """{"ts":"2026-12-10T09:00:00Z","role":"user","text":"SQLite lock happened once here. Also ends with SQLite"}""",
            """{"ts":"2026-12-10T09:00:05Z","role":"assistant","text":"lock starts the next line, then ends with SQLite"}""",
            """{"ts":"2026-12-10T09:00:10Z","role":"assistant","text":"lock starts yet another line."}""",
            """{"ts":"2026-12-10T09:01:00Z","role":"user","text":"Real SQLite lock and another SQLite lock inside one line."}""",
            """{"ts":"2026-12-10T09:01:05Z","role":"assistant","text":"Confirmed both occurrences."}""",
        ]);

        using var index = new RawIndex(IndexDb, RawDir, null);
        var search = CreateSearch(index, _home.Clock);

        var roleHit = Assert.Single(search.LocateRaw(roleId, "hello user").Items);
        Assert.Equal((1, 2), (roleHit.LineFrom, roleHit.LineTo));
        Assert.Equal("Bash: check user permissions", roleHit.MatchedTool);

        var ranked = search.LocateRaw(boundaryId, "\"SQLite lock\"", sort: "relevance");
        Assert.Equal(2, ranked.Items.Count);
        Assert.Equal(4, ranked.Items[0].LineFrom);
        Assert.Equal(1, ranked.Items[1].LineFrom);

        // 3. Nested overlapping clauses ("database lock timeout" + "lock") must keep the full outer phrase in MatchExcerpt.
        var nestedQuery = IndexText.ForFind("\"database lock timeout\" lock")!;
        var nestedText = new string('a', 120) + " database lock timeout " + new string('b', 20) + " tail words " + new string('c', 220);
        var nestedExcerpt = RawSearch.MatchExcerpt(nestedText, "\"database lock timeout\" lock", maxLength: 60, lead: 25, findClauses: nestedQuery.Clauses);
        Assert.Contains("database lock timeout", nestedExcerpt, StringComparison.Ordinal);
    }
}
