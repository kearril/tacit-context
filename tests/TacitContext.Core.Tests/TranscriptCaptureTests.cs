using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using TacitContext.Core.Transcripts;

namespace TacitContext.Core.Tests;

public sealed class TranscriptCaptureTests : IDisposable
{
    private readonly TestHome _home = new();
    private readonly CapturingLoggerFactory _logs = new();

    public TranscriptCaptureTests()
    {
        Directory.CreateDirectory(Raw);
        TestHome.Git(Raw, "init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(Raw, ".gitattributes"), "* text=auto eol=lf\n");
        TestHome.Git(Raw, "add", ".gitattributes");
        TestHome.Git(Raw, "commit", "-q", "-m", "init");
    }

    public void Dispose() => _home.Dispose();

    private string Raw => _home.PathFor("raw");
    private string State => _home.PathFor("state");

    private TranscriptCollector Collector(TimeSpan? pluginTimeout = null) =>
        new(Raw, State, "dev-box", TimeSpan.FromMinutes(5), _home.Clock, _logs.CreateLogger("capture"), pluginTimeout);

    private string WriteScript(string name, string body)
    {
        var path = _home.PathFor(Path.Combine("scripts", name));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, body);
        return path;
    }

    private static TranscriptSource PluginSource(string client, string scriptPath) =>
        new(client, [TestHome.PythonExecutable, scriptPath]);

    private string RawText(string relative) => File.ReadAllText(Path.Combine(Raw, relative));

    private static List<JsonElement> Records(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonDocument.Parse(line).RootElement.Clone())
            .ToList();

