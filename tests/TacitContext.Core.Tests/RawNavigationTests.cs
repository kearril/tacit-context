using System.Text;
using System.Text.Json;
using TacitContext.Core.Index;
using TacitContext.Core.Search;
using TacitContext.Core.Service;
using TacitContext.Core.Transcripts;

namespace TacitContext.Core.Tests;

public sealed class RawNavigationTests : IDisposable
{
    private readonly TestHome _home = new();

    public void Dispose() => _home.Dispose();

    [Fact]
    public void IndexText_ForFind_supports_safe_trailing_ascii_prefix_wildcard_and_rejects_bare_star()
    {
        var migrat = IndexText.ForFind("migrat*");
        Assert.NotNull(migrat);
        Assert.Equal("\"migrat\"*", migrat.FtsMatch);
        var phrase = Assert.Single(migrat.Clauses[0].MatchPhrases);
        Assert.Equal(["migrat"], phrase.Tokens);
        Assert.True(phrase.TrailingPrefix);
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
    public void IndexText_ForQuery_aligns_unicode61_filters_english_stop_words_and_falls_back_when_all_filtered()
    {
        // Punctuation splits into independent unicode61 tokens instead of implicit adjacent phrases.
        Assert.Equal(
            "\"sqlite\" OR \"postgres\" OR \"lock\" OR \"timeout\" OR \"auth\"",
            IndexText.ForQuery("sqlite/postgres lock-timeout (auth)"));

        // English stop words and single ASCII letters are filtered while standalone digits stay intact.
        Assert.Equal(
            "\"fix\" OR \"bug\" OR \"macOS\" OR \"2\" OR \"steps\"",
            IndexText.ForQuery("How to fix a bug on macOS in 2 steps?"));

        // Case and Latin diacritic variants deduplicate under unicode61 normalization.
        Assert.Equal("\"SQLite\" OR \"café\"", IndexText.ForQuery("SQLite sqlite café cafe"));

        // CJK bigrams deduplicate across runs, single CJK uses prefix match, kana dakuten stays intact,
        // and English stop words are dropped when CJK terms are present.
        Assert.Equal("\"数据\" OR \"据库\"", IndexText.ForQuery("the 数据库 数据库"));
        Assert.Equal("\"がぎ\" OR \"の\"*", IndexText.ForQuery("がぎ の"));

        // All-stopword and single-char-only queries fall back to keeping their tokens instead of returning null.
        Assert.Equal("\"to\" OR \"be\" OR \"or\" OR \"not\"", IndexText.ForQuery("to be or not to be"));
        Assert.Equal("\"C\"", IndexText.ForQuery("C#"));

        // Pure punctuation, whitespace, or unicode61 separators like ModifierLetter produce null.
        Assert.Null(IndexText.ForQuery(""));
        Assert.Null(IndexText.ForQuery("   --- ??? \"\" "));
        Assert.Null(IndexText.ForQuery("々"));
    }

    [Fact]
    public void SearchRaw_fts_matches_punctuated_terms_independently_and_excludes_stopword_only_chunks()
    {
        var rawDir = _home.PathFor("raw");
        void Write(string id, string text)
        {
            var path = Path.Combine(rawDir, id + ".jsonl");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(
                path,
                $$"""{"ts":"2026-12-01T10:00:00Z","role":"user","text":{{JsonSerializer.Serialize(text)}}}""" + "\n");
        }

        Write("workstation/claude/2026-12/sqlite-only", "SQLite WAL mode avoids write lock contention.");
        Write("workstation/claude/2026-12/stopwords-only", "How to do it on the way in a moment.");
        Write("workstation/claude/2026-12/diacritics-kana", "Discussed café menu and がぎぐ notes.");
        Write("workstation/claude/2026-12/plain-kana", "Discussed かきく plain kana notes.");

        using var index = new RawIndex(_home.PathFor("cache/index.db"), rawDir, null);
        index.Sync();

        // Slash-separated query matches sqlite-only without pulling in stopword-only noise.
        var hits = index.SearchRaw("how to fix sqlite/postgres on the mac", vector: null, new RawFilter());
        var only = Assert.Single(hits);
        Assert.Equal("workstation/claude/2026-12/sqlite-only", only.Source);

        // Latin diacritic folding and kana dakuten preservation are asserted independently so OR cannot mask either.
        var cafeHit = Assert.Single(index.SearchRaw("cafe", vector: null, new RawFilter()));
        Assert.Equal("workstation/claude/2026-12/diacritics-kana", cafeHit.Source);
        var kanaHit = Assert.Single(index.SearchRaw("がぎぐ", vector: null, new RawFilter()));
        Assert.Equal("workstation/claude/2026-12/diacritics-kana", kanaHit.Source);

        // All-stopword query falls back instead of returning empty.
        var fallbackHits = index.SearchRaw("to be or not to be", vector: null, new RawFilter());
        Assert.Single(fallbackHits, hit => hit.Source == "workstation/claude/2026-12/stopwords-only");
    }

    [Fact]
    public void FormatConfidencePercent_rounds_clamps_and_omits_null()
    {
        Assert.Equal("88%", RawSearch.FormatConfidencePercent(0.88));
        Assert.Equal("2%", RawSearch.FormatConfidencePercent(0.015));
        Assert.Equal("1%", RawSearch.FormatConfidencePercent(0.004));
        Assert.Equal("1%", RawSearch.FormatConfidencePercent(0.0001));
        Assert.Equal("100%", RawSearch.FormatConfidencePercent(1.0));
        Assert.Null(RawSearch.FormatConfidencePercent(null));
        Assert.Null(RawSearch.FormatConfidencePercent(double.NaN));
    }

    [Fact]
    public void TranscriptScanner_handles_large_5mb_file()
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

        // Pad to >5 MB if needed (all ASCII, so char count equals UTF-8 byte count).
        var padAssistant = "{\"ts\":\"2026-12-01T09:00:01Z\",\"role\":\"assistant\",\"text\":\"" + new string('b', 4000) + "\"}\n";
        while (sb.Length < 5_300_000)
        {
            sb.Append("{\"ts\":\"2026-12-01T09:00:00Z\",\"role\":\"user\",\"text\":\"Extra turn\"}\n");
            sb.Append(padAssistant);
        }

        var bytes = Encoding.UTF8.GetBytes(sb.ToString());
        Assert.True(bytes.Length > 5 * 1024 * 1024, $"Expected >5 MB fixture, got {bytes.Length} bytes.");

        var outline = TranscriptScanner.ScanOutline("workstation/claude/2026-12/big", bytes);
        var bounds = TranscriptScanner.ScanTurnBounds(bytes);
        Assert.True(outline.TotalTurns >= 60);
        Assert.Equal(outline.TotalTurns, bounds.Turns.Count);
    }

