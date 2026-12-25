using System.Diagnostics;
using System.Text;
using System.Text.Json;
using TacitContext.Core.Index;
using TacitContext.Core.Search;
using TacitContext.Core.Service;
using TacitContext.Core.Transcripts;
using Xunit.Abstractions;

namespace TacitContext.Core.Tests;

public sealed class RawPhase1Tests(ITestOutputHelper output) : IDisposable
{
    private readonly TestHome _home = new();

    public void Dispose() => _home.Dispose();

    [Fact]
    public void IndexText_ForFind_supports_safe_trailing_ascii_prefix_wildcard_and_rejects_bare_star()
    {
        var migrat = IndexText.ForFind("migrat*");
        Assert.NotNull(migrat);
        Assert.Equal("\"migrat\"*", migrat.FtsMatch);
        Assert.Contains("migrat", migrat.Clauses[0].BodyTerms);
        Assert.Contains("migrat", migrat.Clauses[0].ExcerptTerms);
        Assert.DoesNotContain("migrat*", migrat.Clauses[0].ExcerptTerms);

        var twoChar = IndexText.ForFind("db*");
        Assert.NotNull(twoChar);
        Assert.Equal("\"db\"*", twoChar.FtsMatch);

        // 1-char prefix is not widened into a wildcard.
        var oneChar = IndexText.ForFind("a*");
        Assert.NotNull(oneChar);
        Assert.Equal("\"a\"", oneChar.FtsMatch);

        // Quoted wildcard stays literal.
        var quoted = IndexText.ForFind("\"migrat*\"");
        Assert.NotNull(quoted);
        Assert.Equal("\"migrat\"", quoted.FtsMatch);

        // Malformed wildcard shapes never pass '*' to FTS5.
        Assert.Equal("\"foo\"", IndexText.ForFind("foo**")!.FtsMatch);
        Assert.Equal("\"foo\"", IndexText.ForFind("*foo")!.FtsMatch);
        Assert.Equal("\"foo bar\"", IndexText.ForFind("foo*bar")!.FtsMatch);

        // Bare '*' has no indexable terms and does not throw.
        Assert.Null(IndexText.ForFind("*"));
        Assert.Null(IndexText.ForFind("***"));
    }

    [Fact]
    public void FormatConfidencePercent_rounds_clamps_and_omits_null()
    {
        Assert.Equal("88%", ContextSearch.FormatConfidencePercent(0.88));
        Assert.Equal("2%", ContextSearch.FormatConfidencePercent(0.015));
        Assert.Equal("1%", ContextSearch.FormatConfidencePercent(0.004));
        Assert.Equal("1%", ContextSearch.FormatConfidencePercent(0.0001));
        Assert.Equal("100%", ContextSearch.FormatConfidencePercent(1.0));
        Assert.Null(ContextSearch.FormatConfidencePercent(null));
        Assert.Null(ContextSearch.FormatConfidencePercent(double.NaN));
    }

