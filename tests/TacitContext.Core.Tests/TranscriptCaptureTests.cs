using System.Text.Json;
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

    private static TranscriptSource PluginSource(string client, string scriptPath, string? sessionsDir = null) =>
        new(client, sessionsDir, [TestHome.PythonExecutable, scriptPath]);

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
        var scan = await collector.ScanAsync([PluginSource("claude", script, _home.PathFor("sessions"))], dryRun: false, CancellationToken.None);

        Assert.Equal("1", File.ReadAllText(countFile));
        using (var reqDoc = JsonDocument.Parse(File.ReadAllText(receivedFile)))
        {
            var req = reqDoc.RootElement;
            Assert.Equal(1, req.GetProperty("version").GetInt32());
            Assert.Equal("claude", req.GetProperty("client").GetString());
            Assert.Equal("dev-box", req.GetProperty("machine").GetString());
            Assert.Equal(5, req.GetProperty("idleMinutes").GetInt32());
            Assert.False(req.GetProperty("force").GetBoolean());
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
        var second = await collector.ScanAsync([PluginSource("claude", script, _home.PathFor("sessions"))], dryRun: false, CancellationToken.None);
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

        var collector = Collector(pluginTimeout: TimeSpan.FromMilliseconds(400));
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
}