    [Fact]
    public void TranscriptScanner_PreviewFirstLine_collapses_whitespace_and_preserves_surrogates()
    {
        Assert.Equal("hello world", TranscriptScanner.PreviewFirstLine("  \n\t  hello   world   \nsecond line", 20));
        Assert.Equal("abcde", TranscriptScanner.PreviewFirstLine("  abcde   ", 5));
        Assert.Equal("abcd…", TranscriptScanner.PreviewFirstLine("abcd ef", 5));
        Assert.Equal("aaaaaaaaa…", TranscriptScanner.PreviewFirstLine(new string('a', 9) + "🚀tail", 11));
        Assert.Equal("aaaaaaaaa🚀", TranscriptScanner.PreviewFirstLine(new string('a', 9) + "🚀   ", 11));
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

        // Build a long session with 3 separate exchanges mentioning busy_timeout (with different density for BM25 check).
        // Each exchange stays within the 1,600-char hard cap so each exchange emits 1 intact chunk.
        var filler = new string('x', 500);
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

        using var index = new RawIndex(Path.Combine(_home.TacitHome, "cache", "index.db"), rawDir, null);
        index.Sync();

        var search = new RawSearch(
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

        // Single-session locate returns all 3 chunks in ascending line order with one compact session header.
        var inSession = search.LocateRaw("raw:" + sessionId, "busy_timeout");
        Assert.Equal(3, inSession.Items.Count);
        Assert.Equal(3, inSession.TotalMatches);
        Assert.NotNull(inSession.Session);
        Assert.Equal(sessionId, inSession.Session.Source);
        Assert.All(inSession.Items, item => Assert.Null(item.SessionHits));
        Assert.True(inSession.Items[0].LineFrom < inSession.Items[1].LineFrom);
        Assert.True(inSession.Items[1].LineFrom < inSession.Items[2].LineFrom);
        var locateRendered = inSession.Render();
        Assert.DoesNotContain("more in session", locateRendered, StringComparison.Ordinal);
        Assert.StartsWith($"raw:{index.ShortIdOf(sessionId)}  (2026-12-20 · workstation/claude · my-app)  SQLite lock diagnosis\n\n1. raw:{index.ShortIdOf(sessionId)}#L", locateRendered, StringComparison.Ordinal);
        // Session title and origin appear only once in the header, not repeated on every hit line.
        Assert.Equal(1, locateRendered.Split("SQLite lock diagnosis", StringSplitOptions.None).Length - 1);
        Assert.Equal(1, locateRendered.Split("workstation/claude", StringSplitOptions.None).Length - 1);

        // Single-session locate with sort=relevance ranks the highest-density chunk first.
        var inSessionRel = search.LocateRaw(sessionId, "busy_timeout", sort: "relevance");
        Assert.Equal(3, inSessionRel.Items.Count);
        Assert.Contains("repeated!", inSessionRel.Items[0].ChunkText, StringComparison.Ordinal);

        // Zero-match locate omits the session header and embeds the actual short handle in all 3 empty hints.
        var shortHandle = "raw:" + index.ShortIdOf(sessionId);
        var locateEmpty = search.LocateRaw(sessionId, "nonexistent_token_xyz");
        Assert.Empty(locateEmpty.Items);
        Assert.NotNull(locateEmpty.Session);
        Assert.Equal(RawSearch.NoMatchingTurns, locateEmpty.EmptyMessage);
        Assert.StartsWith(RawSearch.NoMatchingTurns + "\n", locateEmpty.Render(), StringComparison.Ordinal);
        Assert.DoesNotContain("SQLite lock diagnosis", locateEmpty.Render(), StringComparison.Ordinal);
        Assert.DoesNotContain(RawSearch.NoMatchingTranscripts, locateEmpty.Render(), StringComparison.Ordinal);
        Assert.DoesNotContain("<id>", locateEmpty.Render(), StringComparison.Ordinal);
        Assert.Contains(RawSearch.FormatLocateZeroMatchesAndHint(shortHandle), locateEmpty.Notes);

        var locateEmptyAny = search.LocateRaw(sessionId, "nonexistent_token_xyz", any: true);
        Assert.Contains(RawSearch.FormatLocateZeroMatchesAnyHint(shortHandle), locateEmptyAny.Notes);

        var locateStar = search.LocateRaw(sessionId, "*");
        Assert.Contains(RawSearch.FormatLocateNoIndexableTermsHint(shortHandle), locateStar.Notes);

        // Multi-day session locate renders full session date range in header and per-chunk date only when it differs.
        const string multiDayId = "workstation/claude/2026-12/span-locate";
        var multiFiller = new string('m', 500);
        File.WriteAllText(Path.Combine(rawDir, multiDayId + ".jsonl"), string.Join('\n', new[]
        {
            """{"ts":"2026-12-20T09:00:00Z","role":"meta","title":"Multi-day rollout","cwd":"/work/my-app"}""",
            $$"""{"ts":"2026-12-20T09:00:00Z","role":"user","text":"Day one span_marker check. {{multiFiller}}"}""",
            $$"""{"ts":"2026-12-20T09:01:00Z","role":"assistant","text":"Day one done. {{multiFiller}}"}""",
            $$"""{"ts":"2026-12-22T15:00:00Z","role":"user","text":"Day three span_marker span_marker denser hit. {{multiFiller}}"}""",
            $$"""{"ts":"2026-12-22T15:01:00Z","role":"assistant","text":"Day three finished. {{multiFiller}}"}""",
        }) + "\n");
        index.Sync();
        var multiShort = index.ShortIdOf(multiDayId);
        var multiLocate = search.LocateRaw(multiShort, "span_marker", sort: "relevance");
        Assert.Equal("2026-12-20..2026-12-22", multiLocate.Session!.Date);
        var multiText = multiLocate.Render();
        Assert.StartsWith($"raw:{multiShort}  (2026-12-20..2026-12-22 · workstation/claude · my-app)  Multi-day rollout\n\n", multiText, StringComparison.Ordinal);
        Assert.Contains("  (2026-12-22)\n", multiText, StringComparison.Ordinal);
        Assert.Contains("  (2026-12-20)\n", multiText, StringComparison.Ordinal);

        // Invalid sort for LocateRaw ("recent") or FindRaw ("lines") throws RequestInvalid.
        Assert.Equal(TacitError.RequestInvalid, Assert.Throws<TacitException>(() =>
            search.LocateRaw(sessionId, "busy_timeout", sort: "recent")).Error);
        Assert.Equal(TacitError.RequestInvalid, Assert.Throws<TacitException>(() =>
            search.FindRaw("busy_timeout", options: new RawFindOptions(Sort: "lines"))).Error);

        // Prefix wildcard matches migration and migrator.
        var prefixHit = search.FindRaw("migrat*");
        Assert.Single(prefixHit.Items);
        Assert.Contains("migrat", prefixHit.Items[0].Match, StringComparison.OrdinalIgnoreCase);

        // Bare '*' returns hint cleanly.
        var bareStar = search.FindRaw("*");
        Assert.Empty(bareStar.Items);
        Assert.Contains(RawSearch.FindNoIndexableTermsHint, bareStar.Notes);

        // Raw search renders confidence percentages 88% and 2%.
        var semantic = await search.SearchRawAsync("busy_timeout", limit: 5, CancellationToken.None);
        Assert.Equal(2, semantic.Items.Count);
        var rendered = semantic.Render();
        Assert.Contains("(88% · ", rendered, StringComparison.Ordinal);
        Assert.Contains("(2% · ", rendered, StringComparison.Ordinal);

        // Degraded decision model omits percentages.
        var degradedSearch = new RawSearch(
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

        using var index = new RawIndex(Path.Combine(_home.TacitHome, "cache", "index.db"), rawDir, null);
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

    [Fact]
    public void Outline_and_around_handle_edge_cases_without_overflow_or_ghost_turns()
    {
        var contextDir = Path.Combine(_home.TacitHome, "context");
        var rawDir = Path.Combine(_home.TacitHome, "raw");
        Directory.CreateDirectory(contextDir);
        Directory.CreateDirectory(Path.Combine(rawDir, "workstation", "claude", "2026-12"));

        // 1. Meta-only + trailing CRLF blank/corrupt lines produces zero turns (no ghost T1).
        var metaOnlyId = "workstation/claude/2026-12/meta-only";
        File.WriteAllText(
            Path.Combine(rawDir, metaOnlyId + ".jsonl"),
            "{\"ts\":\"2026-12-20T08:00:00Z\",\"role\":\"meta\",\"title\":\"Empty\"}\r\n\r\n   \n{corrupt\n");

        // 2. No-user session (meta + tool + assistant) + leading/trailing blank/corrupt lines.
        var noUserId = "workstation/claude/2026-12/no-user";
        File.WriteAllText(
            Path.Combine(rawDir, noUserId + ".jsonl"),
            string.Join('\n',
                "{\"ts\":\"2026-12-20T09:00:00Z\",\"role\":\"meta\",\"title\":\"Tool only\"}",
                "   ",
                "{truncated",
                "{\"ts\":\"2026-12-20T09:00:05Z\",\"role\":\"tool\",\"summary\":\"Bash: check\"}",
                "{\"ts\":\"2026-12-20T09:00:10Z\",\"role\":\"assistant\",\"text\":\"Completed\"}",
                "\r") + "\n");

        // 3. Multi-turn session to verify around = int.MaxValue clamps cleanly and targetFrom > totalLines returns empty.
        var twoTurnId = "workstation/claude/2026-12/two-turns";
        File.WriteAllText(
            Path.Combine(rawDir, twoTurnId + ".jsonl"),
            string.Join('\n',
                "{\"ts\":\"2026-12-20T10:00:00Z\",\"role\":\"meta\",\"title\":\"Two turns\"}",
                "{\"ts\":\"2026-12-20T10:00:01Z\",\"role\":\"user\",\"text\":\"First\"}",
                "{\"ts\":\"2026-12-20T10:00:02Z\",\"role\":\"assistant\",\"text\":\"Reply 1\"}",
                "{\"ts\":\"2026-12-20T10:01:00Z\",\"role\":\"user\",\"text\":\"Second\"}",
                "{\"ts\":\"2026-12-20T10:01:01Z\",\"role\":\"assistant\",\"text\":\"Reply 2\"}") + "\n");

        using var index = new RawIndex(Path.Combine(_home.TacitHome, "cache", "index.db"), rawDir, null);
        var reads = new ContextReads(contextDir, rawDir, "workstation", ["claude"], index, _home.Clock);

        var emptyOutline = reads.RawOutline(metaOnlyId);
        Assert.NotNull(emptyOutline);
        Assert.Equal(0, emptyOutline.TotalTurns);
        Assert.Empty(emptyOutline.Turns);

        var noUserOutline = reads.RawOutline(noUserId);
        Assert.NotNull(noUserOutline);
        Assert.Single(noUserOutline.Turns);
        Assert.Equal(4, noUserOutline.Turns[0].LineFrom);
        Assert.Equal(5, noUserOutline.Turns[0].LineTo);
        Assert.Equal(1, noUserOutline.Turns[0].ToolCount);
        Assert.Null(noUserOutline.Turns[0].UserPreview);
        Assert.Equal("Completed", noUserOutline.Turns[0].AssistantPreview);

        // around on meta-only (zero turns) falls back cleanly to requested line.
        var metaAround = reads.Raw(metaOnlyId + "#L1", around: 1);
        Assert.NotNull(metaAround);
        Assert.Single(metaAround.Lines);

        // around = int.MaxValue on turn 2 must not overflow int.
        var hugeAround = reads.Raw(twoTurnId + "#L4-5", around: int.MaxValue);
        Assert.NotNull(hugeAround);
        Assert.Equal(2, hugeAround.From);
        Assert.Equal(5, hugeAround.To);
        Assert.Equal(4, hugeAround.Lines.Count);

        // targetFrom beyond EOF returns empty slice without throwing.
        var pastEof = reads.Raw(twoTurnId + "#L99", around: 1);
        Assert.NotNull(pastEof);
        Assert.Equal(99, pastEof.From);
        Assert.Empty(pastEof.Lines);

        // Empty or whitespace id in LocateRaw is rejected.
        var search = new RawSearch(index, (_, _) => Task.FromResult<float[][]?>(null), (_, _, _, _) => Task.FromResult<IReadOnlyDictionary<string, double>?>(null), time: _home.Clock);
        Assert.Throws<TacitException>(() => search.LocateRaw("", "busy_timeout"));
        Assert.Throws<TacitException>(() => search.LocateRaw("   ", "busy_timeout"));
    }

    [Fact]
    public void Raw_outline_returns_null_for_invalid_utf8_and_preserves_physical_line_numbers_across_blank_lines()
    {
        var contextDir = Path.Combine(_home.TacitHome, "context");
        var rawDir = Path.Combine(_home.TacitHome, "raw");
        Directory.CreateDirectory(contextDir);
        Directory.CreateDirectory(rawDir);

        // Invalid UTF-8 bytes in JSON string must not throw InvalidOperationException / HTTP 500.
        const string badId = "workstation/claude/2026-12/bad-utf8";
        var badPath = Path.Combine(rawDir, badId + ".jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(badPath)!);
        var badBytes = new List<byte>();
        badBytes.AddRange(System.Text.Encoding.UTF8.GetBytes("{\"ts\":\"2026-12-10T09:00:00Z\",\"role\":\"user\",\"text\":\"bad "));
        badBytes.Add(0xFF);
        badBytes.AddRange(System.Text.Encoding.UTF8.GetBytes(" byte\"}\n"));
        File.WriteAllBytes(badPath, badBytes.ToArray());

        // Blank line in the middle (physical line 2) must keep #L line numbers aligned across raw show, outline, and find.
        const string blankId = "workstation/claude/2026-12/blank-line";
        var blankPath = Path.Combine(rawDir, blankId + ".jsonl");
        File.WriteAllText(
            blankPath,
            string.Join('\n',
                "{\"ts\":\"2026-12-10T09:00:00Z\",\"role\":\"meta\",\"title\":\"Blank test\",\"cwd\":\"/work/my-app\"}",
                "",
                "{\"ts\":\"2026-12-10T09:00:01Z\",\"role\":\"user\",\"text\":\"Needle line 3\"}",
                "{\"ts\":\"2026-12-10T09:00:02Z\",\"role\":\"assistant\",\"text\":\"Reply line 4\"}") + "\n");

        using var index = new RawIndex(Path.Combine(_home.TacitHome, "cache", "index.db"), rawDir, null);
        index.Sync();
        var reads = new ContextReads(contextDir, rawDir, "workstation", ["claude"], index, _home.Clock);

        Assert.Null(reads.RawOutline(badId));
        var directBadOutline = TranscriptScanner.ScanOutline(badId, badBytes.ToArray());
        Assert.Equal(0, directBadOutline.TotalTurns);
        // ReadRoleOnly skips message bodies, so it sees "role":"user" without throwing on the invalid UTF-8 text byte.
        var (badTurns, badTotalLines) = TranscriptScanner.ScanTurnBounds(badBytes.ToArray());
        Assert.Equal(1, badTotalLines);
        Assert.Equal(new TurnSpan(1, 1), Assert.Single(badTurns));

        var rawLine3 = reads.Raw(blankId + "#L3");
        Assert.NotNull(rawLine3);
        Assert.Equal(4, rawLine3!.Total);
        Assert.Equal(3, rawLine3.From);
        Assert.Equal(3, rawLine3.To);
        Assert.Contains("Needle line 3", Assert.Single(rawLine3.Lines), StringComparison.Ordinal);

        var outline = reads.RawOutline(blankId);
        Assert.NotNull(outline);
        Assert.Equal(4, outline!.TotalLines);
        Assert.Equal(3, outline.Turns[0].LineFrom);
        Assert.Equal(4, outline.Turns[0].LineTo);

        // Exercise TranscriptScanner live fallback directly (bypassing raw_exchanges cache) on the blank-line file.
        var blankBytes = File.ReadAllBytes(blankPath);
        var liveOutline = TranscriptScanner.ScanOutline(blankId, blankBytes);
        Assert.Equal(4, liveOutline.TotalLines);
        Assert.Equal(3, liveOutline.Turns[0].LineFrom);
        Assert.Equal(4, liveOutline.Turns[0].LineTo);
        var (liveTurns, liveTotalLines) = TranscriptScanner.ScanTurnBounds(blankBytes);
        Assert.Equal(4, liveTotalLines);
        Assert.Equal(new TurnSpan(3, 4), Assert.Single(liveTurns));

        var search = new RawSearch(index, (_, _) => Task.FromResult<float[][]?>(null), (_, _, _, _) => Task.FromResult<IReadOnlyDictionary<string, double>?>(null), time: _home.Clock);
        var hit = Assert.Single(search.LocateRaw(blankId, "Needle").Items);
        Assert.Equal(3, hit.LineFrom);
        Assert.Equal(3, hit.LineTo);
        var spanHit = Assert.Single(search.LocateRaw(blankId, "Needle Reply").Items);
        Assert.Equal(3, spanHit.LineFrom);
        Assert.Equal(4, spanHit.LineTo);
    }
}