    [Fact]
    public void TranscriptScanner_handles_large_5mb_file_within_50ms_budget()
    {
        // Synthesize a >5 MB JSONL session with 60 turns, 20 tools per turn, and long assistant replies.
        var sb = new StringBuilder(6 * 1024 * 1024);
        sb.AppendLine("""{"ts":"2026-12-01T08:00:00Z","role":"meta","title":"Large migration audit","cwd":"/work/my-app"}""");
        var replyPad = new string('a', 3600);
        for (var t = 1; t <= 60; t++)
        {
            sb.Append("{\"ts\":\"2026-12-01T08:00:00Z\",\"role\":\"user\",\"text\":\"Turn ").Append(t).AppendLine(" investigate storage lock\"}");
            for (var k = 1; k <= 20; k++)
            {
                sb.Append("{\"ts\":\"2026-12-01T08:00:01Z\",\"role\":\"tool\",\"summary\":\"Bash: dotnet test --filter Part")
                    .Append(k).Append(" && rg busy_timeout src/\"}\n");
            }
            sb.Append("{\"ts\":\"2026-12-01T08:00:10Z\",\"role\":\"assistant\",\"text\":\"Conclusion for turn ")
                .Append(t).Append(": ").Append(replyPad).AppendLine("\"}");
            // Add a second long assistant message so total file size comfortably exceeds 5 MB.
            sb.Append("{\"ts\":\"2026-12-01T08:00:15Z\",\"role\":\"assistant\",\"text\":\"Follow-up for turn ")
                .Append(t).Append(": ").Append(replyPad).AppendLine("\"}");
            sb.Append("{\"ts\":\"2026-12-01T08:00:20Z\",\"role\":\"assistant\",\"text\":\"Final note ")
                .Append(t).Append(": ").Append(replyPad).AppendLine("\"}");
        }

        // Pad to >5 MB if needed.
        while (Encoding.UTF8.GetByteCount(sb.ToString()) < 5_300_000)
        {
            sb.Append("{\"ts\":\"2026-12-01T09:00:00Z\",\"role\":\"user\",\"text\":\"Extra turn\"}\n");
            sb.Append("{\"ts\":\"2026-12-01T09:00:01Z\",\"role\":\"assistant\",\"text\":\"").Append(new string('b', 4000)).Append("\"}\n");
        }

        var bytes = Encoding.UTF8.GetBytes(sb.ToString());
        Assert.True(bytes.Length > 5 * 1024 * 1024, $"Expected >5 MB fixture, got {bytes.Length} bytes.");

        // Warm-up JIT.
        var warmOutline = TranscriptScanner.ScanOutline("workstation/claude/2026-12/big", bytes);
        var warmBounds = TranscriptScanner.ScanTurnBounds(bytes);
        Assert.True(warmOutline.TotalTurns >= 60);
        Assert.Equal(warmOutline.TotalTurns, warmBounds.Turns.Count);

        const int runs = 5;
        var swOutline = Stopwatch.StartNew();
        for (var i = 0; i < runs; i++)
            _ = TranscriptScanner.ScanOutline("workstation/claude/2026-12/big", bytes);
        swOutline.Stop();

        var swBounds = Stopwatch.StartNew();
        for (var i = 0; i < runs; i++)
            _ = TranscriptScanner.ScanTurnBounds(bytes);
        swBounds.Stop();

        var outlineAvgMs = swOutline.Elapsed.TotalMilliseconds / runs;
        var boundsAvgMs = swBounds.Elapsed.TotalMilliseconds / runs;
        output.WriteLine($"5MB fixture ({bytes.Length / 1024.0 / 1024.0:0.00} MB, {warmOutline.TotalLines} lines, {warmOutline.TotalTurns} turns): ScanOutline={outlineAvgMs:0.00}ms, ScanTurnBounds={boundsAvgMs:0.00}ms");

        Assert.True(outlineAvgMs < 50.0, $"ScanOutline exceeded 50ms budget: {outlineAvgMs:0.00}ms");
        Assert.True(boundsAvgMs < 50.0, $"ScanTurnBounds exceeded 50ms budget: {boundsAvgMs:0.00}ms");
    }

    [Fact]
    public void TranscriptScanner_SafeTruncate_never_splits_utf16_surrogate_pairs()
    {
        // Place a 4-byte emoji (2 UTF-16 code units: high + low surrogate) straddling the cut boundary.
        var text = new string('a', 9) + "🚀" + "tail";
        var cut = TranscriptScanner.SafeTruncate(text, maxLength: 11);
        Assert.DoesNotContain(cut, c => char.IsHighSurrogate(c) && !char.IsSurrogatePair(cut, cut.IndexOf(c)));
        Assert.Equal("aaaaaaaaa…", cut);
    }

