using TacitContext.Core.Search;

namespace TacitContext.Core.Tests;

public sealed class RawDecisionPoolTests : IDisposable
{
    private readonly TestHome _home = new();

    public void Dispose() => _home.Dispose();

    private string ContextDir => _home.PathFor("context");
    private string RawDir => _home.PathFor("raw");
    private string IndexDb => _home.PathFor("cache/index.db");

    private void WriteTranscript(string id, IEnumerable<string> lines)
    {
        var path = Path.Combine(RawDir, id + ".jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Join('\n', lines) + "\n");
    }

    private static List<string> MakeMultiChunkTranscript(string title, string topicToken, int turns, int fillerChars = 1100, string day = "2026-12-10")
    {
        var lines = new List<string>
        {
            $$"""{"ts":"{{day}}T09:00:00Z","role":"meta","title":"{{title}}","cwd":"/work/my-app"}""",
        };
        for (var i = 0; i < turns; i++)
        {
            var minute = (i * 2) % 60;
            var hour = 9 + ((i * 2) / 60);
            lines.Add($$"""{"ts":"{{day}}T{{hour:00}}:{{minute:00}}:00Z","role":"user","text":"Turn {{i}} discussing {{topicToken}} details."}""");
            lines.Add($$"""{"ts":"{{day}}T{{hour:00}}:{{minute + 1:00}}:00Z","role":"assistant","text":"Analysis for {{topicToken}} turn {{i}}: {{new string('a', fillerChars)}}"}""");
        }
        return lines;
    }

    [Fact]
    public async Task SearchRaw_caps_per_session_chunks_in_both_fts_and_vector_channels()
    {
        const string longId = "workstation/claude/2026-12/long-session";
        const string peerA = "workstation/claude/2026-12/peer-alpha";
        const string peerB = "workstation/claude/2026-12/peer-beta";

        WriteTranscript(longId, MakeMultiChunkTranscript("Long session", "monopoly_token", turns: 6));
        WriteTranscript(peerA, [
            """{"ts":"2026-12-11T09:00:00Z","role":"meta","title":"Peer A","cwd":"/work/my-app"}""",
            """{"ts":"2026-12-11T09:00:00Z","role":"user","text":"Check monopoly_token on peer A."}""",
            """{"ts":"2026-12-11T09:00:30Z","role":"tool","summary":"Bash: dotnet test --filter PeerA"}""",
            """{"ts":"2026-12-11T09:01:00Z","role":"assistant","text":"Resolved peer A."}""",
        ]);
        WriteTranscript(peerB, [
            """{"ts":"2026-12-12T09:00:00Z","role":"meta","title":"Peer B","cwd":"/work/my-app"}""",
            """{"ts":"2026-12-12T09:00:00Z","role":"user","text":"Check monopoly_token on peer B."}""",
            """{"ts":"2026-12-12T09:01:00Z","role":"assistant","text":"Resolved peer B."}""",
        ]);

        using var index = new RawIndex(IndexDb, RawDir, "stub-embed");
        index.Sync();

        // Give long-session chunks higher vector similarity than peers so without per-session cap they would fill LIMIT 5.
        await index.FillVectorsAsync((texts, _) => Task.FromResult<float[][]?>(texts.Select(t =>
            t.Contains("Long session", StringComparison.Ordinal) || t.Contains("Analysis for monopoly_token", StringComparison.Ordinal)
                ? new[] { 1.0f, 0.0f }
                : new[] { 0.8f, 0.6f }).ToArray()), CancellationToken.None);

        // FTS-only channel cap: candidates=5 must keep <=3 chunks from longId and still include both peers.
        var ftsHits = index.SearchRaw("monopoly_token", vector: null, new RawFilter(), candidates: 5);
        Assert.True(ftsHits.Count(h => h.Source == longId) <= 3);
        Assert.Contains(ftsHits, h => h.Source == peerA);
        Assert.Contains(ftsHits, h => h.Source == peerB);

        // ToolText is preserved on returned ChunkHits for downstream RawOption digest construction.
        var peerAHit = Assert.Single(ftsHits, h => h.Source == peerA);
        Assert.Equal("Bash: dotnet test --filter PeerA", peerAHit.ToolText);

        // Vector-only channel cap: query has no FTS hit, so recall comes purely from NearestRaw.
        var vecHits = index.SearchRaw("zzzz_unmatched_fts_term", vector: [1.0f, 0.0f], new RawFilter(), candidates: 5);
        Assert.True(vecHits.Count(h => h.Source == longId) <= 3);
        Assert.Contains(vecHits, h => h.Source == peerA);
        Assert.Contains(vecHits, h => h.Source == peerB);
    }

    [Fact]
    public void SelectRawPoolCandidates_reserves_distinct_sessions_expands_non_overlapping_second_chunks_and_backfills()
    {
        // Case 1: 20 sessions, first 10 have 3 non-overlapping chunks each; pool=24, reserve=16, maxPerSession=2.
        var hits = new List<RawSearch.PoolCandidate>();
        var rrf = 1.0;
        long nextId = 1;
        for (var s = 1; s <= 10; s++)
        {
            var src = $"workstation/claude/2026-12/s{s:00}";
            hits.Add(new RawSearch.PoolCandidate(nextId++, src, 0, 1, 10, rrf -= 0.001));
            hits.Add(new RawSearch.PoolCandidate(nextId++, src, 1, 20, 30, rrf -= 0.001));
            hits.Add(new RawSearch.PoolCandidate(nextId++, src, 2, 40, 50, rrf -= 0.001));
        }
        for (var s = 11; s <= 20; s++)
        {
            var src = $"workstation/claude/2026-12/s{s:00}";
            hits.Add(new RawSearch.PoolCandidate(nextId++, src, 0, 1, 10, rrf -= 0.001));
        }

        var pool = RawSearch.SelectRawPoolCandidates(hits, poolSize: 24, reserveSessions: 16, maxPerSession: 2);
        Assert.Equal(24, pool.Count);
        var distinctSessions = pool.Select(h => h.Source).Distinct(StringComparer.Ordinal).Count();
        Assert.Equal(16, distinctSessions);
        Assert.All(pool.GroupBy(h => h.Source), g => Assert.True(g.Count() <= 2));

        // Output preserves original RRF ordering.
        for (var i = 1; i < pool.Count; i++)
            Assert.True(pool[i - 1].Rrf >= pool[i].Rrf);

        // Case 2: Strong overlap rejects second chunks and Phase C backfills with additional distinct sessions.
        var overlapHits = new List<RawSearch.PoolCandidate>();
        rrf = 1.0;
        for (var s = 1; s <= 16; s++)
        {
            var src = $"workstation/claude/2026-12/ov{s:00}";
            overlapHits.Add(new RawSearch.PoolCandidate(nextId++, src, 0, 10, 20, rrf -= 0.001));
            if (s <= 2)
            {
                // Borderline touch at line 20: overlap=1 out of 11 (< 50%), allowed.
                overlapHits.Add(new RawSearch.PoolCandidate(nextId++, src, 1, 20, 30, rrf -= 0.001));
            }
            else
            {
                // Overlap [15..20] = 6 lines out of 11 (>= 50%), strongly overlapping -> rejected.
                overlapHits.Add(new RawSearch.PoolCandidate(nextId++, src, 1, 15, 25, rrf -= 0.001));
            }
        }
        for (var s = 17; s <= 20; s++)
            overlapHits.Add(new RawSearch.PoolCandidate(nextId++, $"workstation/claude/2026-12/ov{s:00}", 0, 1, 10, rrf -= 0.001));

        var overlapPool = RawSearch.SelectRawPoolCandidates(overlapHits, poolSize: 24, reserveSessions: 16, maxPerSession: 2);
        // 16 reserved + 2 non-overlapping 2nd chunks + 4 backfilled distinct sessions = 22.
        Assert.Equal(22, overlapPool.Count);
        Assert.Equal(20, overlapPool.Select(h => h.Source).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(2, overlapPool.Count(h => h.Source == "workstation/claude/2026-12/ov01"));
        Assert.Equal(2, overlapPool.Count(h => h.Source == "workstation/claude/2026-12/ov02"));
        Assert.Equal(1, overlapPool.Count(h => h.Source == "workstation/claude/2026-12/ov03"));
    }

    [Fact]
    public async Task SearchRaw_sums_same_session_softmax_probabilities_attaches_secondary_range_and_dedupes_on_degrade()
    {
        const string sessionA = "workstation/claude/2026-12/session-a";
        const string sessionB = "workstation/claude/2026-12/session-b";

        WriteTranscript(sessionA, MakeMultiChunkTranscript("Session A deep conclusion", "merge_target", turns: 2, fillerChars: 1300, day: "2026-12-10"));
        WriteTranscript(sessionB, [
            """{"ts":"2026-12-11T09:00:00Z","role":"meta","title":"Session B single mention","cwd":"/work/my-app"}""",
            """{"ts":"2026-12-11T09:00:00Z","role":"user","text":"Quick merge_target question"}""",
            """{"ts":"2026-12-11T09:01:00Z","role":"assistant","text":"Short merge_target answer."}""",
        ]);

        using var index = new RawIndex(IndexDb, RawDir, null);
        index.Sync();

        // Assign probabilities: session A chunk 0 = 0.38, session A chunk 1 = 0.32 (sum = 0.70), session B = 0.45.
        Decide splitDecision = (_, _, options, _) =>
        {
            var probs = new Dictionary<string, double>(StringComparer.Ordinal) { ["none"] = 0.05 };
            var aSeen = 0;
            foreach (var (key, text) in options)
            {
                if (key == "none")
                    continue;
                if (text.Contains("Session A deep conclusion", StringComparison.Ordinal))
                    probs[key] = aSeen++ == 0 ? 0.38 : 0.32;
                else if (text.Contains("Session B single mention", StringComparison.Ordinal))
                    probs[key] = 0.45;
            }
            return Task.FromResult<IReadOnlyDictionary<string, double>?>(probs);
        };

        var search = new RawSearch(index, (_, _) => Task.FromResult<float[][]?>(null), splitDecision, time: _home.Clock);
        var answer = await search.SearchRawAsync("merge_target", limit: 5, CancellationToken.None);

        Assert.Equal(2, answer.Items.Count);
        Assert.Equal(2, answer.TotalMatches);

        // Session A ranks #1 via summed probability 0.70 > 0.45, keeps 0.38 chunk as primary, attaches 0.32 chunk as SecondaryRange.
        var first = answer.Items[0];
        Assert.Equal(sessionA, first.Source);
        Assert.Equal(0.70, first.Probability!.Value, precision: 6);
        Assert.NotNull(first.SecondaryRange);
        Assert.NotEqual((first.LineFrom, first.LineTo), (first.SecondaryRange!.LineFrom, first.SecondaryRange.LineTo));

        var second = answer.Items[1];
        Assert.Equal(sessionB, second.Source);
        Assert.Equal(0.45, second.Probability!.Value, precision: 6);
        Assert.Null(second.SecondaryRange);

        var rendered = answer.Render();
        Assert.Contains("70%", rendered, StringComparison.Ordinal);
        Assert.Contains($"   Also: {RawSearch.FormatLineRange(first.SecondaryRange!)}", rendered, StringComparison.Ordinal);
        Assert.Contains("45%", rendered, StringComparison.Ordinal);

        // Secondary chunk below 0.05 threshold contributes to total probability but does not emit SecondaryRange or "Also:".
        Decide weakSecondDecision = (_, _, options, _) =>
        {
            var probs = new Dictionary<string, double>(StringComparer.Ordinal) { ["none"] = 0.10 };
            var aSeen = 0;
            foreach (var (key, text) in options)
            {
                if (key == "none")
                    continue;
                if (text.Contains("Session A deep conclusion", StringComparison.Ordinal))
                    probs[key] = aSeen++ == 0 ? 0.38 : 0.04;
            }
            return Task.FromResult<IReadOnlyDictionary<string, double>?>(probs);
        };

        var weakSearch = new RawSearch(index, (_, _) => Task.FromResult<float[][]?>(null), weakSecondDecision, time: _home.Clock);
        var weakAnswer = await weakSearch.SearchRawAsync("merge_target", limit: 5, CancellationToken.None);
        var weakItem = Assert.Single(weakAnswer.Items);
        Assert.Equal(0.42, weakItem.Probability!.Value, precision: 6);
        Assert.Null(weakItem.SecondaryRange);
        Assert.DoesNotContain("Also:", weakAnswer.Render(), StringComparison.Ordinal);

        // Degraded path (decision model unavailable) deduplicates by session so no duplicate cards appear.
        var degradedSearch = new RawSearch(
            index,
            (_, _) => Task.FromResult<float[][]?>(null),
            (_, _, _, _) => Task.FromResult<IReadOnlyDictionary<string, double>?>(null),
            time: _home.Clock);
        var degraded = await degradedSearch.SearchRawAsync("merge_target", limit: 5, CancellationToken.None);
        Assert.Equal(2, degraded.Items.Count);
        Assert.Equal(2, degraded.Items.Select(i => i.Source).Distinct(StringComparer.Ordinal).Count());
        Assert.Contains(RawSearch.Unranked, degraded.Notes);
    }

    [Fact]
    public void MergeRawDecisions_formats_single_line_secondary_range_without_dash()
    {
        var items = new List<RawSearchItem>
        {
            new("m/c/2026-12/s1", 10, 20, "2026-12-10", "my-app", "Title", "match a", null, "chunk a", "m", "c"),
            new("m/c/2026-12/s1", 42, 42, "2026-12-10", "my-app", "Title", "match b", null, "chunk b", "m", "c"),
        };
        var probs = new Dictionary<string, double>(StringComparer.Ordinal) { ["o1"] = 0.50, ["o2"] = 0.15, ["none"] = 0.05 };
        var merged = RawSearch.MergeRawDecisions(items, probs);
        var item = Assert.Single(merged);
        Assert.Equal(new RawLineRange(42, 42), item.SecondaryRange);
        var rendered = new RawSearchAnswer(merged, merged.Count, []).Render();
        Assert.Contains("   Also: #L42\n", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("#L42-42", rendered, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RawOption_includes_chunk_level_date_and_compact_bounded_tool_digest_without_polluting_match()
    {
        const string sessionId = "workstation/claude/2026-12/tool-digest-session";
        WriteTranscript(sessionId, [
            """{"ts":"2026-12-08T09:00:00Z","role":"meta","title":"Build pipeline fix","cwd":"/work/my-app"}""",
            """{"ts":"2026-12-08T09:00:00Z","role":"user","text":"Investigate build_digest_marker failure in first turn."}""",
            """{"ts":"2026-12-08T09:00:10Z","role":"tool","summary":"Edit: src/SearchIndex.cs"}""",
            """{"ts":"2026-12-08T09:00:12Z","role":"tool","summary":"Bash: dotnet test tests/TacitContext.Core.Tests --filter SearchIndex"}""",
            """{"ts":"2026-12-08T09:00:15Z","role":"assistant","text":"First turn done."}""",
            """{"ts":"2026-12-08T09:01:00Z","role":"user","text":"Also run the linter and inspect extra files."}""",
            """{"ts":"2026-12-08T09:01:05Z","role":"tool","summary":"Bash: dotnet format --verify-no-changes TacitContext.slnx"}""",
            """{"ts":"2026-12-08T09:01:08Z","role":"tool","summary":"Edit: src/ContextSearch.cs"}""",
            """{"ts":"2026-12-08T09:01:10Z","role":"tool","summary":"Bash: git diff --stat 🚀"}""",
            """{"ts":"2026-12-08T09:01:20Z","role":"assistant","text":"Second turn done."}""",
            $$"""{"ts":"2026-12-12T18:00:00Z","role":"user","text":"Later unrelated day: {{new string('z', 1400)}}"}""",
            """{"ts":"2026-12-12T18:01:00Z","role":"assistant","text":"Unrelated later reply."}""",
        ]);

        using var index = new RawIndex(IndexDb, RawDir, null);
        index.Sync();

        IReadOnlyDictionary<string, string>? capturedOptions = null;
        Decide captureDecision = (_, _, options, _) =>
        {
            capturedOptions = options;
            return Task.FromResult<IReadOnlyDictionary<string, double>?>(
                new Dictionary<string, double>(StringComparer.Ordinal) { ["o1"] = 0.90, ["none"] = 0.05 });
        };

        var search = new RawSearch(index, (_, _) => Task.FromResult<float[][]?>(null), captureDecision, time: _home.Clock);
        var answer = await search.SearchRawAsync("build_digest_marker", limit: 5, CancellationToken.None);

        Assert.NotNull(capturedOptions);
        var optionText = capturedOptions!["o1"];

        // Header carries the chunk's own date (2026-12-08), not the session's later 2026-12-12 end date.
        var headerLine = optionText.Split('\n')[0];
        Assert.Contains("2026-12-08", headerLine, StringComparison.Ordinal);
        Assert.DoesNotContain("2026-12-12", headerLine, StringComparison.Ordinal);

        // First [2 tools] placeholder is replaced with a compact [tools: ...] digest <= 160 chars;
        // subsequent [3 tools] placeholder stays unexpanded to prevent duplicate bloat.
        var digestStart = optionText.IndexOf("[tools: ", StringComparison.Ordinal);
        Assert.True(digestStart >= 0, $"Expected compact tool digest in RawOption:\n{optionText}");
        var digestEnd = optionText.IndexOf(']', digestStart);
        Assert.True(digestEnd > digestStart);
        var digest = optionText[digestStart..(digestEnd + 1)];
        Assert.True(digest.Length <= RawSearch.MaxToolDigestLength, $"Digest length {digest.Length} exceeded {RawSearch.MaxToolDigestLength}: {digest}");
        Assert.Contains("Edit: src/SearchIndex.cs", digest, StringComparison.Ordinal);
        Assert.Contains("more)", digest, StringComparison.Ordinal);
        Assert.Equal(digestStart, optionText.LastIndexOf("[tools: ", StringComparison.Ordinal));
        Assert.Contains("[3 tools]", optionText, StringComparison.Ordinal);

        // Card Match display is never polluted by [tools: ...].
        var item = Assert.Single(answer.Items);
        Assert.DoesNotContain("[tools: ", item.Match, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatOptionChunkText_appends_when_placeholder_missing_and_truncates_surrogate_safely()
    {
        var emojiHeavy = "Bash: " + new string('x', 142) + "🚀" + new string('y', 40);
        var formatted = RawSearch.FormatOptionChunkText("user: run it\nassistant: done", emojiHeavy);
        var lines = formatted.Split('\n');
        var digestLine = lines[^1];
        Assert.StartsWith("[tools: ", digestLine, StringComparison.Ordinal);
        Assert.EndsWith("]", digestLine, StringComparison.Ordinal);
        Assert.True(digestLine.Length <= RawSearch.MaxToolDigestLength);

        // Ensure no unpaired UTF-16 surrogates remain after truncation.
        for (var i = 0; i < digestLine.Length; i++)
        {
            if (char.IsHighSurrogate(digestLine[i]))
                Assert.True(i + 1 < digestLine.Length && char.IsLowSurrogate(digestLine[i + 1]));
            else if (char.IsLowSurrogate(digestLine[i]))
                Assert.True(i > 0 && char.IsHighSurrogate(digestLine[i - 1]));
        }

        Assert.Equal("plain text", RawSearch.FormatOptionChunkText("plain text", null));
        Assert.Equal("plain text", RawSearch.FormatOptionChunkText("plain text", "   "));

        // First entry exceeding 160 chars with additional entries still honors the 160-char cap and keeps (+N more).
        var longFirstWithMore = "Bash: " + new string('a', 180) + "\nEdit: src/Other.cs\nRead: README.md";
        var truncatedMulti = RawSearch.FormatOptionChunkText("user: test\n[3 tools]\nassistant: ok", longFirstWithMore);
        var digestLineMulti = truncatedMulti.Split('\n')[1];
        Assert.StartsWith("[tools: ", digestLineMulti, StringComparison.Ordinal);
        Assert.EndsWith(" (+2 more)]", digestLineMulti, StringComparison.Ordinal);
        Assert.Contains("… (+2 more)]", digestLineMulti, StringComparison.Ordinal);
        Assert.True(digestLineMulti.Length <= RawSearch.MaxToolDigestLength);

        // Multiple short entries that all fit omit (+N more).
        var allFit = RawSearch.FormatOptionChunkText("[2 tools]", "Edit: a.cs\nBash: dotnet test");
        Assert.Equal("[tools: Edit: a.cs; Bash: dotnet test]", allFit);

        // Inline mention of [2 tools] in dialogue text stays untouched; only the standalone placeholder line is replaced.
        var inlineMention = "user: why did it render [2 tools] in logs?\n[2 tools]\nassistant: because of folding.";
        var anchored = RawSearch.FormatOptionChunkText(inlineMention, "Edit: a.cs\nBash: dotnet test");
        Assert.Contains("user: why did it render [2 tools] in logs?", anchored, StringComparison.Ordinal);
        Assert.Contains("\n[tools: Edit: a.cs; Bash: dotnet test]\n", anchored, StringComparison.Ordinal);
    }

    [Fact]
    public void MergeRawDecisions_omits_duplicate_secondary_range_and_filters_non_finite_probabilities()
    {
        var items = new List<RawSearchItem>
        {
            new("m/c/2026-12/same-span", 20, 20, "2026-12-10", "my-app", "Same", "part 1", null, "chunk 1", "m", "c"),
            new("m/c/2026-12/same-span", 20, 20, "2026-12-10", "my-app", "Same", "part 2", null, "chunk 2", "m", "c"),
            new("m/c/2026-12/nan-session", 1, 5, "2026-12-10", "my-app", "Bad", "nan", null, "chunk 3", "m", "c"),
            new("m/c/2026-12/inf-session", 1, 5, "2026-12-10", "my-app", "Inf", "inf", null, "chunk 4", "m", "c"),
        };
        var probs = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["o1"] = 0.40,
            ["o2"] = 0.25,
            ["o3"] = double.NaN,
            ["o4"] = double.PositiveInfinity,
            ["none"] = 0.05,
        };

        var merged = RawSearch.MergeRawDecisions(items, probs);
        var item = Assert.Single(merged);
        Assert.Equal("m/c/2026-12/same-span", item.Source);
        Assert.Equal(0.65, item.Probability!.Value, precision: 6);
        Assert.Null(item.SecondaryRange);
    }

    [Fact]
    public async Task SearchRaw_steep_rrf_prevents_deep_dual_channel_tail_from_outranking_single_channel_top1()
    {
        // Semantic top-1 session has zero lexical match for "common_term".
        // 24 semantic-only sessions occupy vector ranks 2..25 (no lexical match), pushing 30 dual-channel
        // distractors containing "common_term" into vector ranks 26..55 (while occupying FTS ranks 1..30).
        // With k=15, single-channel rank 1 (1/16 = 0.0625) outranks most deep dual-channel distractors and stays
        // well inside Reserve=16; with k=60, all 30 dual-channel distractors would outrank it (rank >= 31).
        const string semanticTop1 = "workstation/claude/2026-12/semantic-top1";
        WriteTranscript(semanticTop1, [
            """{"ts":"2026-12-10T09:00:00Z","role":"meta","title":"Semantic winner","cwd":"/work/my-app"}""",
            """{"ts":"2026-12-10T09:00:00Z","role":"user","text":"Completely paraphrased preference question."}""",
            """{"ts":"2026-12-10T09:01:00Z","role":"assistant","text":"Distinct semantic answer with zero lexical overlap."}""",
        ]);

        for (var i = 1; i <= 24; i++)
        {
            var id = $"workstation/claude/2026-12/sem-mid-{i:00}";
            WriteTranscript(id, [
                $$"""{"ts":"2026-12-05T09:{{i:00}}:00Z","role":"meta","title":"SemMid {{i:00}}","cwd":"/work/my-app"}""",
                $$"""{"ts":"2026-12-05T09:{{i:00}}:00Z","role":"user","text":"Paraphrased topic {{i:00}} without lexical overlap."}""",
                $$"""{"ts":"2026-12-05T09:{{i:00}}:30Z","role":"assistant","text":"SemMid reply {{i:00}}."}""",
            ]);
        }

        for (var i = 1; i <= 30; i++)
        {
            var id = $"workstation/claude/2026-12/noise-{i:00}";
            WriteTranscript(id, [
                $$"""{"ts":"2026-12-01T09:{{i:00}}:00Z","role":"meta","title":"Noise {{i:00}}","cwd":"/work/my-app"}""",
                $$"""{"ts":"2026-12-01T09:{{i:00}}:00Z","role":"user","text":"Filler {{i:00}} mentioning common_term."}""",
                $$"""{"ts":"2026-12-01T09:{{i:00}}:30Z","role":"assistant","text":"Unrelated reply {{i:00}}."}""",
            ]);
        }

        using var index = new RawIndex(IndexDb, RawDir, "stub-embed");
        index.Sync();

        await index.FillVectorsAsync((texts, _) => Task.FromResult<float[][]?>(texts.Select(t =>
        {
            if (t.Contains("Semantic winner", StringComparison.Ordinal))
                return new[] { 1.0f, 0.0f };
            float x;
            if (t.Contains("SemMid ", StringComparison.Ordinal))
            {
                var idx = t.IndexOf("SemMid ", StringComparison.Ordinal);
                var n = int.Parse(t.AsSpan(idx + 7, 2));
                x = 0.95f - (n * 0.01f); // 0.94 down to 0.71 (vector ranks 2..25)
            }
            else
            {
                var idx = t.IndexOf("Noise ", StringComparison.Ordinal);
                var n = idx >= 0 ? int.Parse(t.AsSpan(idx + 6, 2)) : 30;
                x = 0.65f - (n * 0.015f); // 0.635 down to 0.20 (vector ranks 26..55)
            }
            var y = MathF.Sqrt(MathF.Max(0.0001f, 1.0f - (x * x)));
            return new[] { x, y };
        }).ToArray()), CancellationToken.None);

        var hits = index.SearchRaw("common_term", vector: [1.0f, 0.0f], new RawFilter());
        var rank = hits.Select((h, idx) => (h.Source, Rank: idx + 1))
            .First(x => x.Source == semanticTop1)
            .Rank;

        // Under k=60, all 30 dual-channel distractors would outrank semantic-top1 (rank >= 31).
        // Under k=15, semantic-top1 stays well inside Reserve=16.
        Assert.True(rank <= 16, $"Expected semantic top-1 within Reserve=16, got rank {rank}.");
    }
}