    [Fact]
    public async Task Plugin_protocol_runs_once_per_source_redacts_validates_and_persists_capture_db()
    {
        var receivedFile = _home.PathFor("received.json");
        var countFile = _home.PathFor("count.txt");
        var longSummary = "Bash: deploy " + new string('x', 200) + " token=supersecret12345";
        var homeDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var cwdUnderHome = Path.Combine(homeDir, "work", "my-app");

        var script = WriteScript("mock_plugin.py", $$"""
            import json, os, sys
            req = json.loads(sys.stdin.read())
            with open({{JsonSerializer.Serialize(receivedFile)}}, "w", encoding="utf-8") as f:
                json.dump(req, f)
            cnt_path = {{JsonSerializer.Serialize(countFile)}}
            n = int(open(cnt_path).read()) + 1 if os.path.exists(cnt_path) else 1
            open(cnt_path, "w").write(str(n))

            events = [
                {
                    "type": "session",
                    "key": "proj/s1",
                    "id": "s1",
                    "cursor": "c1",
                    "meta": {"title": "Fix lock with Bearer eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.abc123456789\nsecond line", "cwd": {{JsonSerializer.Serialize(cwdUnderHome)}}},
                    "entries": [
                        {"ts": "2026-11-01T10:00:00Z", "role": "user", "text": "Use sk-1234567890abcdef123456 for auth."},
                        {"ts": "2026-11-01T10:00:02Z", "role": "tool", "summary": {{JsonSerializer.Serialize(longSummary)}}},
                        {"ts": "2026-11-01T10:00:05Z", "role": "assistant", "text": "Rotated the key safely."},
                        {"ts": "2026-11-01T10:00:06Z", "role": "unknown_role", "text": "ignored"},
                    ],
                },
                {"type": "skip", "key": "proj/tiny", "cursor": "c-tiny"},
                {"type": "waiting", "count": 2},
                {"type": "session", "key": "proj/bad-id", "id": "../escape", "cursor": "c-bad", "entries": [{"ts": "2026-11-01T10:00:00Z", "role": "user", "text": "evil"}]},
                {"type": "session", "key": "proj/tool-only", "id": "tool-only", "cursor": "c-tool", "entries": [{"ts": "2026-11-01T10:00:00Z", "role": "tool", "summary": "Bash: ls"}]},
            ]
            for ev in events:
                if ev.get("key") is not None and req["known"].get(ev["key"]) == ev.get("cursor"):
                    continue
                print(json.dumps(ev))
            """);

        var collector = Collector();
        var scan = await collector.ScanAsync([PluginSource("claude", script)], dryRun: false, CancellationToken.None);

        Assert.Equal("1", File.ReadAllText(countFile));
        using (var reqDoc = JsonDocument.Parse(File.ReadAllText(receivedFile)))
        {
            var req = reqDoc.RootElement;
            Assert.Equal("1.1", req.GetProperty("version").GetString());
            Assert.Equal("claude", req.GetProperty("client").GetString());
            Assert.Equal("dev-box", req.GetProperty("machine").GetString());
            Assert.Equal(5, req.GetProperty("idleMinutes").GetInt32());
            Assert.False(req.GetProperty("force").GetBoolean());
            Assert.False(req.TryGetProperty("sessionsDir", out _));
        }

        Assert.Equal((1, 0, 2, 2), (scan.Added, scan.Updated, scan.Waiting, scan.Skipped));
        Assert.True(scan.Redactions >= 3);
        Assert.Single(scan.Clients);
        Assert.Null(scan.Clients[0].Error);

        // Escaped id and tool-only session were never written to disk.
        Assert.False(File.Exists(Path.Combine(Raw, "dev-box/claude/2026-11/tool-only.jsonl")));
        Assert.False(File.Exists(Path.Combine(Raw, "dev-box/claude/escape.jsonl")));

        var archive = "dev-box/claude/2026-11/s1.jsonl";
        var text = RawText(archive);
        Assert.DoesNotContain("sk-1234567890abcdef123456", text, StringComparison.Ordinal);
        Assert.DoesNotContain("supersecret12345", text, StringComparison.Ordinal);
        Assert.DoesNotContain("eyJhbGciOiJIUzI1NiJ9", text, StringComparison.Ordinal);

        var rows = Records(text);
        Assert.Equal("meta", rows[0].GetProperty("role").GetString());
        Assert.DoesNotContain('\n', rows[0].GetProperty("title").GetString()!);
        Assert.Equal("~/work/my-app", rows[0].GetProperty("cwd").GetString());
        Assert.Equal("2026-11-01T10:00:00.000Z", rows[1].GetProperty("ts").GetString());
        Assert.True(rows[2].GetProperty("summary").GetString()!.Length <= 160);
        Assert.Equal(4, rows.Count); // meta + user + tool + assistant

        // capture.db persisted marks and git committed the archive.
        Assert.True(File.Exists(Path.Combine(State, "capture.db")));
        Assert.Contains("raw: capture sessions on dev-box", TestHome.Git(Raw, "log", "-1", "--format=%s"), StringComparison.Ordinal);
        var marks = collector.Marks.ReadClient("claude");
        Assert.Equal(("c1", archive), marks["proj/s1"]);
        Assert.Equal(("c-tiny", ""), marks["proj/tiny"]);
        Assert.Equal(("c-tool", ""), marks["proj/tool-only"]);

        // Second scan sends known cursors back and skips unchanged & skipped sessions.
        var second = await collector.ScanAsync([PluginSource("claude", script)], dryRun: false, CancellationToken.None);
        Assert.Equal((0, 0, 2, 0), (second.Added, second.Updated, second.Waiting, second.Skipped));
    }

