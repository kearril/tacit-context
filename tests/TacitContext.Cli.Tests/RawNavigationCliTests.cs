using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TacitContext.Core.Tests;

namespace TacitContext.Cli.Tests;

[Collection(CliCollection.Name)]
public sealed partial class RawNavigationCliTests : IAsyncDisposable
{
    private readonly CliHarness _cli = new();

    public ValueTask DisposeAsync() => _cli.DisposeAsync();

    [Fact]
    public async Task Raw_show_enforces_budget_and_single_message_truncation_while_full_and_single_line_bypass_it()
    {
        await _cli.InitAsync();

        // 20 assistant replies of ~4,000 chars each, placing a 4-byte emoji right at head/tail cut boundaries.
        var headPad = new string('h', 2399) + "🚀";
        var midPad = new string('m', 800);
        var tailPad = "🎯" + new string('t', 798);
        var body4k = headPad + midPad + tailPad;
        Assert.True(body4k.Length > 3500);

        var lines = new List<string>
        {
            """{"ts":"2026-12-20T09:00:00Z","role":"meta","title":"Long replies","cwd":"/work/my-app"}""",
            """{"ts":"2026-12-20T09:00:00Z","role":"user","text":"Explain everything in detail."}""",
        };
        for (var i = 1; i <= 20; i++)
        {
            var payload = JsonSerializer.Serialize($"Reply #{i:00}: {body4k}");
            lines.Add($$"""{"ts":"2026-12-20T09:{{i:00}}:00Z","role":"assistant","text":{{payload}}}""");
        }

        const string id = "workstation/claude/2026-12/long20";
        CliHarness.Commit(_cli.Raw, id + ".jsonl", string.Join('\n', lines) + "\n");
        await _cli.StartServiceAsync();

        // Non-TTY and TTY both obey 12,000-char budget, truncate >3,500-char messages safely, and show continuation hints.
        foreach (var tty in new[] { false, true })
        {
            var result = await _cli.RunAsync(["raw", "show", "raw:" + id], outColor: tty);
            Assert.Equal(0, result.ExitCode);
            var plain = StripAnsi(result.Stdout);

            // Total plain text stays controlled near 12,000-char budget.
            Assert.True(plain.Length <= 12_500, $"Expected budget-controlled output, got {plain.Length} chars (tty={tty}).");
            Assert.True(plain.Length >= 6_000, $"Expected multiple messages within budget, got {plain.Length} chars (tty={tty}).");

            // Per-message truncation preserves head/tail and prints exact single-line hint without redundant --full.
            Assert.Contains("chars omitted — pass raw:", plain, StringComparison.Ordinal);
            Assert.Contains("#L3 to read full message", plain, StringComparison.Ordinal);
            Assert.DoesNotContain("#L3 --full to read full message", plain, StringComparison.Ordinal);
            Assert.Contains("Reply #01:", plain, StringComparison.Ordinal);
            Assert.Contains(new string('t', 100), plain, StringComparison.Ordinal);
            Assert.DoesNotContain("Reply #20:", plain, StringComparison.Ordinal);

            // No orphaned UTF-16 surrogates anywhere in output.
            for (var c = 0; c < plain.Length; c++)
            {
                if (char.IsHighSurrogate(plain[c]))
                    Assert.True(c + 1 < plain.Length && char.IsLowSurrogate(plain[c + 1]), "Orphaned high surrogate.");
                if (char.IsLowSurrogate(plain[c]))
                    Assert.True(c > 0 && char.IsHighSurrogate(plain[c - 1]), "Orphaned low surrogate.");
            }

            // Footer contains exact #L continuation, 'tacit raw outline raw:<id>', and --full.
            Assert.Contains("12,000-char budget", plain, StringComparison.Ordinal);
            Assert.Contains("#L", plain, StringComparison.Ordinal);
            Assert.Contains("tacit raw outline raw:", plain, StringComparison.Ordinal);
            Assert.Contains("--full", plain, StringComparison.Ordinal);
        }

        // Explicit single line (#L3 and #L03-3) disables per-message truncation.
        var singleHash = await _cli.RunAsync("raw", "show", "raw:" + id + "#L3");
        Assert.Equal(0, singleHash.ExitCode);
        Assert.DoesNotContain("chars omitted", singleHash.Stdout, StringComparison.Ordinal);
        Assert.Contains(midPad, singleHash.Stdout, StringComparison.Ordinal);

        var singleEqualRange = await _cli.RunAsync("raw", "show", "raw:" + id + "#L03-3");
        Assert.Equal(0, singleEqualRange.ExitCode);
        Assert.DoesNotContain("chars omitted", singleEqualRange.Stdout, StringComparison.Ordinal);
        Assert.Contains(midPad, singleEqualRange.Stdout, StringComparison.Ordinal);

        // --full disables both per-message truncation and total budget.
        var fullRun = await _cli.RunAsync("raw", "show", "raw:" + id, "--full");
        Assert.Equal(0, fullRun.ExitCode);
        Assert.DoesNotContain("chars omitted", fullRun.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("12,000-char budget", fullRun.Stdout, StringComparison.Ordinal);
        Assert.Contains("Reply #01:", fullRun.Stdout, StringComparison.Ordinal);
        Assert.Contains("Reply #20:", fullRun.Stdout, StringComparison.Ordinal);
        Assert.True(fullRun.Stdout.Length > 75_000);

        // --json returns lossless JSONL lines.
        var jsonRun = await _cli.RunAsync("raw", "show", "raw:" + id, "--json");
        Assert.Equal(0, jsonRun.ExitCode);
        var jsonLines = JsonNode.Parse(jsonRun.Stdout)!["lines"]!.AsArray();
        Assert.Equal(22, jsonLines.Count);
        foreach (var lineNode in jsonLines)
        {
            using var parsed = JsonDocument.Parse(lineNode!.GetValue<string>());
            Assert.Equal(JsonValueKind.Object, parsed.RootElement.ValueKind);
        }
    }

    [Fact]
    public async Task Raw_show_folds_tools_with_deduped_previews_and_does_not_dilute_pagination()
    {
        await _cli.InitAsync();

        var lines = new List<string>
        {
            """{"ts":"2026-12-20T09:00:00Z","role":"meta","title":"Tool burst","cwd":"/work/my-app"}""",
            """{"ts":"2026-12-20T09:00:00Z","role":"user","text":"Fix and test the search index."}""",
            """{"ts":"2026-12-20T09:00:01Z","role":"tool","summary":"Edit: SearchIndex.cs"}""",
            """{"ts":"2026-12-20T09:00:02Z","role":"tool","summary":"Edit: SearchIndex.cs"}""",
            """{"ts":"2026-12-20T09:00:03Z","role":"tool","summary":"Bash: dotnet test"}""",
        };
        for (var i = 4; i <= 15; i++)
            lines.Add($$"""{"ts":"2026-12-20T09:00:{{i:00}}Z","role":"tool","summary":"Edit: File{{i}}.cs"}""");
        lines.Add("""{"ts":"2026-12-20T09:01:00Z","role":"assistant","text":"Search index updated after 15 tools."}""");

        // Also create a session with 45 tool lines followed by assistant reply to verify non-diluting pagination.
        var heavy = new List<string>
        {
            """{"ts":"2026-12-20T10:00:00Z","role":"meta","title":"45 tools","cwd":"/work/my-app"}""",
            """{"ts":"2026-12-20T10:00:00Z","role":"user","text":"Run all checks."}""",
        };
        for (var i = 1; i <= 45; i++)
            heavy.Add($$"""{"ts":"2026-12-20T10:00:05Z","role":"tool","summary":"Bash: check-{{i}}"}""");
        heavy.Add("""{"ts":"2026-12-20T10:01:00Z","role":"assistant","text":"Final summary after 45 tool calls."}""");

        CliHarness.CommitAll(_cli.Raw,
            ("workstation/claude/2026-12/tools15.jsonl", string.Join('\n', lines) + "\n"),
            ("workstation/claude/2026-12/tools45.jsonl", string.Join('\n', heavy) + "\n"));
        await _cli.StartServiceAsync();

        var res15 = await _cli.RunAsync("raw", "show", "raw:workstation/claude/2026-12/tools15");
        Assert.Equal(0, res15.ExitCode);
        Assert.Contains("[L3-L17: 15 tools (Edit: SearchIndex.cs · Bash: dotnet test · Edit: File4.cs · +12 more) — pass --tools to expand]", res15.Stdout, StringComparison.Ordinal);
        Assert.Contains("Search index updated after 15 tools.", res15.Stdout, StringComparison.Ordinal);

        var res45 = await _cli.RunAsync("raw", "show", "raw:workstation/claude/2026-12/tools45");
        Assert.Equal(0, res45.ExitCode);
        Assert.Contains("[L3-L47: 45 tools (Bash: check-1 · Bash: check-2 · Bash: check-3 · +42 more) — pass --tools to expand]", res45.Stdout, StringComparison.Ordinal);
        Assert.Contains("Final summary after 45 tool calls.", res45.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Raw_show_outline_maps_long_sessions_folds_over_40_turns_and_rejects_conflicting_flags()
    {
        await _cli.InitAsync();

        // 45 turns × (1 user + 2 tools + 1 assistant) = 181 lines (>150 lines, >40 turns).
        var lines = new List<string>
        {
            """{"ts":"2026-12-20T09:00:00Z","role":"meta","title":"45-turn session","cwd":"/work/my-app"}""",
        };
        var longReply = new string('r', 3800);
        for (var t = 1; t <= 45; t++)
        {
            lines.Add($$"""{"ts":"2026-12-20T09:{{t % 60:00}}:00Z","role":"user","text":"Topic {{t}}: investigate subsystem {{t}}"}""");
            lines.Add($$"""{"ts":"2026-12-20T09:{{t % 60:00}}:05Z","role":"tool","summary":"Bash: probe {{t}}"}""");
            lines.Add($$"""{"ts":"2026-12-20T09:{{t % 60:00}}:06Z","role":"tool","summary":"Edit: mod{{t}}.cs"}""");
            var reply = t == 1 ? $"First conclusion: {longReply}" : $"Resolved topic {t}.";
            lines.Add($$"""{"ts":"2026-12-20T09:{{t % 60:00}}:10Z","role":"assistant","text":{{JsonSerializer.Serialize(reply)}}}""");
        }

        const string id = "workstation/claude/2026-12/turns45";
        CliHarness.Commit(_cli.Raw, id + ".jsonl", string.Join('\n', lines) + "\n");
        await _cli.StartServiceAsync();

        // Default raw outline folds >40 turns into first 10 + omitted count + last 20.
        var folded = await _cli.RunAsync("raw", "outline", "raw:" + id);
        Assert.Equal(0, folded.ExitCode);
        Assert.Contains("45 turns · 181 lines", folded.Stdout, StringComparison.Ordinal);
        Assert.Contains("T1  L2-5", folded.Stdout, StringComparison.Ordinal);
        Assert.Contains("Topic 1: investigate subsystem 1", folded.Stdout, StringComparison.Ordinal);
        Assert.Contains("3.8k · 2 tools", folded.Stdout, StringComparison.Ordinal);
        Assert.Contains("T10  L38-41", folded.Stdout, StringComparison.Ordinal);
        Assert.Contains("15 turns omitted: T11-T25", folded.Stdout, StringComparison.Ordinal);
        Assert.Contains("pass --full to show all 45 turns", folded.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("pass --outline", folded.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("T11  ", folded.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("T25  ", folded.Stdout, StringComparison.Ordinal);
        Assert.Contains("T26  L102-105", folded.Stdout, StringComparison.Ordinal);
        Assert.Contains("T45  L178-181", folded.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("[Read a range with", folded.Stdout, StringComparison.Ordinal);

        // raw outline --full expands all 45 turns.
        var expanded = await _cli.RunAsync("raw", "outline", "raw:" + id, "--full");
        Assert.Equal(0, expanded.ExitCode);
        Assert.DoesNotContain("turns omitted", expanded.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("[Read a range with", expanded.Stdout, StringComparison.Ordinal);
        Assert.Contains("T11  L42-45", expanded.Stdout, StringComparison.Ordinal);
        Assert.Contains("T25  L98-101", expanded.Stdout, StringComparison.Ordinal);

        // #L fragments on raw outline and removed --outline flag on raw show both exit 2.
        var outlineHash = await _cli.RunAsync("raw", "outline", "raw:" + id + "#L1-5");
        Assert.Equal(2, outlineHash.ExitCode);
        Assert.Empty(outlineHash.Stdout);

        var oldOutlineFlag = await _cli.RunAsync("raw", "show", "raw:" + id, "--outline");
        Assert.Equal(2, oldOutlineFlag.ExitCode);
        Assert.Empty(oldOutlineFlag.Stdout);
    }

    [Fact]
    public async Task Raw_show_around_expands_by_logical_turns_across_20_tools()
    {
        await _cli.InitAsync();

        var lines = new List<string>
        {
            """{"ts":"2026-12-20T09:00:00Z","role":"meta","title":"Around test","cwd":"/work/my-app"}""",
            """{"ts":"2026-12-20T09:00:00Z","role":"user","text":"Prev turn user prompt"}""",
            """{"ts":"2026-12-20T09:00:10Z","role":"assistant","text":"Prev turn assistant reply"}""",
        };
        for (var i = 1; i <= 20; i++)
            lines.Add($$"""{"ts":"2026-12-20T09:00:20Z","role":"tool","summary":"Bash: tool {{i}}"}""");
        // Turn 2 spans L24..L33.
        lines.Add("""{"ts":"2026-12-20T09:01:00Z","role":"user","text":"Target turn user prompt"}""");
        for (var i = 1; i <= 8; i++)
            lines.Add($$"""{"ts":"2026-12-20T09:01:05Z","role":"tool","summary":"Edit: target{{i}}.cs"}""");
        lines.Add("""{"ts":"2026-12-20T09:01:20Z","role":"assistant","text":"Target turn assistant reply"}""");
        // Turn 3 spans L34..L35.
        lines.Add("""{"ts":"2026-12-20T09:02:00Z","role":"user","text":"Next turn user prompt"}""");
        lines.Add("""{"ts":"2026-12-20T09:02:10Z","role":"assistant","text":"Next turn assistant reply"}""");

        const string id = "workstation/claude/2026-12/around20";
        CliHarness.Commit(_cli.Raw, id + ".jsonl", string.Join('\n', lines) + "\n");
        await _cli.StartServiceAsync();

        var around = await _cli.RunAsync("raw", "show", "raw:" + id + "#L30-32", "--around", "1");
        Assert.Equal(0, around.ExitCode);
        Assert.Contains("Prev turn user prompt", around.Stdout, StringComparison.Ordinal);
        Assert.Contains("Prev turn assistant reply", around.Stdout, StringComparison.Ordinal);
        Assert.Contains("Target turn user prompt", around.Stdout, StringComparison.Ordinal);
        Assert.Contains("Target turn assistant reply", around.Stdout, StringComparison.Ordinal);
        Assert.Contains("Next turn user prompt", around.Stdout, StringComparison.Ordinal);
        Assert.Contains("Next turn assistant reply", around.Stdout, StringComparison.Ordinal);

        // Invalid --around combinations exit 2.
        Assert.Equal(2, (await _cli.RunAsync("raw", "show", "raw:" + id + "#L30-32", "--around", "0")).ExitCode);
        Assert.Equal(2, (await _cli.RunAsync("raw", "show", "raw:" + id, "--tail", "5", "--around", "1")).ExitCode);
        Assert.Equal(2, (await _cli.RunAsync("raw", "show", "raw:" + id, "--around", "1")).ExitCode);
    }

    [Fact]
    public async Task Raw_find_session_more_hits_prefix_and_raw_search_confidence_work_end_to_end()
    {
        await _cli.InitAsync();

        // Keep each exchange within the 1,600-char hard cap so each exchange emits 1 intact chunk.
        var filler = new string('z', 500);
        var s1Lines = new List<string>
        {
            """{"ts":"2026-12-20T09:00:00Z","role":"meta","title":"SQLite tuning","cwd":"/work/my-app"}""",
            $$"""{"ts":"2026-12-20T09:00:00Z","role":"user","text":"First busy_timeout occurrence. {{filler}}"}""",
            $$"""{"ts":"2026-12-20T09:01:00Z","role":"assistant","text":"Checked migration script. {{filler}}"}""",
            $$"""{"ts":"2026-12-20T09:02:00Z","role":"user","text":"Second busy_timeout busy_timeout busy_timeout busy_timeout dense hit. {{filler}}"}""",
            $$"""{"ts":"2026-12-20T09:03:00Z","role":"assistant","text":"Migrator succeeded. {{filler}}"}""",
            $$"""{"ts":"2026-12-20T09:04:00Z","role":"user","text":"Padding without target keyword. {{filler}}"}""",
            $$"""{"ts":"2026-12-20T09:05:00Z","role":"assistant","text":"More padding text. {{filler}}"}""",
            $$"""{"ts":"2026-12-20T09:06:00Z","role":"user","text":"Third busy_timeout occurrence at end. {{filler}}"}""",
            """{"ts":"2026-12-20T09:07:00Z","role":"assistant","text":"Done."}""",
        };
        const string s1 = "workstation/claude/2026-12/s-multi";
        const string s2 = "workstation/claude/2026-12/s-other";
        CliHarness.CommitAll(_cli.Raw,
            (s1 + ".jsonl", string.Join('\n', s1Lines) + "\n"),
            (s2 + ".jsonl", """
                {"ts":"2026-12-21T09:00:00Z","role":"meta","title":"Other session","cwd":"/work/my-app"}
                {"ts":"2026-12-21T09:00:00Z","role":"user","text":"Also mentions busy_timeout briefly."}
                {"ts":"2026-12-21T09:00:10Z","role":"assistant","text":"Ack."}
                """));
        await _cli.StartServiceAsync();

        // Cross-session raw find shows +2 more in session and sessionHits == 3 in JSON.
        var cross = await _cli.RunAsync("raw", "find", "busy_timeout");
        Assert.Equal(0, cross.ExitCode);
        Assert.Contains("+2 more in session", cross.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("%", cross.Stdout, StringComparison.Ordinal);

        var crossJson = await _cli.RunAsync("raw", "find", "busy_timeout", "--json");
        Assert.Equal(0, crossJson.ExitCode);
        var items = JsonNode.Parse(crossJson.Stdout)!["items"]!.AsArray();
        var s1Hit = items.Single(n => n!["source"]!.GetValue<string>() == s1)!;
        Assert.Equal(3, s1Hit["sessionHits"]!.GetValue<int>());

        // raw locate prints a single-session header once in both plain and TTY modes, and omits it on empty hits.
        var s1Short = TacitContext.Core.Configuration.ContentHash.Of(s1)[..8];
        foreach (var tty in new[] { false, true })
        {
            var locateRendered = await _cli.RunAsync(["raw", "locate", "raw:" + s1Short, "busy_timeout"], outColor: tty);
            Assert.Equal(0, locateRendered.ExitCode);
            var plain = StripAnsi(locateRendered.Stdout);
            Assert.StartsWith($"raw:{s1Short}  (2026-12-20 · workstation/claude · my-app)  SQLite tuning\n\n1. raw:{s1Short}#L", plain, StringComparison.Ordinal);
            Assert.Equal(1, plain.Split("SQLite tuning", StringSplitOptions.None).Length - 1);

            var locateEmpty = await _cli.RunAsync(["raw", "locate", "raw:" + s1Short, "nonexistent_term_xyz"], outColor: tty);
            Assert.Equal(0, locateEmpty.ExitCode);
            var emptyPlain = StripAnsi(locateEmpty.Stdout);
            Assert.StartsWith("No matching chunks in this transcript.", emptyPlain, StringComparison.Ordinal);
            Assert.DoesNotContain("SQLite tuning", emptyPlain, StringComparison.Ordinal);
            Assert.Contains($"'tacit raw outline raw:{s1Short}'", emptyPlain, StringComparison.Ordinal);
            Assert.DoesNotContain("<id>", emptyPlain, StringComparison.Ordinal);
        }

        // Multi-day session locate renders full session date range in header and differing chunk dates in both plain and TTY modes.
        const string multiDayId = "workstation/claude/2026-12/s-multiday";
        CliHarness.Commit(_cli.Raw, multiDayId + ".jsonl", string.Join('\n', new[]
        {
            """{"ts":"2026-12-20T09:00:00Z","role":"meta","title":"Multi-day rollout","cwd":"/work/my-app"}""",
            $$"""{"ts":"2026-12-20T09:00:00Z","role":"user","text":"Day one multiday_needle check. {{filler}}"}""",
            $$"""{"ts":"2026-12-20T09:01:00Z","role":"assistant","text":"Day one complete. {{filler}}"}""",
            $$"""{"ts":"2026-12-22T15:00:00Z","role":"user","text":"Day three multiday_needle multiday_needle denser hit. {{filler}}"}""",
            $$"""{"ts":"2026-12-22T15:01:00Z","role":"assistant","text":"Day three complete. {{filler}}"}""",
        }) + "\n");
        await _cli.RunAsync("reindex");
        var multiShort = TacitContext.Core.Configuration.ContentHash.Of(multiDayId)[..8];
        foreach (var tty in new[] { false, true })
        {
            var multiOut = await _cli.RunAsync(["raw", "locate", "raw:" + multiShort, "multiday_needle", "--sort", "relevance"], outColor: tty);
            Assert.Equal(0, multiOut.ExitCode);
            var plain = StripAnsi(multiOut.Stdout);
            Assert.StartsWith($"raw:{multiShort}  (2026-12-20..2026-12-22 · workstation/claude · my-app)  Multi-day rollout\n\n", plain, StringComparison.Ordinal);
            Assert.Contains("  (2026-12-22)\n", plain, StringComparison.Ordinal);
            Assert.Contains("  (2026-12-20)\n", plain, StringComparison.Ordinal);
        }

        // raw locate returns all 3 chunks in line order with session metadata in JSON; --sort relevance orders by BM25.
        var inSession = await _cli.RunAsync("raw", "locate", "raw:" + s1, "busy_timeout", "--json");
        Assert.Equal(0, inSession.ExitCode);
        var inDoc = JsonNode.Parse(inSession.Stdout)!.AsObject();
        Assert.Equal(s1, inDoc["session"]!["source"]!.GetValue<string>());
        var inItems = inDoc["items"]!.AsArray();
        Assert.Equal(3, inItems.Count);
        Assert.True(inItems[0]!["lineFrom"]!.GetValue<int>() < inItems[1]!["lineFrom"]!.GetValue<int>());
        Assert.True(inItems[1]!["lineFrom"]!.GetValue<int>() < inItems[2]!["lineFrom"]!.GetValue<int>());

        var inSessionRel = await _cli.RunAsync("raw", "locate", s1, "busy_timeout", "--sort", "relevance", "--json");
        Assert.Equal(0, inSessionRel.ExitCode);
        var relItems = JsonNode.Parse(inSessionRel.Stdout)!["items"]!.AsArray();
        Assert.Equal(3, relItems.Count);
        Assert.Contains("dense hit", relItems[0]!["match"]!.GetValue<string>(), StringComparison.Ordinal);

        // --limit and --any work on raw locate; invalid --sort recent, missing <query>, empty id and #L fragment exit 2.
        var limited = await _cli.RunAsync("raw", "locate", s1, "busy_timeout", "--limit", "2", "--json");
        Assert.Equal(0, limited.ExitCode);
        Assert.Equal(2, JsonNode.Parse(limited.Stdout)!["items"]!.AsArray().Count);
        Assert.Equal(3, JsonNode.Parse(limited.Stdout)!["totalMatches"]!.GetValue<int>());

        var anyLocate = await _cli.RunAsync("raw", "locate", s1, "busy_timeout padding", "--any", "--json");
        Assert.Equal(0, anyLocate.ExitCode);
        Assert.True(JsonNode.Parse(anyLocate.Stdout)!["totalMatches"]!.GetValue<int>() >= 3);

        var badSort = await _cli.RunAsync("raw", "locate", s1, "busy_timeout", "--sort", "recent");
        Assert.Equal(2, badSort.ExitCode);
        Assert.Empty(badSort.Stdout);

        var missingQuery = await _cli.RunAsync("raw", "locate", s1);
        Assert.Equal(2, missingQuery.ExitCode);
        Assert.Empty(missingQuery.Stdout);

        var emptyId = await _cli.RunAsync("raw", "locate", "", "busy_timeout");
        Assert.Equal(2, emptyId.ExitCode);
        Assert.Empty(emptyId.Stdout);

        var fragmentId = await _cli.RunAsync("raw", "locate", $"raw:{s1}#L1-5", "busy_timeout");
        Assert.Equal(2, fragmentId.ExitCode);
        Assert.Empty(fragmentId.Stdout);

        var missingSession = await _cli.RunAsync("raw", "locate", "workstation/claude/2026-12/nope", "busy_timeout");
        Assert.Equal(1, missingSession.ExitCode);

        // Removed --session flag on raw find is rejected as an unknown option.
        var oldSessionFlag = await _cli.RunAsync("raw", "find", "busy_timeout", "--session", s1);
        Assert.Equal(2, oldSessionFlag.ExitCode);
        Assert.Empty(oldSessionFlag.Stdout);

        // Prefix wildcard migrat* matches migration / migrator; bare "*" does not crash.
        var prefix = await _cli.RunAsync("raw", "find", "migrat*");
        Assert.Equal(0, prefix.ExitCode);
        Assert.Contains("workstation/claude", prefix.Stdout, StringComparison.Ordinal);
        Assert.Contains("migrat", prefix.Stdout, StringComparison.OrdinalIgnoreCase);

        var star = await _cli.RunAsync("raw", "find", "*");
        Assert.Equal(0, star.ExitCode);
        Assert.Contains("no indexable keywords", star.Stdout, StringComparison.Ordinal);

        // Decision model assigns 0.88 to s1's top chunk and 0.015 to s2 -> raw search shows 88% and 2% in plain and TTY.
        _cli.Models.Choose = (_, options) =>
        {
            var probs = options.Keys.ToDictionary(k => k, _ => 0.0, StringComparer.Ordinal);
            probs["none"] = 0.05;
            var s1Scored = false;
            foreach (var (key, text) in options)
            {
                if (key == "none")
                    continue;
                if (text.Contains("SQLite tuning", StringComparison.Ordinal) && !s1Scored)
                {
                    probs[key] = 0.88;
                    s1Scored = true;
                }
                else if (text.Contains("Other session", StringComparison.Ordinal))
                {
                    probs[key] = 0.015;
                }
            }
            return probs;
        };

        var searchPlain = await _cli.RunAsync(["raw", "search", "busy_timeout"], outColor: false);
        Assert.Equal(0, searchPlain.ExitCode);
        Assert.Contains("(88% · ", searchPlain.Stdout, StringComparison.Ordinal);
        Assert.Contains("(2% · ", searchPlain.Stdout, StringComparison.Ordinal);

        var searchTty = await _cli.RunAsync(["raw", "search", "busy_timeout"], outColor: true);
        Assert.Equal(0, searchTty.ExitCode);
        var searchTtyPlain = StripAnsi(searchTty.Stdout);
        Assert.Contains("(88% · ", searchTtyPlain, StringComparison.Ordinal);
        Assert.Contains("(2% · ", searchTtyPlain, StringComparison.Ordinal);

        // Decision model unavailable -> omits percentages.
        _cli.Models.DecisionDown = true;
        var degraded = await _cli.RunAsync(["raw", "search", "busy_timeout"], outColor: false);
        Assert.Equal(0, degraded.ExitCode);
        Assert.DoesNotContain("%", degraded.Stdout, StringComparison.Ordinal);
    }

    private static string StripAnsi(string text) => AnsiEscape().Replace(text, "");

    [GeneratedRegex(@"\x1b\[[0-9;]*[A-Za-z]")]
    private static partial Regex AnsiEscape();
}