    [Fact]
    public async Task Raw_find_supports_session_mode_sessionHits_and_prefix_wildcards_and_search_shows_confidence()
    {
        var contextDir = Path.Combine(_home.TacitHome, "context");
        var rawDir = Path.Combine(_home.TacitHome, "raw");
        Directory.CreateDirectory(contextDir);
        Directory.CreateDirectory(Path.Combine(rawDir, "workstation", "claude", "2026-12"));

        // Build a long session with 3 separate chunks mentioning busy_timeout (with different density for BM25 check).
        var filler = new string('x', 900);
        var sessionLines = new List<string>
        {
            """{"ts":"2026-12-20T09:00:00Z","role":"meta","title":"SQLite lock diagnosis","cwd":"/work/my-app"}""",
            $$"""{"ts":"2026-12-20T09:00:00Z","role":"user","text":"First section mentions busy_timeout once. {{filler}}"}""",
            $$"""{"ts":"2026-12-20T09:01:00Z","role":"assistant","text":"Noted section one. {{filler}}"}""",
            $$"""{"ts":"2026-12-20T09:02:00Z","role":"user","text":"Middle section with migration notes. {{filler}}"}""",
            $$"""{"ts":"2026-12-20T09:03:00Z","role":"assistant","text":"The migrator ran cleanly. {{filler}}"}""",
            $$"""{"ts":"2026-12-20T09:04:00Z","role":"user","text":"Second hit busy_timeout busy_timeout busy_timeout busy_timeout repeated! {{filler}}"}""",
            $$"""{"ts":"2026-12-20T09:05:00Z","role":"assistant","text":"Setting the timeout to 5000ms fixes it. {{filler}}"}""",
            $$"""{"ts":"2026-12-20T09:06:00Z","role":"user","text":"Unrelated padding paragraph. {{filler}}"}""",
            $$"""{"ts":"2026-12-20T09:07:00Z","role":"assistant","text":"More padding paragraph. {{filler}}"}""",
            $$"""{"ts":"2026-12-20T09:08:00Z","role":"user","text":"Third section also references busy_timeout at the end. {{filler}}"}""",
            $$"""{"ts":"2026-12-20T09:09:00Z","role":"assistant","text":"Verified final lock behavior."}""",
        };
        var sessionId = "workstation/claude/2026-12/long-busy";
        File.WriteAllText(Path.Combine(rawDir, sessionId + ".jsonl"), string.Join('\n', sessionLines) + "\n");

        // Second session for raw search confidence testing.
        var session2Id = "workstation/claude/2026-12/other-busy";
        File.WriteAllText(Path.Combine(rawDir, session2Id + ".jsonl"), """
            {"ts":"2026-12-21T10:00:00Z","role":"meta","title":"Secondary check","cwd":"/work/my-app"}
            {"ts":"2026-12-21T10:00:00Z","role":"user","text":"Checking busy_timeout fallback"}
            {"ts":"2026-12-21T10:00:10Z","role":"assistant","text":"Confirmed fallback."}
            """);

        using var index = new SearchIndex(Path.Combine(_home.TacitHome, "cache", "index.db"), contextDir, rawDir, null);
        index.SyncAll();

        var search = new ContextSearch(
            index,
            (_, _) => Task.FromResult<float[][]?>(null),
            (_, _, options, _) =>
            {
                var probs = new Dictionary<string, double>(StringComparer.Ordinal) { ["none"] = 0.05 };
                if (options.ContainsKey("o1")) probs["o1"] = 0.88;
                if (options.ContainsKey("o2")) probs["o2"] = 0.015;
                return Task.FromResult<IReadOnlyDictionary<string, double>?>(probs);
            },
            time: _home.Clock);

        // Cross-session find reports sessionHits == 3 and "+2 more in session".
        var crossFind = search.FindRaw("busy_timeout");
        var longHit = Assert.Single(crossFind.Items, item => item.Source == sessionId);
        Assert.Equal(3, longHit.SessionHits);
        Assert.Contains("+2 more in session", crossFind.Render(), StringComparison.Ordinal);
        Assert.DoesNotContain("%", crossFind.Render(), StringComparison.Ordinal);

        // Single-session find returns all 3 chunks in ascending line order by default.
        var inSession = search.FindRaw("busy_timeout", options: new RawFindOptions(Session: "raw:" + sessionId));
        Assert.Equal(3, inSession.Items.Count);
        Assert.Equal(3, inSession.TotalMatches);
        Assert.All(inSession.Items, item => Assert.Null(item.SessionHits));
        Assert.True(inSession.Items[0].LineFrom < inSession.Items[1].LineFrom);
        Assert.True(inSession.Items[1].LineFrom < inSession.Items[2].LineFrom);
        Assert.DoesNotContain("more in session", inSession.Render(), StringComparison.Ordinal);

        // Single-session with --sort relevance ranks the highest-density chunk first.
        var inSessionRel = search.FindRaw("busy_timeout", options: new RawFindOptions(Session: sessionId, Sort: "relevance"));
        Assert.Equal(3, inSessionRel.Items.Count);
        Assert.Contains("repeated!", inSessionRel.Items[0].ChunkText, StringComparison.Ordinal);

        // Conflicting filter with --session throws RequestInvalid.
        var ex = Assert.Throws<TacitException>(() =>
            search.FindRaw("busy_timeout", options: new RawFindOptions(Cwd: "my-app", Session: sessionId)));
        Assert.Equal(TacitError.RequestInvalid, ex.Error);

        // Prefix wildcard matches migration and migrator.
        var prefixHit = search.FindRaw("migrat*");
        Assert.Single(prefixHit.Items);
        Assert.Contains("migrat", prefixHit.Items[0].Match, StringComparison.OrdinalIgnoreCase);

        // Bare '*' returns hint cleanly.
        var bareStar = search.FindRaw("*");
        Assert.Empty(bareStar.Items);
        Assert.Contains(ContextSearch.FindNoIndexableTermsHint, bareStar.Notes);

        // Raw search renders confidence percentages 88% and 2%.
        var semantic = await search.SearchRawAsync("busy_timeout", limit: 5, CancellationToken.None);
        Assert.Equal(2, semantic.Items.Count);
        var rendered = semantic.Render();
        Assert.Contains("(88% · ", rendered, StringComparison.Ordinal);
        Assert.Contains("(2% · ", rendered, StringComparison.Ordinal);

        // Degraded decision model omits percentages.
        var degradedSearch = new ContextSearch(
            index,
            (_, _) => Task.FromResult<float[][]?>(null),
            (_, _, _, _) => Task.FromResult<IReadOnlyDictionary<string, double>?>(null),
            time: _home.Clock);
        var degraded = await degradedSearch.SearchRawAsync("busy_timeout", limit: 5, CancellationToken.None);
        Assert.DoesNotContain("%", degraded.Render(), StringComparison.Ordinal);
    }