    [Fact]
    public async Task Cross_month_resume_updates_in_place_and_skip_preserves_existing_output()
    {
        var modeFile = _home.PathFor("mode.txt");
        File.WriteAllText(modeFile, "v1");
        var script = WriteScript("resume.py", $$"""
            import json, sys
            req = json.loads(sys.stdin.read())
            mode = open({{JsonSerializer.Serialize(modeFile)}}).read().strip()
            if mode == "v1":
                print(json.dumps({
                    "type": "session", "key": "k1", "id": "s1", "cursor": "c1",
                    "entries": [{"ts": "2026-10-31T23:50:00Z", "role": "user", "text": "Start in October."}]
                }))
            elif mode == "v2":
                print(json.dumps({
                    "type": "session", "key": "k1", "id": "s1", "cursor": "c2",
                    "entries": [
                        {"ts": "2026-11-01T00:10:00Z", "role": "user", "text": "Resumed in November."},
                        {"ts": "2026-11-01T00:11:00Z", "role": "assistant", "text": "Continued seamlessly."}
                    ]
                }))
            elif mode == "skip":
                print(json.dumps({"type": "skip", "key": "k1", "cursor": "c3"}))
            """);

        var collector = Collector();
        var src = PluginSource("claude", script);

        var first = await collector.ScanAsync([src], dryRun: false, CancellationToken.None);
        Assert.Equal(1, first.Added);
        Assert.True(File.Exists(Path.Combine(Raw, "dev-box/claude/2026-10/s1.jsonl")));

        // Even with --rescan (known={}), host keeps (client, key) -> output and updates October file in place.
        File.WriteAllText(modeFile, "v2");
        var resumed = await collector.ScanAsync([src], dryRun: false, CancellationToken.None, rescan: true);
        Assert.Equal((0, 1), (resumed.Added, resumed.Updated));
        Assert.False(File.Exists(Path.Combine(Raw, "dev-box/claude/2026-11/s1.jsonl")));
        Assert.Contains("Resumed in November.", RawText("dev-box/claude/2026-10/s1.jsonl"), StringComparison.Ordinal);

        // Receiving skip for an already archived key updates cursor without deleting the file or clearing output.
        File.WriteAllText(modeFile, "skip");
        var skipped = await collector.ScanAsync([src], dryRun: false, CancellationToken.None);
        Assert.Equal(1, skipped.Skipped);
        Assert.True(File.Exists(Path.Combine(Raw, "dev-box/claude/2026-10/s1.jsonl")));
        Assert.Equal(("c3", "dev-box/claude/2026-10/s1.jsonl"), collector.Marks.ReadClient("claude")["k1"]);
    }

