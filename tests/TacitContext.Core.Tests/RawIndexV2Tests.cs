using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using TacitContext.Core.Configuration;
using TacitContext.Core.Search;
using TacitContext.Core.Service;
using TacitContext.Core.Settings;
using TacitContext.Core.Transcripts;

namespace TacitContext.Core.Tests;

public sealed class RawIndexV2Tests : IDisposable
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

    [Fact]
    public void Short_id_is_deterministic_extends_on_8_char_collision_and_resolves_dual_track_with_409_candidates()
    {
        const string id1 = "workstation/claude/2026-12/session-alpha";
        const string id2 = "workstation/claude/2026-12/session-beta";
        WriteTranscript(id1, [
            """{"ts":"2026-12-10T09:00:00Z","role":"meta","title":"Alpha lock fix","cwd":"/work/my-app"}""",
            """{"ts":"2026-12-10T09:00:00Z","role":"user","text":"Fix alpha lock"}""",
            """{"ts":"2026-12-10T09:01:00Z","role":"assistant","text":"Done alpha."}""",
        ]);
        WriteTranscript(id2, [
            """{"ts":"2026-12-12T10:00:00Z","role":"meta","title":"Beta cache fix","cwd":"/work/my-app"}""",
            """{"ts":"2026-12-12T10:00:00Z","role":"user","text":"Fix beta cache"}""",
            """{"ts":"2026-12-12T10:01:00Z","role":"assistant","text":"Done beta."}""",
        ]);

        using var index = new RawIndex(IndexDb, RawDir, null);
        index.Sync();

        var expectedHash1 = ContentHash.Of(id1);
        var short1 = index.ShortIdOf(id1);
        Assert.Equal(expectedHash1[..8], short1);

        // Appending lines and rebuilding index produces the exact same short id.
        File.AppendAllText(Path.Combine(RawDir, id1 + ".jsonl"),
            """{"ts":"2026-12-10T09:05:00Z","role":"user","text":"Follow up"}""" + "\n");
        index.Rebuild();
        Assert.Equal(short1, index.ShortIdOf(id1));

        // Dual-track resolution: raw:<hash8>, <hash8>, canonical 4-segment id.
        var zone = TimeZoneInfo.Utc;
        Assert.Equal(id1, index.ResolveRawId($"raw:{short1}", zone).CanonicalId);
        Assert.Equal(id1, index.ResolveRawId(short1, zone).CanonicalId);
        Assert.Equal(id1, index.ResolveRawId(short1.ToUpperInvariant(), zone).CanonicalId);
        Assert.Equal(id1, index.ResolveRawId(id1, zone).CanonicalId);
        Assert.Equal(id1, index.ResolveRawId($"raw:{id1}", zone).CanonicalId);
        Assert.Equal(RawIdResolutionKind.Invalid, index.ResolveRawId("abc12", zone).Kind);
        Assert.Equal(RawIdResolutionKind.NotFound, index.ResolveRawId("deadbeef", zone).Kind);

        // Simulate an 8-char hash collision in raw_sessions to verify automatic extension to 9+ chars and 409 ambiguity.
        var collidingHash = expectedHash1[..8] + (expectedHash1[8] == '0' ? '1' : '0') + expectedHash1[9..];
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = IndexDb, Pooling = false }.ToString()))
        {
            conn.Open();
            conn.Execute("UPDATE raw_sessions SET id_hash = @hash WHERE id = @id", new { hash = collidingHash, id = id2 });
        }

        // ShortIdOf(id1) must now extend to 9 chars to distinguish from id2's colliding 8-char prefix.
        var extended1 = index.ShortIdOf(id1);
        Assert.Equal(9, extended1.Length);
        Assert.Equal(expectedHash1[..9], extended1);

        // Passing the 6-char (or 8-char) colliding prefix returns Ambiguous with both candidates' unique prefixes, dates and titles.
        var ambiguous = index.ResolveRawId(expectedHash1[..6], zone);
        Assert.Equal(RawIdResolutionKind.Ambiguous, ambiguous.Kind);
        Assert.NotNull(ambiguous.Candidates);
        Assert.Equal(2, ambiguous.Candidates!.Count);
        Assert.Contains(ambiguous.Candidates, c => c.CanonicalId == id1 && c.ShortId == expectedHash1[..9] && c.Title == "Alpha lock fix" && c.Date == "2026-12-10");
        Assert.Contains(ambiguous.Candidates, c => c.CanonicalId == id2 && c.ShortId == collidingHash[..9] && c.Title == "Beta cache fix" && c.Date == "2026-12-12");

        var msg = RawIndex.FormatAmbiguousIdMessage(expectedHash1[..6], ambiguous.Candidates);
        Assert.Contains(expectedHash1[..9], msg, StringComparison.Ordinal);
        Assert.Contains(collidingHash[..9], msg, StringComparison.Ordinal);
        Assert.Contains("Alpha lock fix", msg, StringComparison.Ordinal);
        Assert.Contains("Beta cache fix", msg, StringComparison.Ordinal);

        // ContextReads throws RawIdAmbiguous on colliding prefix, and resolves unique 9-char prefix cleanly.
        var reads = new ContextReads(ContextDir, RawDir, "workstation", ["claude"], index, _home.Clock);
        var ex = Assert.Throws<TacitException>(() => reads.Raw(expectedHash1[..6]));
        Assert.Equal(TacitError.RawIdAmbiguous, ex.Error);

        var okLines = reads.Raw($"raw:{extended1}#L2-3");
        Assert.NotNull(okLines);
        Assert.Equal(id1, okLines!.Id);
        Assert.Equal(extended1, okLines.ShortId);
        Assert.Equal(2, okLines.From);
        Assert.Equal(3, okLines.To);
    }

    [Fact]
    public void Oversized_exchange_carries_bounded_user_anchor_role_labels_and_handles_short_followup_and_chunk_dates()
    {
        // 400-char user prompt with a 4-byte emoji near the head/tail anchor boundary + 4,000-char assistant reply.
        var userPrompt = "HEAD_MARKER " + new string('u', 105) + "🚀" + new string('m', 170) + "🎯" + new string('v', 100) + " TAIL_MARKER";
        Assert.True(userPrompt.Length > 380);

        var assistantParagraphs = Enumerable.Range(1, 16)
            .Select(i => $"Paragraph {i:00}: detailed explanation of cache eviction and WAL checkpoints " + new string('a', 190));
        var assistantReply = string.Join("\n\n", assistantParagraphs);
        Assert.True(assistantReply.Length > 4000);

        const string id = "workstation/claude/2026-11/long-3days";
        WriteTranscript(id, [
            """{"ts":"2026-11-10T09:00:00Z","role":"meta","title":"OpeningTopicOnly","cwd":"/work/my-app"}""",
            $$"""{"ts":"2026-11-10T09:00:00Z","role":"user","text":{{System.Text.Json.JsonSerializer.Serialize(userPrompt)}}}""",
            $$"""{"ts":"2026-11-10T09:05:00Z","role":"assistant","text":{{System.Text.Json.JsonSerializer.Serialize(assistantReply)}}}""",
            """{"ts":"2026-11-10T09:10:00Z","role":"user","text":"Why did it fail?"}""",
            $$"""{"ts":"2026-11-10T09:12:00Z","role":"assistant","text":"Because the pool held a stale handle after reconnect. {{new string('b', 500)}}"}""",
            """{"ts":"2026-11-11T11:00:00Z","role":"user","text":"Check status?"}""",
            $$"""{"ts":"2026-11-11T11:05:00Z","role":"assistant","text":"Day two check after idle gap stays isolated. {{new string('c', 500)}}"}""",
            $$"""{"ts":"2026-11-12T15:00:00Z","role":"user","text":"Switch topic to day three deployment pipeline {{new string('d', 400)}}"}""",
            $$"""{"ts":"2026-11-12T15:05:00Z","role":"assistant","text":"Day three release artifact verified with cosign attestations {{new string('e', 400)}}"}""",
        ]);

        using var index = new RawIndex(IndexDb, RawDir, null);
        index.Sync();

        // Inspect persisted chunks directly to verify schema v4 chunk invariants.
        using var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = IndexDb, Pooling = false }.ToString());
        conn.Open();
        var chunks = conn.Query<(int Ordinal, string Text, string? ContextPrefix, string Embed, int LineFrom, int LineTo, string? TsFrom, string? TsTo)>(
            "SELECT ordinal, text, context_prefix, embed, line_from, line_to, ts_from, ts_to FROM chunks WHERE source = @id ORDER BY ordinal",
            new { id }).ToList();

        Assert.True(chunks.Count >= 5, $"Expected >=5 chunks, got {chunks.Count}");

        // 1. Only ordinal 0 embed contains the opening title "OpeningTopicOnly"; later chunks contain project only.
        Assert.Contains("OpeningTopicOnly", chunks[0].Embed, StringComparison.Ordinal);
        for (var i = 1; i < chunks.Count; i++)
        {
            Assert.DoesNotContain("OpeningTopicOnly", chunks[i].Embed, StringComparison.Ordinal);
            Assert.StartsWith("my-app\n", chunks[i].Embed, StringComparison.Ordinal);
        }

        // 2. Continuation sub-chunks of the 4,000-char assistant reply (line 3) store bounded user anchor (<=240 chars)
        //    in context_prefix (never polluting chunks.text) and keep explicit "assistant: " role prefix in chunks.text,
        //    with zero orphaned surrogates.
        var continuationChunks = chunks.Where(c => c.Ordinal > 0 && c.LineFrom == 3 && c.LineTo == 3).ToList();
        Assert.True(continuationChunks.Count >= 2, $"Expected >=2 continuation chunks for line 3, got {continuationChunks.Count}");
        foreach (var c in continuationChunks)
        {
            Assert.NotNull(c.ContextPrefix);
            Assert.StartsWith("user: ", c.ContextPrefix!, StringComparison.Ordinal);
            var anchorBody = c.ContextPrefix!["user: ".Length..];
            Assert.True(anchorBody.Length <= 240, $"User anchor exceeded 240 chars: {anchorBody.Length}");
            Assert.Contains("HEAD_MARKER", anchorBody, StringComparison.Ordinal);
            Assert.Contains("TAIL_MARKER", anchorBody, StringComparison.Ordinal);
            Assert.StartsWith("assistant: ", c.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("HEAD_MARKER", c.Text, StringComparison.Ordinal);
            Assert.Contains("HEAD_MARKER", c.Embed, StringComparison.Ordinal);
            for (var idx = 0; idx < anchorBody.Length; idx++)
            {
                if (char.IsHighSurrogate(anchorBody[idx]))
                    Assert.True(idx + 1 < anchorBody.Length && char.IsLowSurrogate(anchorBody[idx + 1]));
            }
        }

        // 3. Short follow-up ("Why did it fail?", within 1 hour) starting a new chunk stores compact tail from previous
        //    exchange in context_prefix while chunks.text starts directly with the follow-up dialogue; a short prompt
        //    after >= 1 hour ("Check status?" on day 2) must NOT carry across the idle boundary.
        var followUpChunk = Assert.Single(chunks, c => c.Text.Contains("Why did it fail?", StringComparison.Ordinal));
        Assert.NotNull(followUpChunk.ContextPrefix);
        Assert.StartsWith("assistant: …", followUpChunk.ContextPrefix!, StringComparison.Ordinal);
        Assert.StartsWith("user: Why did it fail?", followUpChunk.Text, StringComparison.Ordinal);
        Assert.Contains(followUpChunk.ContextPrefix!, followUpChunk.Embed, StringComparison.Ordinal);
        Assert.StartsWith("2026-11-10", followUpChunk.TsFrom, StringComparison.Ordinal);
        Assert.StartsWith("2026-11-10", followUpChunk.TsTo, StringComparison.Ordinal);

        var day2Chunk = Assert.Single(chunks, c => c.Text.Contains("Check status?", StringComparison.Ordinal));
        Assert.Null(day2Chunk.ContextPrefix);
        Assert.StartsWith("2026-11-11", day2Chunk.TsFrom, StringComparison.Ordinal);
        Assert.StartsWith("2026-11-11", day2Chunk.TsTo, StringComparison.Ordinal);

        // 4. Day 3 chunk carries accurate chunk-level timestamp and DescribeRaw displays "2026-11-12" (not "2026-11-10..2026-11-12").
        var search = new RawSearch(index, (_, _) => Task.FromResult<float[][]?>(null), (_, _, _, _) => Task.FromResult<IReadOnlyDictionary<string, double>?>(null), time: new FixedTime(new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc));
        var day3Hit = Assert.Single(search.FindRaw("cosign attestations").Items);
        Assert.Equal("2026-11-12", day3Hit.Date);

        var day1Hit = Assert.Single(search.FindRaw("HEAD_MARKER").Items);
        Assert.Equal("2026-11-10", day1Hit.Date);
    }

    [Fact]
    public void Raw_fts_recalls_tool_10_inline_and_dialogue_outranks_title_and_tool()
    {
        const string toolSessionId = "workstation/claude/2026-12/tools15";
        var toolLines = new List<string>
        {
            """{"ts":"2026-12-10T09:00:00Z","role":"meta","title":"Refactor pipeline","cwd":"/work/my-app"}""",
            """{"ts":"2026-12-10T09:00:00Z","role":"user","text":"Apply the fifteen patches."}""",
        };
        for (var i = 1; i <= 15; i++)
            toolLines.Add($$"""{"ts":"2026-12-10T09:00:{{i:00}}Z","role":"tool","summary":"Edit: src/module/patch-target-{{i:00}}.cs"}""");
        toolLines.Add("""{"ts":"2026-12-10T09:01:00Z","role":"assistant","text":"All fifteen patches applied cleanly."}""");
        WriteTranscript(toolSessionId, toolLines);

        // Ranking fixture: same keyword "ZephyrToken" in header-only (s-title), tool-only (s-tool), and dialogue (s-body).
        WriteTranscript("workstation/claude/2026-12/s-title", [
            """{"ts":"2026-12-10T10:00:00Z","role":"meta","title":"ZephyrToken overview","cwd":"/work/my-app"}""",
            """{"ts":"2026-12-10T10:00:00Z","role":"user","text":"Check the service logs and deployment status."}""",
            """{"ts":"2026-12-10T10:01:00Z","role":"assistant","text":"Everything looks healthy on the server."}""",
        ]);
        WriteTranscript("workstation/claude/2026-12/s-tool", [
            """{"ts":"2026-12-10T10:00:00Z","role":"meta","title":"Routine check","cwd":"/work/my-app"}""",
            """{"ts":"2026-12-10T10:00:00Z","role":"user","text":"Check the service logs and deployment status."}""",
            """{"ts":"2026-12-10T10:00:30Z","role":"tool","summary":"Bash: rg ZephyrToken src/"}""",
            """{"ts":"2026-12-10T10:01:00Z","role":"assistant","text":"Everything looks healthy on the server."}""",
        ]);
        WriteTranscript("workstation/claude/2026-12/s-body", [
            """{"ts":"2026-12-10T10:00:00Z","role":"meta","title":"Routine check","cwd":"/work/my-app"}""",
            """{"ts":"2026-12-10T10:00:00Z","role":"user","text":"Where is ZephyrToken configured in the server?"}""",
            """{"ts":"2026-12-10T10:01:00Z","role":"assistant","text":"ZephyrToken is loaded from the local config."}""",
        ]);

        using var index = new RawIndex(IndexDb, RawDir, null);
        index.Sync();

        // Verify raw_fts and raw_exchanges exist and legacy chunks_fts / pages_fts are gone.
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = IndexDb, Pooling = false }.ToString()))
        {
            conn.Open();
            var tables = conn.Query<string>("SELECT name FROM sqlite_master WHERE type = 'table'").ToHashSet(StringComparer.Ordinal);
            Assert.Contains("raw_fts", tables);
            Assert.Contains("raw_exchanges", tables);
            Assert.DoesNotContain("pages_fts", tables);
            Assert.DoesNotContain("chunks_fts", tables);
        }

        var search = new RawSearch(index, (_, _) => Task.FromResult<float[][]?>(null), (_, _, _, _) => Task.FromResult<IReadOnlyDictionary<string, double>?>(null), time: _home.Clock);

        // 10th tool in a 15-tool burst is recalled via raw find and surfaced inline as "Tool: ...".
        var toolFind = search.FindRaw("patch-target-10");
        var toolHit = Assert.Single(toolFind.Items);
        Assert.Equal(toolSessionId, toolHit.Source);
        Assert.Equal("Edit: src/module/patch-target-10.cs", toolHit.MatchedTool);
        Assert.Contains("   Tool: Edit: src/module/patch-target-10.cs", toolFind.Render(), StringComparison.Ordinal);

        // Dialogue match outranks tool-only and title-only matches under weighted BM25.
        var ranked = search.FindRaw("ZephyrToken", limit: 10, options: new RawFindOptions(Sort: "relevance"));
        Assert.Equal(3, ranked.Items.Count);
        Assert.Equal("workstation/claude/2026-12/s-body", ranked.Items[0].Source);
        Assert.Equal("workstation/claude/2026-12/s-tool", ranked.Items[1].Source);
        Assert.Equal("workstation/claude/2026-12/s-title", ranked.Items[2].Source);
    }

    [Fact]
    public void Schema_v1_database_auto_upgrades_to_v3_without_touching_capture_db()
    {
        WriteTranscript("workstation/claude/2026-12/u1", [
            """{"ts":"2026-12-10T09:00:00Z","role":"user","text":"Upgrading index schema"}""",
            """{"ts":"2026-12-10T09:01:00Z","role":"assistant","text":"Rebuilt cleanly."}""",
        ]);

        // Seed a sentinel state/capture.db that must never be touched by RawIndex.
        var stateDir = _home.PathFor("state");
        Directory.CreateDirectory(stateDir);
        var marks = new CaptureMarks(stateDir);
        marks.RecordRuns([new CaptureRunUpdate("claude", "2026-12-10T09:00:00.000Z", Succeeded: true, Captured: true, Error: null)]);
        var captureBytesBefore = File.ReadAllBytes(marks.DatabasePath);

        // Create a legacy SchemaVersion = "1" cache/index.db with chunks_fts.
        Directory.CreateDirectory(Path.GetDirectoryName(IndexDb)!);
        using (var legacy = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = IndexDb, Pooling = false }.ToString()))
        {
            legacy.Open();
            legacy.Execute("""
                CREATE TABLE meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                CREATE VIRTUAL TABLE chunks_fts USING fts5 (content, tokenize = 'unicode61');
                INSERT INTO meta (key, value) VALUES ('schema', '1');
                """);
        }

        using var index = new RawIndex(IndexDb, RawDir, null);
        index.Sync();

        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = IndexDb, Pooling = false }.ToString()))
        {
            conn.Open();
            Assert.Equal(RawIndex.SchemaVersion, conn.ExecuteScalar<string>("SELECT value FROM meta WHERE key = 'schema'"));
            Assert.Equal(1, conn.ExecuteScalar<int>("SELECT count(*) FROM raw_sessions"));
        }

        Assert.Equal(captureBytesBefore, File.ReadAllBytes(marks.DatabasePath));
        Assert.Equal("2026-12-10T09:00:00.000Z", marks.ReadRuns()["claude"].LastOkAt);
    }

    [Fact]
    public void Until_filter_uses_interval_intersection_for_multiday_sessions()
    {
        const string multiDayId = "workstation/claude/2026-11/span3";
        WriteTranscript(multiDayId, [
            """{"ts":"2026-11-10T09:00:00Z","role":"user","text":"Start on Nov 10"}""",
            """{"ts":"2026-11-12T18:00:00Z","role":"assistant","text":"Finish on Nov 12"}""",
        ]);

        using var index = new RawIndex(IndexDb, RawDir, null);
        index.Sync();
        var clock = new FixedTime(new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc);
        var reads = new ContextReads(ContextDir, RawDir, "workstation", ["claude"], index, clock);

        // Active Nov 10..Nov 12 intersects --until 2026-11-10 and --since 2026-11-11 --until 2026-11-11.
        Assert.Single(reads.RawSessions(null, null, until: "2026-11-10").Sessions);
        Assert.Single(reads.RawSessions(null, null, since: "2026-11-11", until: "2026-11-11").Sessions);
        // Does not intersect --until 2026-11-09 or --since 2026-11-13.
        Assert.Empty(reads.RawSessions(null, null, until: "2026-11-09").Sessions);
        Assert.Empty(reads.RawSessions(null, null, since: "2026-11-13").Sessions);
    }

    [Fact]
    public void Raw_exchanges_accelerates_outline_and_around_and_falls_back_when_file_changes()
    {
        const string id = "workstation/claude/2026-12/ex1";
        WriteTranscript(id, [
            """{"ts":"2026-12-10T09:00:00Z","role":"meta","title":"Outline test","cwd":"/work/my-app"}""",
            """{"ts":"2026-12-10T09:00:00Z","role":"user","text":"Turn one question"}""",
            """{"ts":"2026-12-10T09:00:10Z","role":"tool","summary":"Bash: ls"}""",
            """{"ts":"2026-12-10T09:00:20Z","role":"assistant","text":"Turn one answer"}""",
            """{"ts":"2026-12-10T09:01:00Z","role":"user","text":"Turn two question"}""",
            """{"ts":"2026-12-10T09:01:10Z","role":"assistant","text":"Turn two answer"}""",
        ]);

        using var index = new RawIndex(IndexDb, RawDir, null);
        index.Sync();
        var reads = new ContextReads(ContextDir, RawDir, "workstation", ["claude"], index, _home.Clock);

        // Indexed outline comes from raw_exchanges.
        var cachedOutline = reads.RawOutline(index.ShortIdOf(id));
        Assert.NotNull(cachedOutline);
        Assert.Equal(2, cachedOutline!.TotalTurns);
        Assert.Equal(1, cachedOutline.Turns[0].ToolCount);
        Assert.Equal(index.ShortIdOf(id), cachedOutline.ShortId);

        // Append a 3rd turn on disk WITHOUT reindexing -> hash mismatch triggers safe fallback to TranscriptScanner.
        File.AppendAllText(Path.Combine(RawDir, id + ".jsonl"),
            """{"ts":"2026-12-10T09:02:00Z","role":"user","text":"Turn three live"}""" + "\n");
        var liveOutline = reads.RawOutline(id);
        Assert.NotNull(liveOutline);
        Assert.Equal(3, liveOutline!.TotalTurns);
    }

    [Fact]
    public async Task Raw_clear_with_short_id_enforces_local_machine_ownership()
    {
        _home.HostName = "workstation";
        var contextPath = _home.PathFor("context");
        var rawPath = _home.PathFor("raw");
        var options = _home.Options();
        await TacitInit.RunAsync(options, new InitTargets(contextPath, rawPath, null, null), CancellationToken.None);

        const string localId = "workstation/claude/2026-12/local-s1";
        const string remoteId = "other-box/claude/2026-12/remote-s1";
        WriteTranscript(localId, ["""{"ts":"2026-12-10T09:00:00Z","role":"user","text":"Local session"}"""]);
        WriteTranscript(remoteId, ["""{"ts":"2026-12-10T09:00:00Z","role":"user","text":"Remote session"}"""]);

        var settings = SettingsLoader.Load(options);
        await using var service = new TacitService(
            settings,
            _home.Clock,
            NullLogger.Instance,
            (_, _) => Task.FromResult<float[][]?>(null),
            (_, _, _, _) => Task.FromResult<IReadOnlyDictionary<string, double>?>(null));
        service.Start(watch: false);

        var localShort = service.Index.ShortIdOf(localId);
        var remoteShort = service.Index.ShortIdOf(remoteId);

        // Clearing another machine's session via short id is strictly refused.
        var refused = await Assert.ThrowsAsync<TacitException>(() =>
            service.ClearRawAsync($"raw:{remoteShort}", null, CancellationToken.None));
        Assert.Equal(TacitError.RequestInvalid, refused.Error);
        Assert.True(File.Exists(Path.Combine(rawPath, remoteId + ".jsonl")));

        // Clearing this machine's session via short id succeeds.
        var cleared = await service.ClearRawAsync(localShort, null, CancellationToken.None);
        Assert.Equal(1, cleared.Removed);
        Assert.Equal("session", cleared.Scope);
        Assert.False(File.Exists(Path.Combine(rawPath, localId + ".jsonl")));
    }

    [Fact]
    public void Oversized_exchange_with_1050_char_user_keeps_user_intact_without_duplicate_role_prefix()
    {
        var longUser = "Explain every detail about the connection pool failover sequence: "
            + string.Join(' ', Enumerable.Range(1, 62).Select(i => $"clause{i:D2}_detail"));
        Assert.InRange(longUser.Length, 970, 1180);
        var assistant = "Failover drains active leases first. " + new string('b', 750);

        var lines = new[]
        {
            $$"""{"ts":"2026-12-10T09:00:00Z","role":"user","text":"{{longUser}}"}""",
            $$"""{"ts":"2026-12-10T09:00:30Z","role":"assistant","text":"{{assistant}}"}""",
        };

        var result = TranscriptChunker.TranscriptWithExchanges(lines);
        Assert.True(result.Chunks.Count >= 2);
        // Chunk 0 keeps the user turn intact (single "user: " prefix, never split and re-merged into two user lines).
        var userLineCount = result.Chunks[0].Text.Split('\n').Count(l => l.StartsWith("user: ", StringComparison.Ordinal));
        Assert.Equal(1, userLineCount);
        Assert.Contains("clause62_detail", result.Chunks[0].Text, StringComparison.Ordinal);
        // Continuation chunk carries bounded user anchor in ContextPrefix and assistant role prefix in Text.
        Assert.NotNull(result.Chunks[1].ContextPrefix);
        Assert.StartsWith("user: ", result.Chunks[1].ContextPrefix!, StringComparison.Ordinal);
        Assert.StartsWith("assistant: ", result.Chunks[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Tool_text_round_robins_when_exceeding_1500_chars_and_find_enforces_token_boundaries()
    {
        const string id = "workstation/claude/2026-12/tool-budget";
        var lines = new List<string>
        {
            """{"ts":"2026-12-10T09:00:00Z","role":"meta","title":"Large tool burst","cwd":"/work/my-app"}""",
            """{"ts":"2026-12-10T09:00:00Z","role":"user","text":"Check port and id settings in cargo workspace"}""",
        };
        // 30 verbose Bash commands (~2,100 chars total) followed by a distinct Edit tool summary that round-robin must preserve.
        for (var i = 1; i <= 30; i++)
            lines.Add($$"""{"ts":"2026-12-10T09:00:{{i:D2}}Z","role":"tool","summary":"Bash: cargo run --bin worker --step {{i:D2}} --config /work/my-app/config/validation-{{i:D2}}.toml"}""");
        lines.Add("""{"ts":"2026-12-10T09:00:40Z","role":"tool","summary":"Edit: src/export/sentinel_router_xyz.cs"}""");
        lines.Add("""{"ts":"2026-12-10T09:01:00Z","role":"assistant","text":"Verified port binding and id routing with foobar fallback."}""");
        WriteTranscript(id, lines);

        using var index = new RawIndex(IndexDb, RawDir, null);
        index.Sync();

        // tool_text must respect the 1,500-char cap while preserving the Edit tool via type round-robin.
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = IndexDb, Pooling = false }.ToString()))
        {
            conn.Open();
            var toolText = conn.ExecuteScalar<string>("SELECT tool_text FROM chunks WHERE source = @s", new { s = id })!;
            Assert.InRange(toolText.Length, 100, TranscriptChunker.MaxToolFtsLength);
            Assert.Contains("sentinel_router_xyz.cs", toolText, StringComparison.Ordinal);
        }

        var search = new RawSearch(
            index,
            (_, _) => Task.FromResult<float[][]?>(null),
            (_, _, _, _) => Task.FromResult<IReadOnlyDictionary<string, double>?>(null),
            time: _home.Clock);

        // Late Edit tool is recalled and shown inline as Tool: ...
        var editHit = Assert.Single(search.FindRaw("sentinel_router_xyz").Items);
        Assert.Contains("Edit: src/export/sentinel_router_xyz.cs", editHit.MatchedTool, StringComparison.Ordinal);

        // Short ASCII words matching only inside dialogue must NOT false-match substrings in tool paths/commands
        // ("id" in "validation", "port" in "export", "go" in "cargo").
        Assert.Null(Assert.Single(search.FindRaw("id").Items).MatchedTool);
        Assert.Null(Assert.Single(search.FindRaw("port").Items).MatchedTool);
        // Prefix wildcard matches tool tokens by token prefix.
        var prefixHit = Assert.Single(search.FindRaw("validat*").Items);
        Assert.Contains("validation-", prefixHit.MatchedTool, StringComparison.Ordinal);
    }

    [Fact]
    public void Around_uses_raw_exchanges_cache_with_live_fallback_and_bulk_short_ids_handle_collisions()
    {
        // Create 20 sessions (> 16 bulk threshold) to exercise the covering-index ShortIds path.
        var ids = new List<string>();
        for (var i = 1; i <= 20; i++)
        {
            var sid = $"workstation/claude/2026-12/bulk-{i:D2}";
            ids.Add(sid);
            WriteTranscript(sid, [
                """{"ts":"2026-12-10T09:00:00Z","role":"meta","title":"Bulk","cwd":"/work/my-app"}""",
                """{"ts":"2026-12-10T09:00:00Z","role":"system","text":"Ignored non-dialogue role"}""",
                """{"ts":"2026-12-10T09:00:01Z","role":"user","text":"Turn 1"}""",
                """{"ts":"2026-12-10T09:00:02Z","role":"assistant","text":"Answer 1"}""",
                """{"ts":"2026-12-10T09:01:00Z","role":"user","text":"Turn 2"}""",
                """{"ts":"2026-12-10T09:01:02Z","role":"assistant","text":"Answer 2"}""",
            ]);
        }

        // Unindexed canonical ID still reads directly from disk without SearchIndex rows.
        using var index = new RawIndex(IndexDb, RawDir, null);
        var reads = new ContextReads(ContextDir, RawDir, "workstation", ["claude"], index, _home.Clock);
        var direct = reads.Raw(ids[0] + "#L3-4", around: 1);
        Assert.NotNull(direct);
        Assert.Equal(3, direct!.From);
        Assert.Equal(6, direct.To);

        // Index all 20 sessions; raw_exchanges skips the unknown "system" role identically to TranscriptScanner.
        index.Sync();
        var cachedOutline = reads.RawOutline(ids[0]);
        Assert.NotNull(cachedOutline);
        Assert.Equal(2, cachedOutline!.TotalTurns);
        Assert.Equal(3, cachedOutline.Turns[0].LineFrom);

        var cachedAround = reads.Raw(ids[0] + "#L3-4", around: 1);
        Assert.NotNull(cachedAround);
        Assert.Equal(3, cachedAround!.From);
        Assert.Equal(6, cachedAround.To);

        // Append turn 3 without reindexing -> around falls back to TranscriptScanner and includes turn 3.
        File.AppendAllText(Path.Combine(RawDir, ids[0] + ".jsonl"),
            """{"ts":"2026-12-10T09:02:00Z","role":"user","text":"Turn 3"}""" + "\n"
            + """{"ts":"2026-12-10T09:02:02Z","role":"assistant","text":"Answer 3"}""" + "\n");
        var liveAround = reads.Raw(ids[0] + "#L5-6", around: 1);
        Assert.NotNull(liveAround);
        Assert.Equal(3, liveAround!.From);
        Assert.Equal(8, liveAround.To);

        // Inject an 8-char hash collision on ids[19] in raw_sessions and verify bulk ShortIds (>16) extends uniquely.
        var targetHash = ContentHash.Of(ids[0]);
        var collidingHash = targetHash[..8] + (targetHash[8] == 'a' ? 'b' : 'a') + targetHash[9..];
        using (var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = IndexDb, Pooling = false }.ToString()))
        {
            conn.Open();
            conn.Execute("UPDATE raw_sessions SET id_hash = @hash WHERE id = @id", new { hash = collidingHash, id = ids[19] });
        }

        var bulkMap = index.ShortIds(ids);
        Assert.Equal(20, bulkMap.Count);
        Assert.Equal(9, bulkMap[ids[0]].Length);
        Assert.Equal(targetHash[..9], bulkMap[ids[0]]);
        Assert.Equal(8, bulkMap[ids[1]].Length);
    }

    [Fact]
    public void Outline_cached_and_fallback_paths_match_field_for_field_and_find_enforces_session_404_and_tool_clauses()
    {
        const string id = "workstation/claude/2026-12/parity";
        var path = Path.Combine(RawDir, id + ".jsonl");
        WriteTranscript(id, [
            """{"ts":"2026-12-10T17:00:00+08:00","role":"meta","title":"Parity","cwd":"/work/my-app"}""",
            """{"ts":"2026-12-10T17:00:01+08:00","role":"user","text":"Explain alpha and beta together"}""",
            """{"ts":"2026-12-10T17:00:02+08:00","role":"tool","summary":"Bash: alpha only command"}""",
            """{"ts":"2026-12-10T17:00:03+08:00","role":"tool","summary":"Bash: gamma unique helper"}""",
            """{"ts":"2026-12-10T17:00:04+08:00","role":"assistant","text":"  alpha beta explained  "}""",
        ]);

        using var index = new RawIndex(IndexDb, RawDir, null);
        index.Sync();
        var reads = new ContextReads(ContextDir, RawDir, "workstation", ["claude"], index, _home.Clock);

        // Compare indexed raw_exchanges path with direct TranscriptScanner fallback on identical bytes.
        var cached = reads.RawOutline(id)!;
        var bytes = File.ReadAllBytes(path);
        var fallback = TranscriptScanner.ScanOutline(id, bytes) with { ShortId = cached.ShortId };
        Assert.Equal(cached.TotalLines, fallback.TotalLines);
        Assert.Equal(cached.TotalTurns, fallback.TotalTurns);
        Assert.Equal(cached.Turns, fallback.Turns);
        Assert.Equal("2026-12-10T09:00:01.000Z", cached.Turns[0].Timestamp);
        Assert.Equal("alpha beta explained".Length, cached.Turns[0].AssistantChars);

        // Nonexistent canonical id in LocateRaw must throw ContextNotFound (matching short-id 404).
        var search = new RawSearch(index, (_, _) => Task.FromResult<float[][]?>(null), (_, _, _, _) => Task.FromResult<IReadOnlyDictionary<string, double>?>(null), time: _home.Clock);
        var missingEx = Assert.Throws<TacitException>(() =>
            search.LocateRaw("raw:workstation/claude/2026-12/nope", "alpha"));
        Assert.Equal(TacitError.ContextNotFound, missingEx.Error);

        // When body already satisfies both "alpha" and "beta", a tool line matching only "alpha" must NOT be shown.
        var bothInBody = Assert.Single(search.FindRaw("alpha beta").Items);
        Assert.Null(bothInBody.MatchedTool);

        // Cross-field AND hit: "alpha" is in dialogue and "gamma" is only in the tool line -> surface that tool line.
        var crossField = Assert.Single(search.FindRaw("alpha gamma").Items);
        Assert.Equal("Bash: gamma unique helper", crossField.MatchedTool);

        // Multi-chunk session: ordinal > 0 header excludes title, so a query combining a title word ("redis") with a
        // later-chunk dialogue word ("firewall") must surface the tool line that supplied "redis".
        const string multiId = "workstation/claude/2026-12/multi-header";
        var filler = new string('x', 1300);
        WriteTranscript(multiId, [
            """{"ts":"2026-12-10T10:00:00Z","role":"meta","title":"Redis cluster migration","cwd":"/work/my-app"}""",
            """{"ts":"2026-12-10T10:00:01Z","role":"user","text":"Initial migration setup."}""",
            $$"""{"ts":"2026-12-10T10:00:02Z","role":"assistant","text":"{{filler}}"}""",
            """{"ts":"2026-12-10T10:01:00Z","role":"user","text":"Check the firewall rules now."}""",
            """{"ts":"2026-12-10T10:01:01Z","role":"tool","summary":"Bash: redis-cli -p 6379 ping"}""",
            """{"ts":"2026-12-10T10:01:02Z","role":"assistant","text":"Firewall allows the port."}""",
        ]);
        index.Sync();
        var laterChunkHit = Assert.Single(search.FindRaw("redis firewall").Items);
        Assert.Equal(multiId, laterChunkHit.Source);
        Assert.Equal("Bash: redis-cli -p 6379 ping", laterChunkHit.MatchedTool);
    }
}