    [Fact]
    public void ContextReads_around_spans_20_tools_and_foldTools_avoids_pagination_dilution()
    {
        var contextDir = Path.Combine(_home.TacitHome, "context");
        var rawDir = Path.Combine(_home.TacitHome, "raw");
        Directory.CreateDirectory(contextDir);
        Directory.CreateDirectory(Path.Combine(rawDir, "workstation", "claude", "2026-12"));

        var lines = new List<string>
        {
            """{"ts":"2026-12-20T09:00:00Z","role":"meta","title":"Tool heavy session","cwd":"/work/my-app"}""",
            """{"ts":"2026-12-20T09:00:00Z","role":"user","text":"Turn 1 question"}""",
            """{"ts":"2026-12-20T09:00:10Z","role":"assistant","text":"Turn 1 answer"}""",
        };
        // 20 tool lines belonging to Turn 1 before Turn 2 starts.
        for (var i = 1; i <= 20; i++)
            lines.Add($$"""{"ts":"2026-12-20T09:00:20Z","role":"tool","summary":"Bash: step {{i}}"}""");
        // Turn 2: L24..L33 (includes L30-32).
        lines.Add("""{"ts":"2026-12-20T09:01:00Z","role":"user","text":"Turn 2 question"}""");
        for (var i = 1; i <= 8; i++)
            lines.Add($$"""{"ts":"2026-12-20T09:01:10Z","role":"tool","summary":"Edit: file{{i}}.cs"}""");
        lines.Add("""{"ts":"2026-12-20T09:01:20Z","role":"assistant","text":"Turn 2 answer"}""");
        // Turn 3: L34..L35.
        lines.Add("""{"ts":"2026-12-20T09:02:00Z","role":"user","text":"Turn 3 question"}""");
        lines.Add("""{"ts":"2026-12-20T09:02:10Z","role":"assistant","text":"Turn 3 answer"}""");

        var sessionId = "workstation/claude/2026-12/tools20";
        File.WriteAllText(Path.Combine(rawDir, sessionId + ".jsonl"), string.Join('\n', lines) + "\n");

        // Second session with 45 tool lines before assistant reply.
        var heavyLines = new List<string>
        {
            """{"ts":"2026-12-20T10:00:00Z","role":"meta","title":"Heavy tools","cwd":"/work/my-app"}""",
            """{"ts":"2026-12-20T10:00:00Z","role":"user","text":"Run full diagnostics"}""",
        };
        for (var i = 1; i <= 45; i++)
            heavyLines.Add($$"""{"ts":"2026-12-20T10:00:05Z","role":"tool","summary":"Bash: check {{i}}"}""");
        heavyLines.Add("""{"ts":"2026-12-20T10:01:00Z","role":"assistant","text":"All 45 checks passed."}""");
        var heavyId = "workstation/claude/2026-12/heavy45";
        File.WriteAllText(Path.Combine(rawDir, heavyId + ".jsonl"), string.Join('\n', heavyLines) + "\n");

        using var index = new SearchIndex(Path.Combine(_home.TacitHome, "cache", "index.db"), contextDir, rawDir, null);
        var reads = new ContextReads(contextDir, rawDir, "workstation", ["claude"], index, _home.Clock);

        var expanded = reads.Raw(sessionId + "#L30-32", around: 1);
        Assert.NotNull(expanded);
        Assert.Equal(2, expanded.From);
        Assert.Equal(35, expanded.To);
        Assert.Contains(expanded.Lines, l => l.Contains("Turn 1 question", StringComparison.Ordinal));
        Assert.Contains(expanded.Lines, l => l.Contains("Turn 1 answer", StringComparison.Ordinal));
        Assert.Contains(expanded.Lines, l => l.Contains("Turn 3 question", StringComparison.Ordinal));
        Assert.Contains(expanded.Lines, l => l.Contains("Turn 3 answer", StringComparison.Ordinal));
        // Every returned line is valid lossless JSON.
        foreach (var line in expanded.Lines)
        {
            using var doc = JsonDocument.Parse(line);
            Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
        }

        // foldTools=true does not truncate after 45 tool lines.
        var unfolded = reads.Raw(heavyId, foldTools: true);
        Assert.NotNull(unfolded);
        Assert.Equal(heavyLines.Count, unfolded.To);
        Assert.Contains(unfolded.Lines, l => l.Contains("All 45 checks passed.", StringComparison.Ordinal));
    }
}