    [Fact]
    public async Task Collision_checks_capture_marks_only_so_empty_db_over_existing_files_does_not_duplicate()
    {
        // Pre-existing archive on disk while capture.db is empty.
        var existing = Path.Combine(Raw, "dev-box/claude/2026-11/same.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(existing)!);
        File.WriteAllText(existing, """{"ts":"2026-11-01T10:00:00.000Z","role":"user","text":"Already archived"}""" + "\n");

        var script = WriteScript("collision.py", """
            import json, sys
            sys.stdin.read()
            print(json.dumps({
                "type": "session", "key": "folder-a/same", "id": "same", "cursor": "c1",
                "entries": [{"ts": "2026-11-01T10:00:00Z", "role": "user", "text": "Already archived"}]
            }))
            print(json.dumps({
                "type": "session", "key": "folder-b/same", "id": "same", "cursor": "c2",
                "entries": [{"ts": "2026-11-01T10:05:00Z", "role": "user", "text": "Different session with same id"}]
            }))
            """);

        var collector = Collector();
        var scan = await collector.ScanAsync([PluginSource("claude", script)], dryRun: false, CancellationToken.None);

        // First session matched existing disk file byte-for-byte (no duplicate -hash file, 0 added/updated);
        // second session with a different key collided with folder-a/same in capture_marks and got a -<8hash> suffix.
        Assert.Equal((1, 0), (scan.Added, scan.Updated));
        var marks = collector.Marks.ReadClient("claude");
        Assert.Equal("dev-box/claude/2026-11/same.jsonl", marks["folder-a/same"].Output);
        Assert.StartsWith("dev-box/claude/2026-11/same-", marks["folder-b/same"].Output, StringComparison.Ordinal);
        Assert.EndsWith(".jsonl", marks["folder-b/same"].Output, StringComparison.Ordinal);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(Raw, "dev-box/claude/2026-11"), "*.jsonl").Length);
    }

    [Fact]
    public async Task Failing_or_timed_out_plugin_discards_partial_output_without_blocking_other_clients()
    {
        var brokenScript = WriteScript("broken.py", """
            import json, sys
            sys.stdin.read()
            print(json.dumps({
                "type": "session", "key": "partial", "id": "partial", "cursor": "c1",
                "entries": [{"ts": "2026-11-01T10:00:00Z", "role": "user", "text": "Must be discarded"}]
            }), flush=True)
            sys.stderr.write("database corrupted\n")
            sys.exit(7)
            """);
        var slowScript = WriteScript("slow.py", """
            import sys, time
            sys.stdin.read()
            time.sleep(10)
            """);
        var goodScript = WriteScript("good.py", """
            import json, sys
            sys.stdin.read()
            print(json.dumps({
                "type": "session", "key": "ok", "id": "ok", "cursor": "c1",
                "entries": [{"ts": "2026-11-01T10:00:00Z", "role": "user", "text": "Captured cleanly."}]
            }))
            """);

        var collector = Collector(pluginTimeout: TimeSpan.FromSeconds(2));
        var scan = await collector.ScanAsync(
            [PluginSource("broken", brokenScript), PluginSource("slow", slowScript), PluginSource("good", goodScript)],
            dryRun: false,
            CancellationToken.None);

        Assert.Equal(1, scan.Added);
        Assert.Equal(3, scan.Clients.Count);
        Assert.Contains("code 7", scan.Clients[0].Error, StringComparison.Ordinal);
        Assert.Contains("database corrupted", scan.Clients[0].Error, StringComparison.Ordinal);
        Assert.Contains("timed out", scan.Clients[1].Error, StringComparison.Ordinal);
        Assert.Null(scan.Clients[2].Error);
        Assert.Equal(1, scan.Clients[2].Added);

        // Partial output from broken client was never written or marked; good client succeeded.
        Assert.False(File.Exists(Path.Combine(Raw, "dev-box/broken/2026-11/partial.jsonl")));
        Assert.Empty(collector.Marks.ReadClient("broken"));
        Assert.True(File.Exists(Path.Combine(Raw, "dev-box/good/2026-11/ok.jsonl")));
    }

    [Fact]
    public async Task Dry_run_does_not_write_files_commit_git_or_create_capture_db()
    {
        var script = WriteScript("dry.py", """
            import json, sys
            sys.stdin.read()
            print(json.dumps({
                "type": "session", "key": "k1", "id": "s1", "cursor": "c1",
                "entries": [{"ts": "2026-11-01T10:00:00Z", "role": "user", "text": "Dry run test."}]
            }))
            """);

        var scan = await Collector().ScanAsync([PluginSource("claude", script)], dryRun: true, CancellationToken.None);

        Assert.Equal(1, scan.Added);
        Assert.False(File.Exists(Path.Combine(Raw, "dev-box/claude/2026-11/s1.jsonl")));
        Assert.False(File.Exists(Path.Combine(State, "capture.db")));
        Assert.Equal("init", TestHome.Git(Raw, "log", "-1", "--format=%s").Trim());
    }

    [Fact]
    public async Task Capture_runs_track_success_no_change_failure_redaction_truncation_and_recovery()
    {
        var flagFile = _home.PathFor("fail-flag.txt");
        var claudeScript = WriteScript("claude-obs.py", $$"""
            import json, os, sys
            req = json.loads(sys.stdin.read())
            flag = {{JsonSerializer.Serialize(flagFile)}}
            if os.path.exists(flag):
                mode = open(flag, encoding="utf-8").read().strip()
                if mode == "fail":
                    sys.stderr.write(
                        "Traceback (most recent call last):\n"
                        + "  File \"claude.py\", line 42\n"
                        + "Authorization: Bearer sk-secret-1234567890abcdefghijklmnop\n"
                        + ("noise " * 60)
                        + "\nKeyError: 'messages'\n"
                    )
                    sys.exit(7)
            if req["known"].get("k1") != "c1":
                print(json.dumps({
                    "type": "session", "key": "k1", "id": "s1", "cursor": "c1",
                    "entries": [{"ts": "2026-11-01T10:00:00Z", "role": "user", "text": "Captured once."}]
                }))
            """);
        var otherScript = WriteScript("other-obs.py", """
            import sys
            sys.stdin.read()
            """);

        var collector = Collector();
        var t0 = TranscriptCollector.Iso(_home.Clock.GetUtcNow());

        // 1. First scan produces a new session -> all three timestamps set, lastError null.
        var first = await collector.ScanAsync([PluginSource("claude", claudeScript), PluginSource("omp", otherScript)], dryRun: false, CancellationToken.None);
        Assert.Equal(1, first.Added);
        var afterFirst = collector.Marks.ReadRuns();
        Assert.Equal(t0, afterFirst["claude"].LastRunAt);
        Assert.Equal(t0, afterFirst["claude"].LastOkAt);
        Assert.Equal(t0, afterFirst["claude"].LastCapturedAt);
        Assert.Null(afterFirst["claude"].LastError);
        Assert.Equal(t0, afterFirst["omp"].LastRunAt);
        Assert.Equal(t0, afterFirst["omp"].LastOkAt);
        Assert.Null(afterFirst["omp"].LastCapturedAt);
        Assert.Null(afterFirst["omp"].LastError);

        // 2. Subsequent no-change scan advances lastRunAt & lastOkAt but keeps lastCapturedAt.
        _home.Clock.Elapse(TimeSpan.FromHours(2));
        var t1 = TranscriptCollector.Iso(_home.Clock.GetUtcNow());
        var second = await collector.ScanAsync([PluginSource("claude", claudeScript)], dryRun: false, CancellationToken.None);
        Assert.Equal((0, 0), (second.Added, second.Updated));
        var afterSecond = collector.Marks.ReadRuns();
        Assert.Equal(t1, afterSecond["claude"].LastRunAt);
        Assert.Equal(t1, afterSecond["claude"].LastOkAt);
        Assert.Equal(t0, afterSecond["claude"].LastCapturedAt);
        Assert.Null(afterSecond["claude"].LastError);
        // Single-client scan leaves other clients untouched.
        Assert.Equal(t0, afterSecond["omp"].LastRunAt);

        // 3. Dry-run failure must NOT overwrite persisted run status.
        File.WriteAllText(flagFile, "fail");
        _home.Clock.Elapse(TimeSpan.FromMinutes(10));
        var dryFailed = await collector.ScanAsync([PluginSource("claude", claudeScript)], dryRun: true, CancellationToken.None);
        Assert.NotNull(dryFailed.Clients[0].Error);
        Assert.Equal(afterSecond["claude"], collector.Marks.ReadRuns()["claude"]);

        // 4. Real failure redacts secrets, collapses newlines, keeps exit-code prefix, truncates <= 240 chars,
        //    preserves lastOkAt/lastCapturedAt, and does not disturb healthy peers.
        _home.Clock.Elapse(TimeSpan.FromMinutes(20));
        var t2 = TranscriptCollector.Iso(_home.Clock.GetUtcNow());
        var failed = await collector.ScanAsync([PluginSource("claude", claudeScript), PluginSource("omp", otherScript)], dryRun: false, CancellationToken.None);
        Assert.NotNull(failed.Clients[0].Error);
        Assert.Null(failed.Clients[1].Error);
        var afterFail = collector.Marks.ReadRuns();
        var claudeFail = afterFail["claude"];
        Assert.Equal(t2, claudeFail.LastRunAt);
        Assert.Equal(t1, claudeFail.LastOkAt);
        Assert.Equal(t0, claudeFail.LastCapturedAt);
        Assert.NotNull(claudeFail.LastError);
        Assert.StartsWith("Plugin exited with code 7: ", claudeFail.LastError, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', claudeFail.LastError);
        Assert.DoesNotContain('\r', claudeFail.LastError);
        Assert.True(claudeFail.LastError.Length <= 240, $"Expected <= 240 chars, got {claudeFail.LastError.Length}.");
        Assert.DoesNotContain("sk-secret-", claudeFail.LastError, StringComparison.Ordinal);
        Assert.Contains("KeyError: 'messages'", claudeFail.LastError, StringComparison.Ordinal);
        Assert.Equal(t2, afterFail["omp"].LastOkAt);
        Assert.Null(afterFail["omp"].LastError);

        // Also check short stderr secret is explicitly redacted to [REDACTED], and logged stderr is redacted too.
        var shortRedacted = TranscriptCollector.FormatRunError(
            "Plugin exited with code 2.",
            "Plugin exited with code 2: ",
            "fail\nAuthorization: Bearer sk-short-1234567890abcdefghij");
        Assert.StartsWith("Plugin exited with code 2: ", shortRedacted, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", shortRedacted, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-short-", shortRedacted, StringComparison.Ordinal);
        Assert.DoesNotContain('\n', shortRedacted);
        Assert.Contains(_logs.Entries, entry => entry.Message.Contains("[REDACTED]", StringComparison.Ordinal));
        Assert.DoesNotContain(_logs.Entries, entry => entry.Message.Contains("sk-secret-", StringComparison.Ordinal));

        // Surrogate-pair boundary safety: emoji spanning the truncation cut must never yield an unpaired surrogate.
        var emojiDetail = new string('a', 50) + string.Concat(Enumerable.Repeat("🔥", 140));
        var emojiTruncated = TranscriptCollector.FormatRunError("Plugin exited with code 1.", "Plugin exited with code 1: ", emojiDetail);
        Assert.True(emojiTruncated.Length <= 240);
        for (var i = 0; i < emojiTruncated.Length; i++)
        {
            if (char.IsHighSurrogate(emojiTruncated[i]))
                Assert.True(i + 1 < emojiTruncated.Length && char.IsLowSurrogate(emojiTruncated[i + 1]));
            else if (char.IsLowSurrogate(emojiTruncated[i]))
                Assert.True(i > 0 && char.IsHighSurrogate(emojiTruncated[i - 1]));
        }

        // 5. Persisted across fresh CaptureMarks instances (service restart).
        var reloaded = new CaptureMarks(State).ReadRuns();
        Assert.Equal(claudeFail, reloaded["claude"]);
        Assert.Equal(afterFail["omp"], reloaded["omp"]);

        // 6. Recovery clears lastError and advances lastOkAt while retaining lastCapturedAt.
        File.Delete(flagFile);
        _home.Clock.Elapse(TimeSpan.FromMinutes(15));
        var t3 = TranscriptCollector.Iso(_home.Clock.GetUtcNow());
        var recovered = await collector.ScanAsync([PluginSource("claude", claudeScript)], dryRun: false, CancellationToken.None);
        Assert.Null(recovered.Clients[0].Error);
        var afterRecover = collector.Marks.ReadRuns()["claude"];
        Assert.Equal(t3, afterRecover.LastRunAt);
        Assert.Equal(t3, afterRecover.LastOkAt);
        Assert.Equal(t0, afterRecover.LastCapturedAt);
        Assert.Null(afterRecover.LastError);
    }

    [Fact]
    public async Task Commit_failure_still_persists_plugin_errors_and_no_write_runs_without_advancing_uncommitted_client()
    {
        var writerScript = WriteScript("commit-writer.py", """
            import json, sys
            req = json.loads(sys.stdin.read())
            if req["known"].get("k1") != "c1":
                print(json.dumps({
                    "type": "session", "key": "k1", "id": "s1", "cursor": "c1",
                    "entries": [{"ts": "2026-11-01T10:00:00Z", "role": "user", "text": "Initial committed session."}]
                }))
            elif req["known"].get("k2") != "c2":
                print(json.dumps({
                    "type": "session", "key": "k2", "id": "s2", "cursor": "c2",
                    "entries": [{"ts": "2026-11-01T11:00:00Z", "role": "user", "text": "Session blocked by index.lock."}]
                }))
            """);
        var noopScript = WriteScript("commit-noop.py", "import sys\nsys.stdin.read()\n");
        var brokenScript = WriteScript("commit-broken.py", "import sys\nsys.stdin.read()\nsys.stderr.write('parser crash')\nsys.exit(4)\n");

        var collector = Collector();
        var t0 = TranscriptCollector.Iso(_home.Clock.GetUtcNow());
        await collector.ScanAsync([PluginSource("writer", writerScript), PluginSource("noop", noopScript)], dryRun: false, CancellationToken.None);
        var writerBefore = collector.Marks.ReadRuns()["writer"];
        Assert.Equal(t0, writerBefore.LastCapturedAt);

        // Lock raw/.git so CommitAsync fails while writer has a new session to commit.
        _home.Clock.Elapse(TimeSpan.FromHours(1));
        var t1 = TranscriptCollector.Iso(_home.Clock.GetUtcNow());
        var lockFile = Path.Combine(Raw, ".git", "index.lock");
        File.WriteAllText(lockFile, "locked");
        try
        {
            await Assert.ThrowsAsync<TacitContext.Core.TacitException>(() => collector.ScanAsync(
                [PluginSource("writer", writerScript), PluginSource("noop", noopScript), PluginSource("broken", brokenScript)],
                dryRun: false,
                CancellationToken.None));
        }
        finally
        {
            File.Delete(lockFile);
        }

        var after = new CaptureMarks(State).ReadRuns();
        // Writer failed during host git commit: keep prior run status untouched (neither advanced nor blamed as plugin error).
        Assert.Equal(writerBefore, after["writer"]);
        // No-write and plugin-error siblings still persisted their runs cleanly.
        Assert.Equal(t1, after["noop"].LastRunAt);
        Assert.Equal(t1, after["noop"].LastOkAt);
        Assert.Null(after["noop"].LastError);
        Assert.Equal(t1, after["broken"].LastRunAt);
        Assert.Contains("code 4", after["broken"].LastError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Capture_masks_context7_tokens_across_all_fields()
    {
        const string key = "ctx7sk-9fK2mZ7pQ4vR8sT1wX3yA6bC0dE5gH2jK8lM";
        var script = WriteScript("ctx7.py", $$"""
            import json, sys
            sys.stdin.read()
            sys.stderr.write("setup stderr Authorization: Bearer {{key}}\n")
            print(json.dumps({
                "type": "session", "key": "ctx", "id": "ctx7", "cursor": "c1",
                "meta": {"title": "Setup {{key}}", "cwd": "/work/{{key}}"},
                "entries": [
                    {"ts": "2026-11-01T10:00:00Z", "role": "user", "text": "export CONTEXT7_API_KEY={{key}}\nAuthorization: Bearer {{key}}"},
                    {"ts": "2026-11-01T10:00:01Z", "role": "tool", "summary": "curl -H 'CONTEXT7_API_KEY: {{key}}'"},
                    {"ts": "2026-11-01T10:00:02Z", "role": "assistant", "text": "CONTEXT7_API_KEY: {{key}}"},
                ],
            }))
            """);

        var scan = await Collector().ScanAsync([PluginSource("claude", script)], dryRun: false, CancellationToken.None);

        Assert.Null(scan.Clients[0].Error);
        Assert.Equal(1, scan.Added);
        Assert.Equal(7, scan.Redactions);
        var text = RawText("dev-box/claude/2026-11/ctx7.jsonl");
        Assert.DoesNotContain(key, text, StringComparison.Ordinal);
        Assert.DoesNotContain(_logs.Entries, entry => entry.Message.Contains(key, StringComparison.Ordinal));

        var rows = Records(text);
        Assert.Equal("meta", rows[0].GetProperty("role").GetString());
        Assert.Contains("[REDACTED]", rows[0].GetProperty("title").GetString()!, StringComparison.Ordinal);
        Assert.DoesNotContain(key, rows[0].GetProperty("title").GetString()!, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", rows[0].GetProperty("cwd").GetString()!, StringComparison.Ordinal);
        Assert.Contains("export CONTEXT7_API_KEY=[REDACTED]", rows[1].GetProperty("text").GetString()!, StringComparison.Ordinal);
        Assert.Contains("Authorization: Bearer [REDACTED]", rows[1].GetProperty("text").GetString()!, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", rows[2].GetProperty("summary").GetString()!, StringComparison.Ordinal);
        Assert.Equal("CONTEXT7_API_KEY: [REDACTED]", rows[3].GetProperty("text").GetString());
    }

    [Fact]
    public async Task Redaction_failure_skips_writes_and_marks_then_retries()
    {
        const string key = "ctx7sk-9fK2mZ7pQ4vR8sT1wX3yA6bC0dE5gH2jK8lM";
        var script = WriteScript("redact-fail.py", $$"""
            import json, sys
            sys.stdin.read()
            sys.stderr.write("Authorization: Bearer {{key}}\n")
            print(json.dumps({
                "type": "session", "key": "k1", "id": "s1", "cursor": "c1",
                "entries": [{"ts": "2026-11-01T10:00:00Z", "role": "user", "text": "token {{key}}"}]
            }))
            """);
        var broken = new TranscriptCollector(
            Raw, State, "dev-box", TimeSpan.FromMinutes(5), _home.Clock, _logs.CreateLogger("capture"),
            redactor: new SecretRedactor("[[rules]\nid = "));

        var failed = await broken.ScanAsync([PluginSource("claude", script)], dryRun: false, CancellationToken.None);

        Assert.Equal(0, failed.Added);
        Assert.Contains("redaction failed", failed.Clients[0].Error, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(Raw, "dev-box/claude/2026-11/s1.jsonl")));
        Assert.Empty(broken.Marks.ReadClient("claude"));
        Assert.Contains("redaction failed", broken.Marks.ReadRuns()["claude"].LastError, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_logs.Entries, entry => entry.Message.Contains(key, StringComparison.Ordinal));

        var good = Collector();
        var recovered = await good.ScanAsync([PluginSource("claude", script)], dryRun: false, CancellationToken.None);

        Assert.Equal(1, recovered.Added);
        Assert.Null(recovered.Clients[0].Error);
        var text = RawText("dev-box/claude/2026-11/s1.jsonl");
        Assert.DoesNotContain(key, text, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", text, StringComparison.Ordinal);
        Assert.Equal("c1", good.Marks.ReadClient("claude")["k1"].Cursor);
    }

    [Fact]
    public void Read_runs_handles_missing_db_and_legacy_db_without_side_effects()
    {
        var marks = new CaptureMarks(State);
        Assert.Empty(marks.ReadRuns());
        Assert.False(File.Exists(marks.DatabasePath));

        // Simulate a legacy capture.db that has capture_marks but no capture_runs table yet.
        Directory.CreateDirectory(State);
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = marks.DatabasePath, Pooling = false }.ToString()))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE capture_marks (
                    client TEXT NOT NULL,
                    key TEXT NOT NULL,
                    cursor TEXT NOT NULL,
                    output TEXT NOT NULL,
                    PRIMARY KEY (client, key)
                );
                INSERT INTO capture_marks (client, key, cursor, output) VALUES ('claude', 'k1', 'c1', 'dev-box/claude/2026-11/s1.jsonl');
                """;
            cmd.ExecuteNonQuery();
        }

        Assert.Empty(marks.ReadRuns());

        // ReadRuns must not have created capture_runs via write DDL on the legacy database.
        using (var verify = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = marks.DatabasePath, Pooling = false }.ToString()))
        {
            verify.Open();
            using var cmd = verify.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'capture_runs'";
            Assert.Equal(0L, (long)cmd.ExecuteScalar()!);
        }
    }
}
