using System.Text.Json;
using System.Text.Json.Nodes;
using TacitContext.Core.Tests;

namespace TacitContext.Cli.Tests;

[Collection(CliCollection.Name)]
public sealed class CliTests : IAsyncLifetime
{
    private readonly CliHarness _cli = new();

    public Task InitializeAsync() => _cli.InitAsync();

    public async Task DisposeAsync() => await _cli.DisposeAsync();

    [Fact]
    public async Task Docs_resolve_configured_context_path_and_fall_back_when_config_is_missing()
    {
        var customContext = _cli.Home.PathFor("custom-context");
        File.WriteAllText(Path.Combine(_cli.Home.TacitHome, "config.yaml"), $"context:\n  path: {customContext}\n");

        foreach (var sub in new[] { "how-to-use", "how-to-search", "how-to-write" })
        {
            var configured = await _cli.RunAsync("docs", sub);
            Assert.Equal(0, configured.ExitCode);
            Assert.Contains($"Context directory: {Path.GetFullPath(customContext)}", configured.Stdout, StringComparison.Ordinal);
        }

        File.Delete(Path.Combine(_cli.Home.TacitHome, "config.yaml"));
        foreach (var sub in new[] { "how-to-use", "how-to-search", "how-to-write" })
        {
            var fallback = await _cli.RunAsync("docs", sub);
            Assert.Equal(0, fallback.ExitCode);
            Assert.Contains($"Context directory: {Path.GetFullPath(Path.Combine(_cli.Home.TacitHome, "context"))}", fallback.Stdout, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_command_that_needs_the_service_fails_with_1_when_it_is_not_running()
    {
        var result = await _cli.RunAsync("page", "list");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains($"tacit serve is not running on 127.0.0.1:{_cli.Port}", result.Stderr, StringComparison.Ordinal);

        File.WriteAllText(Path.Combine(_cli.Home.TacitHome, "config.yaml"), $"server:\n  port: {_cli.Port}\n");
        var noModels = await _cli.RunAsync("raw", "search", "foo");
        Assert.Equal(1, noModels.ExitCode);
        Assert.Contains("tacit serve is not running", noModels.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Arguments_are_checked_before_the_config()
    {
        File.WriteAllText(Path.Combine(_cli.Home.TacitHome, "config.yaml"), "nonsense: [");

        Assert.Equal(2, (await _cli.RunAsync("sync", "--repo", "elsewhere")).ExitCode);
        Assert.Equal(2, (await _cli.RunAsync("ws", "new", "app")).ExitCode);
        Assert.Equal(1, (await _cli.RunAsync("page", "list")).ExitCode);
    }

    [Fact]
    public async Task Page_list_and_search_use_relative_paths_and_validate_limits()
    {
        _cli.Models.Choose = (query, options) =>
        {
            var result = options.Keys.ToDictionary(key => key, _ => 0.0);
            var hit = options.FirstOrDefault(o => o.Key != "none" && o.Value.Contains(query, StringComparison.OrdinalIgnoreCase)).Key;
            if (hit is not null)
            {
                result[hit] = 0.95;
                result["none"] = 0.05;
            }
            else
            {
                result["none"] = 1.0;
            }
            return result;
        };

        await _cli.StartServiceAsync();

        var emptyPlain = await _cli.RunAsync("page", "list");
        var emptyJson = await _cli.RunAsync("page", "list", "--json");
        Assert.Equal(0, emptyPlain.ExitCode);
        Assert.Equal("No pages.", emptyPlain.Stdout.Trim());
        Assert.Equal(0, emptyJson.ExitCode);
        Assert.Equal("{\"pages\":[]}", emptyJson.Stdout.Trim());

        CliHarness.CommitAll(_cli.Context,
            ("pages/older.md", "---\ntitle: Older Note\nsummary: Earlier guide\nupdated: 2026-01-01\n---\n\nOld details.\n"),
            ("pages/alpha.md", "---\ntitle: Alpha Note\nupdated: 2026-01-01\n---\n\nSame day, no summary.\n"),
            ("pages/newer.md", "---\ntitle: Newer Cache\nsummary: Valkey setup\nupdated: 2026-10-15\n---\n\nUse Valkey for the session cache. See [[older]] and [[missing]].\n"),
            ("pages/undated.md", "---\ntitle: \"\"\nsummary: No date yet\n---\n\nLine 1.\nLine 2.\n"),
            ("workstreams/active-ws.md", "---\nstatus: active\nsummary: Active work\n---\n\n## References\n- [[newer]]\n- [[older]]\n"),
            ("workstreams/beta-ws.md", "---\nstatus: active\n---\n\nSee [[newer]].\n"),
            ("workstreams/paused-empty.md", "---\nstatus: paused\nsummary: Empty paused work\n---\n\n## State\nNo pages yet.\n"),
            ("workstreams/paused-ws.md", "---\nstatus: paused\nsummary: Paused work\n---\n\n## References\n- [[older]]\n"),
            ("workstreams/done-ws.md", "---\nstatus: done\nsummary: Done work\n---\n\n## References\n- [[older]]\n"));
        CliHarness.Commit(_cli.Raw, "workstation/claude/2026-10/s1.jsonl",
            """{"ts":"2026-10-30T09:00:00Z","role":"user","text":"RawOnlyKeyword appears only in transcripts."}""" + "\n");
        var reindexed = await _cli.RunAsync("reindex");
        Assert.Equal(0, reindexed.ExitCode);
        Assert.Contains("Indexed 1 transcript;", reindexed.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("pages", reindexed.Stdout, StringComparison.Ordinal);

        var listed = await _cli.RunAsync("page", "list");
        Assert.Equal(0, listed.ExitCode);
        Assert.DoesNotContain(_cli.Context, listed.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("pages/", listed.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(".md", listed.Stdout, StringComparison.Ordinal);
        Assert.Equal(
            [
                "By workstream (2)",
                "  active-ws  active  2 pages  Active work",
                "  beta-ws    active  1 page",
                "  paused-ws  paused  1 page   Paused work",
                "  done-ws    done    1 page   Done work",
                "",
                "Standalone (2)",
                "  alpha    2026-01-01  Alpha Note",
                "  undated  -           undated — No date yet",
            ],
            listed.Stdout.TrimEnd().Split('\n'));

        var byWs = await _cli.RunAsync("page", "list", "--ws", "active-ws");
        Assert.Equal(0, byWs.ExitCode);
        Assert.Equal(
            [
                "active-ws (active, 2)",
                "  newer  2026-10-15  Newer Cache — Valkey setup",
                "  older  2026-01-01  Older Note — Earlier guide",
            ],
            byWs.Stdout.TrimEnd().Split('\n'));

        var emptyWs = await _cli.RunAsync("page", "list", "--ws", "paused-empty");
        Assert.Equal(0, emptyWs.ExitCode);
        Assert.Equal("No pages.", emptyWs.Stdout.Trim());

        var all = await _cli.RunAsync("page", "list", "--all");
        Assert.Equal(0, all.ExitCode);
        Assert.Equal(
            [
                "All pages (4)",
                "  newer    2026-10-15  Newer Cache — Valkey setup  [active-ws, beta-ws]",
                "  alpha    2026-01-01  Alpha Note",
                "  older    2026-01-01  Older Note — Earlier guide  [active-ws, paused-ws, done-ws]",
                "  undated  -           undated — No date yet",
            ],
            all.Stdout.TrimEnd().Split('\n'));

        var missingWs = await _cli.RunAsync("page", "list", "--ws", "missing-ws");
        Assert.Equal(1, missingWs.ExitCode);
        Assert.Contains("missing-ws", missingWs.Stderr, StringComparison.Ordinal);

        Assert.Equal(2, (await _cli.RunAsync("page", "list", "--ws", "active-ws", "--all")).ExitCode);
        Assert.Equal(2, (await _cli.RunAsync("page", "list", "--standalone")).ExitCode);
        Assert.Equal(2, (await _cli.RunAsync("page", "list", "--verbose")).ExitCode);
        Assert.Equal(2, (await _cli.RunAsync("page", "list", "--limit", "1")).ExitCode);
        Assert.Equal(2, (await _cli.RunAsync("page", "search", "Valkey")).ExitCode);

        var jsonList = await _cli.RunAsync("page", "list", "--json");
        Assert.Equal(0, jsonList.ExitCode);
        var jsonPages = JsonNode.Parse(jsonList.Stdout)!["pages"]!.AsArray();
        Assert.Equal(4, jsonPages.Count);
        Assert.Equal(7, jsonPages[0]!["lines"]!.GetValue<int>());
        Assert.Equal(["active-ws", "paused-ws", "done-ws"], jsonPages[2]!["workstreams"]!.AsArray().Select(w => w!["name"]!.GetValue<string>()));
        Assert.Equal(["Active work", "Paused work", "Done work"], jsonPages[2]!["workstreams"]!.AsArray().Select(w => w!["summary"]!.GetValue<string>()));

        // When every page belongs to a workstream, omit the Standalone heading.
        CliHarness.Commit(_cli.Context, "workstreams/beta-ws.md", "---\nstatus: active\nsummary: Second active work\n---\n\n## References\n- [[newer]]\n- [[alpha]]\n- [[undated]]\n");
        var wsOnly = await _cli.RunAsync("page", "list");
        Assert.Equal(0, wsOnly.ExitCode);
        Assert.DoesNotContain("Standalone", wsOnly.Stdout, StringComparison.Ordinal);
        Assert.StartsWith("By workstream (4)\n", wsOnly.Stdout, StringComparison.Ordinal);

        var rawSearch = await _cli.RunAsync("raw", "search", "RawOnlyKeyword");
        Assert.Equal(0, rawSearch.ExitCode);
        Assert.Contains("raw:", rawSearch.Stdout, StringComparison.Ordinal);
        Assert.Contains("workstation/claude", rawSearch.Stdout, StringComparison.Ordinal);

        Assert.NotEqual(0, (await _cli.RunAsync("raw", "search", "   ")).ExitCode);
        Assert.NotEqual(0, (await _cli.RunAsync("raw", "search", "RawOnlyKeyword", "--limit", "-1")).ExitCode);
    }

    [Fact]
    public async Task Page_show_prints_header_body_links_backlinks_and_validates_input()
    {
        CliHarness.CommitAll(_cli.Context,
            ("pages/older.md", "---\ntitle: Older Note\nsummary: Earlier guide\nupdated: 2026-01-01\n---\n\nOld details.\n"),
            ("pages/middle.md", "---\ntitle: Middle Note\nsummary: Both links and backlinks\nupdated: 2026-05-01\n---\n\n# Middle Note\nLinks [[older]] and ignores `[[empty]]`.\n"),
            ("pages/newer.md", "---\ntitle: Newer Cache\nsummary: Valkey setup\nupdated: 2026-10-15\n---\n\nUse Valkey for the session cache.\nSee [[older]], [[middle]], [[newer]] and [[missing]].\n"),
            ("pages/plain.md", "No frontmatter here.\n"),
            ("pages/broken.md", "---\ntitle: [unclosed\n---\n\nBroken header body.\n"),
            ("pages/empty.md", "---\ntitle: Empty\nsummary: Empty page\nupdated: 2026-10-15\n---\n\n"),
            ("pages/spaced.md", "---\ntitle: Spaced\nsummary: Spaced lines\nupdated: 2026-10-15\n---\n\nLine one  \nLine two.\n"),
            ("workstreams/app.md", "---\nstatus: active\nsummary: App work\n---\n\n## State\nUsing [[older]] and [[middle]].\n"));
        await _cli.StartServiceAsync();

        var expectedNewer =
            "# Newer Cache\n"
            + "Updated: 2026-10-15\n"
            + "Summary: Valkey setup\n\n"
            + "Use Valkey for the session cache.\n"
            + "See [[older]], [[middle]], [[newer]] and [[missing]].\n\n"
            + "--- Links ---\n"
            + "- older: Older Note — Earlier guide\n"
            + "- middle: Middle Note — Both links and backlinks";
        foreach (var input in new[] { "newer", "newer.md", "pages/newer.md" })
        {
            var shown = await _cli.RunAsync("page", "show", input);
            Assert.Equal(0, shown.ExitCode);
            Assert.Equal(expectedNewer, shown.Stdout.TrimEnd('\r', '\n'));
            Assert.DoesNotContain("title:", shown.Stdout, StringComparison.Ordinal);
            Assert.DoesNotContain("missing", shown.Stdout.Split("--- Links ---")[1], StringComparison.Ordinal);
            Assert.DoesNotContain("--- Referenced by ---", shown.Stdout, StringComparison.Ordinal);
        }

        // Page with both Links and Referenced by has a single blank line between sections, and keeps a leading '# Title' in body verbatim.
        var middleShown = await _cli.RunAsync("page", "show", "middle");
        Assert.Equal(0, middleShown.ExitCode);
        Assert.Equal(
            "# Middle Note\n"
            + "Updated: 2026-05-01\n"
            + "Summary: Both links and backlinks\n\n"
            + "# Middle Note\n"
            + "Links [[older]] and ignores `[[empty]]`.\n\n"
            + "--- Links ---\n"
            + "- older: Older Note — Earlier guide\n\n"
            + "--- Referenced by ---\n"
            + "- ws: app (active) — App work\n"
            + "- page: newer: Newer Cache — Valkey setup",
            middleShown.Stdout.TrimEnd('\r', '\n'));

        var olderShown = await _cli.RunAsync("page", "show", "older");
        Assert.Equal(0, olderShown.ExitCode);
        Assert.DoesNotContain("--- Links ---", olderShown.Stdout, StringComparison.Ordinal);
        Assert.Contains(
            "--- Referenced by ---\n"
            + "- ws: app (active) — App work\n"
            + "- page: newer: Newer Cache — Valkey setup\n"
            + "- page: middle: Middle Note — Both links and backlinks",
            olderShown.Stdout,
            StringComparison.Ordinal);

        var plain = await _cli.RunAsync("page", "show", "plain");
        Assert.Equal(0, plain.ExitCode);
        Assert.Equal("# plain\n\nNo frontmatter here.", plain.Stdout.TrimEnd('\r', '\n'));

        var broken = await _cli.RunAsync("page", "show", "broken");
        Assert.Equal(0, broken.ExitCode);
        Assert.Equal("# broken\n\nBroken header body.", broken.Stdout.TrimEnd('\r', '\n'));

        var empty = await _cli.RunAsync("page", "show", "empty");
        Assert.Equal(0, empty.ExitCode);
        Assert.Equal("# Empty\nUpdated: 2026-10-15\nSummary: Empty page", empty.Stdout.TrimEnd('\r', '\n'));

        var spaced = await _cli.RunAsync("page", "show", "spaced");
        Assert.Equal(0, spaced.ExitCode);
        Assert.Equal("# Spaced\nUpdated: 2026-10-15\nSummary: Spaced lines\n\nLine one  \nLine two.", spaced.Stdout.TrimEnd('\r', '\n'));

        var json = await _cli.RunAsync("page", "show", "newer", "--json");
        Assert.Equal(0, json.ExitCode);
        var document = JsonNode.Parse(json.Stdout)!;
        Assert.Equal("newer", document["slug"]!.GetValue<string>());
        Assert.Equal("Newer Cache", document["title"]!.GetValue<string>());
        Assert.Equal("Valkey setup", document["summary"]!.GetValue<string>());
        Assert.Equal("2026-10-15", document["updated"]!.GetValue<string>());
        Assert.Equal(["older", "middle"], document["links"]!.AsArray().Select(item => item!["slug"]!.GetValue<string>()));
        Assert.Contains("title: Newer Cache", document["text"]!.GetValue<string>(), StringComparison.Ordinal);

        var missing = await _cli.RunAsync("page", "show", "missing");
        Assert.Equal(1, missing.ExitCode);
        Assert.Contains("Error: There is no page missing.", missing.Stderr, StringComparison.Ordinal);

        foreach (var invalid in new[] { "", ".", "..", "pages/newer.md#L7-7" })
        {
            var bad = await _cli.RunAsync("page", "show", invalid);
            Assert.Equal(2, bad.ExitCode);
            Assert.NotEmpty(bad.Stderr);
        }
    }

    [Fact]
    public async Task Workstream_show_prints_header_folds_duplicate_references_and_uses_bare_slugs()
    {
        CliHarness.CommitAll(_cli.Context,
            ("pages/cache.md", "---\ntitle: Cache Guide\nsummary: Valkey setup\nupdated: 2026-10-15\n---\n\nUse Valkey.\n"),
            ("pages/tls.md", "---\ntitle: TLS Guide\nupdated: 2026-10-16\n---\n\nUse fullchain.\n"),
            ("workstreams/app.md", "---\nstatus: active\nsummary: App work\n---\n\n## Background\nApp background.\n\n## State\nUse [[cache]] here.\n\n## References\n- [[cache]]\n"),
            ("workstreams/annotated.md", "---\nstatus: paused\nsummary: Annotated\n---\n\n## State\nSee [[cache]].\n\n## References\n- [[cache]] — preferred guide\n"),
            ("workstreams/aliased.md", "---\nstatus: active\nsummary: Aliased\n---\n\n## State\nSee [[cache]].\n\n## References\n- [[cache|Cache Guide]]\n"),
            ("workstreams/unresolved.md", "---\nstatus: active\nsummary: Unresolved\n---\n\n## State\nSee [[missing]].\n\n## References\n- [[missing]]\n- [[Cache-Choice]]\n"),
            ("workstreams/multi.md", "---\nstatus: active\nsummary: Multi\n---\n\n## Background\nSee [[cache|Valkey]], [[missing]], [[tls]] and [[cache]] again. Ignore `[[tls]]`.\n\n## State\nInitial\n"),
            ("workstreams/plain.md", "---\nstatus: done\nsummary: No links\n---\n\n## State\nOnly `[[cache]]` in code.\n"));
        await _cli.StartServiceAsync();

        var shown = await _cli.RunAsync("ws", "show", "app");
        Assert.Equal(0, shown.ExitCode);
        Assert.StartsWith("# app (active)\nSummary: App work\n\n", shown.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("status: active", shown.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("## References", shown.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("- [[cache]]", shown.Stdout, StringComparison.Ordinal);
        Assert.Contains("## Background\nApp background.", shown.Stdout, StringComparison.Ordinal);
        Assert.Contains("## State\nUse [[cache]] here.", shown.Stdout, StringComparison.Ordinal);
        Assert.Contains("--- Referenced pages ---\n- cache: Cache Guide — Valkey setup", shown.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("pages/cache.md", shown.Stdout, StringComparison.Ordinal);

        var annotated = await _cli.RunAsync("ws", "show", "annotated");
        Assert.Equal(0, annotated.ExitCode);
        Assert.StartsWith("# annotated (paused)\nSummary: Annotated\n\n", annotated.Stdout, StringComparison.Ordinal);
        Assert.Contains("## References\n- [[cache]] — preferred guide", annotated.Stdout, StringComparison.Ordinal);
        Assert.Contains("--- Referenced pages ---", annotated.Stdout, StringComparison.Ordinal);

        var aliased = await _cli.RunAsync("ws", "show", "aliased");
        Assert.Equal(0, aliased.ExitCode);
        Assert.DoesNotContain("## References", aliased.Stdout, StringComparison.Ordinal);
        Assert.Contains("--- Referenced pages ---\n- cache: Cache Guide — Valkey setup", aliased.Stdout, StringComparison.Ordinal);

        var unresolved = await _cli.RunAsync("ws", "show", "unresolved");
        Assert.Equal(0, unresolved.ExitCode);
        Assert.Contains("## References\n- [[missing]]\n- [[Cache-Choice]]", unresolved.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("--- Referenced pages ---", unresolved.Stdout, StringComparison.Ordinal);

        var json = await _cli.RunAsync("ws", "show", "app", "--json");
        Assert.Equal(0, json.ExitCode);
        var jsonDoc = JsonNode.Parse(json.Stdout)!;
        Assert.Equal("active", jsonDoc["status"]!.GetValue<string>());
        Assert.Equal("App work", jsonDoc["summary"]!.GetValue<string>());
        Assert.Contains("status: active", jsonDoc["text"]!.GetValue<string>(), StringComparison.Ordinal);

        var multiShown = await _cli.RunAsync("ws", "show", "multi");
        Assert.Equal(0, multiShown.ExitCode);
        Assert.Contains(
            "--- Referenced pages ---\n- cache: Cache Guide — Valkey setup\n- tls: TLS Guide",
            multiShown.Stdout,
            StringComparison.Ordinal);
        Assert.DoesNotContain("TLS Guide —", multiShown.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("missing", multiShown.Stdout.Split("--- Referenced pages ---")[1], StringComparison.Ordinal);
        var refs = JsonNode.Parse((await _cli.RunAsync("ws", "show", "multi", "--json")).Stdout)!["referencedPages"]!.AsArray();
        Assert.Equal(["cache", "tls"], refs.Select(item => item!["slug"]!.GetValue<string>()));

        Assert.DoesNotContain("--- Referenced pages ---", (await _cli.RunAsync("ws", "show", "plain")).Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Workstreams_sort_by_status_and_removed_write_commands_exit_2()
    {
        CliHarness.CommitAll(_cli.Context,
            ("workstreams/zeta-done.md", "---\nstatus: done\nsummary: Done work\n---\n\n## State\nFinished.\n"),
            ("workstreams/beta-paused.md", "---\nstatus: paused\nsummary: Paused work\n---\n\n## State\nPaused.\n"),
            ("workstreams/omega-active.md", "---\nstatus: active\nsummary: Active omega\n---\n\n## State\nRunning.\n"),
            ("workstreams/alpha-active.md", "---\nstatus: active\nsummary: Active alpha\n---\n\n## State\nRunning.\n"));
        await _cli.StartServiceAsync();

        var listed = await _cli.RunAsync("ws", "list");
        Assert.Equal(0, listed.ExitCode);
        Assert.Equal(
            [
                "alpha-active  active  Active alpha",
                "omega-active  active  Active omega",
                "beta-paused  paused  Paused work",
                "zeta-done  done  Done work",
            ],
            listed.Stdout.TrimEnd().Split('\n'));

        Assert.Equal(2, (await _cli.RunAsync("ws", "new", "my-app", "--summary", "x")).ExitCode);
        Assert.Equal(2, (await _cli.RunAsync("ws", "update", "alpha-active", "--status", "paused")).ExitCode);
    }

    [Fact]
    public async Task Persona_filters_domain_rules_by_this_machine_and_the_client()
    {
        CliHarness.Commit(_cli.Context, "persona.md",
            "## Must\n\n## Domain: linux\nTrigger: when working on Linux boxes\n\n### Must\n- {workstation} Use apt.\n- {server-box} Use dnf.\n- {omp} Keep output short.\n- {claude} Use plan mode.\n");
        await _cli.StartServiceAsync();

        var machine = await _cli.RunAsync("persona", "linux");
        var omp = await _cli.RunAsync("persona", "linux", "--client", "omp");
        var missing = await _cli.RunAsync("persona", "nonexistent");

        Assert.Equal(0, machine.ExitCode);
        Assert.Contains("Trigger: when working on Linux boxes", machine.Stdout, StringComparison.Ordinal);
        Assert.Contains("- Use apt.", machine.Stdout, StringComparison.Ordinal);
        Assert.Contains("- {omp} Keep output short.", machine.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("Use dnf.", machine.Stdout, StringComparison.Ordinal);

        Assert.Equal(0, omp.ExitCode);
        Assert.Contains("- Use apt.", omp.Stdout, StringComparison.Ordinal);
        Assert.Contains("- Keep output short.", omp.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("{omp}", omp.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("plan mode", omp.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("Use dnf.", omp.Stdout, StringComparison.Ordinal);

        Assert.Equal(1, missing.ExitCode);
        Assert.Contains("nonexistent", missing.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Raw_show_renders_readable_dialogue_folds_tools_and_handles_ranges()
    {
        var lines = new List<string>
        {
            """{"ts":"2026-10-30T09:00:00Z","role":"meta","title":"Fix sqlite lock","cwd":"~/work/my-app"}""",
            """{"ts":"2026-10-30T09:00:00Z","role":"user","text":"Line one\nwith real newline."}""",
            """{"ts":"2026-10-30T09:00:05Z","role":"tool","summary":"Edit: src/db.cs"}""",
            """{"ts":"2026-10-30T09:00:06Z","role":"tool","summary":"Bash: dotnet test"}""",
            """{"ts":"2026-10-30T09:01:00Z","role":"assistant","text":"Fixed with WAL."}""",
        };
        for (var n = 6; n <= 55; n++)
            lines.Add($$"""{"ts":"2026-10-30T09:{{n % 60:00}}:00Z","role":"user","text":"line {{n}}"}""");
        var shortTranscript = string.Join('\n', Enumerable.Range(1, 50)
            .Select(n => $$"""{"ts":"2026-10-30T09:00:00Z","role":"user","text":"line {{n}}"}""")) + "\n";

        CliHarness.CommitAll(_cli.Raw,
            ("workstation/claude/2026-10/s1.jsonl", string.Join('\n', lines) + "\n"),
            ("workstation/claude/2026-10/short50.jsonl", shortTranscript));
        await _cli.StartServiceAsync();

        var folded = (await _cli.RunAsync("raw", "show", "raw:workstation/claude/2026-10/s1#L1-5")).Stdout;
        Assert.Contains("(workstation/claude/2026-10/s1)  lines 1-5 of 55  (my-app)  Fix sqlite lock", folded, StringComparison.Ordinal);
        Assert.Contains("L2 [09:00] user:\nLine one\nwith real newline.", folded, StringComparison.Ordinal);
        Assert.Contains("[L3-L4: 2 tools (Edit: src/db.cs · Bash: dotnet test) — pass --tools to expand]", folded, StringComparison.Ordinal);
        Assert.Contains("L5 [09:01] assistant:\nFixed with WAL.", folded, StringComparison.Ordinal);

        var expanded = (await _cli.RunAsync("raw", "show", "raw:workstation/claude/2026-10/s1#L2-5", "--tools")).Stdout;
        Assert.Contains("L3 [09:00] tool: Edit: src/db.cs", expanded, StringComparison.Ordinal);
        Assert.Contains("L4 [09:00] tool: Bash: dotnet test", expanded, StringComparison.Ordinal);

        var range = (await _cli.RunAsync("raw", "show", "workstation/claude/2026-10/s1#L40-52")).Stdout;
        Assert.Contains("lines 40-52 of 55  (my-app)  Fix sqlite lock", range, StringComparison.Ordinal);
        Assert.Contains("L52 [09:52] user:\nline 52", range, StringComparison.Ordinal);

        var tail = (await _cli.RunAsync("raw", "show", "workstation/claude/2026-10/s1", "--tail", "2")).Stdout;
        Assert.Contains("lines 54-55 of 55", tail, StringComparison.Ordinal);
        Assert.Contains("L55", tail, StringComparison.Ordinal);
        Assert.DoesNotContain("more line", tail, StringComparison.Ordinal);

        // Footer pagination hint appears only when truncated and stays out of --json output.
        // Folded tools (L3-L4) do not consume the default 50 non-tool line budget, so L1-52 are read leaving 3 lines.
        var defaultTruncated = await _cli.RunAsync("raw", "show", "workstation/claude/2026-10/s1");
        Assert.Equal(0, defaultTruncated.ExitCode);
        var s1Short = TacitContext.Core.Configuration.ContentHash.Of("workstation/claude/2026-10/s1")[..8];
        Assert.EndsWith($"[3 more lines after L52 (total 55) — pass #L53-55 or --tail 3, or run 'tacit raw outline raw:{s1Short}']", defaultTruncated.Stdout.TrimEnd(), StringComparison.Ordinal);

        // Unbounded --full disables character/message truncation without lifting the default 50 non-tool line window.
        var unboundedFull = await _cli.RunAsync("raw", "show", "workstation/claude/2026-10/s1", "--full");
        Assert.Equal(0, unboundedFull.ExitCode);
        Assert.Contains("[3 more lines after L52 (total 55)", unboundedFull.Stdout, StringComparison.Ordinal);

        var shortDefault = await _cli.RunAsync("raw", "show", "workstation/claude/2026-10/short50");
        Assert.Equal(0, shortDefault.ExitCode);
        Assert.DoesNotContain("more line", shortDefault.Stdout, StringComparison.Ordinal);

        var jsonTruncated = await _cli.RunAsync("raw", "show", "workstation/claude/2026-10/s1", "--json");
        Assert.Equal(0, jsonTruncated.ExitCode);
        Assert.DoesNotContain("more lines after", jsonTruncated.Stdout, StringComparison.Ordinal);
        var jsonObj = JsonNode.Parse(jsonTruncated.Stdout)!.AsObject();
        Assert.Equal(1, jsonObj["from"]!.GetValue<int>());
        Assert.Equal(50, jsonObj["to"]!.GetValue<int>());
        Assert.Equal(55, jsonObj["total"]!.GetValue<int>());
        Assert.Equal(
            ["cwd", "from", "id", "lines", "shortId", "title", "to", "total"],
            jsonObj.Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal));

        var pastEnd = (await _cli.RunAsync("raw", "show", "workstation/claude/2026-10/s1#L100")).Stdout;
        Assert.Contains("no lines at L100 (total 55)", pastEnd, StringComparison.Ordinal);

        var missing = await _cli.RunAsync("raw", "show", "workstation/claude/2026-10/none");
        Assert.Equal(1, missing.ExitCode);

        var listed = (await _cli.RunAsync("raw", "list", "--cwd", "my-app")).Stdout;
        var s1ShortId = jsonObj["shortId"]!.GetValue<string>();
        Assert.Contains($"raw:{s1ShortId}", listed, StringComparison.Ordinal);
        Assert.Contains("(workstation/claude)", listed, StringComparison.Ordinal);
        Assert.Contains("55L", listed, StringComparison.Ordinal);
        Assert.Contains("[my-app]", listed, StringComparison.Ordinal);

        var findZeroJson = await _cli.RunAsync("raw", "find", "nonexistent_term", "--json");
        Assert.Equal(0, findZeroJson.ExitCode);
        var findObj = JsonNode.Parse(findZeroJson.Stdout)!.AsObject();
        Assert.Empty(findObj["items"]!.AsArray());
        Assert.Equal(0, findObj["totalMatches"]!.GetValue<int>());
        var notes = findObj["notes"]!.AsArray();
        Assert.Single(notes);
        Assert.Contains("tacit raw search", notes[0]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Raw_list_defaults_to_20_sessions_shows_truncation_footer_and_supports_until()
    {
        var files = Enumerable.Range(1, 25).Select(i =>
        {
            var day = i <= 5 ? "2026-11-01" : "2026-11-10";
            var minute = (i - 1) % 60;
            var jsonl = $$"""{"ts":"{{day}}T10:{{minute:00}}:00Z","role":"user","text":"session {{i}}"}""" + "\n";
            return ($"workstation/claude/2026-11/s{i:D2}.jsonl", jsonl);
        }).ToArray();
        CliHarness.CommitAll(_cli.Raw, files);
        await _cli.StartServiceAsync();

        var defaultList = await _cli.RunAsync("raw", "list");
        Assert.Equal(0, defaultList.ExitCode);
        var sessionLines = defaultList.Stdout.Split('\n').Where(line => line.StartsWith("raw:", StringComparison.Ordinal)).ToList();
        Assert.Equal(20, sessionLines.Count);
        Assert.Contains("session 25", sessionLines[0], StringComparison.Ordinal);
        Assert.EndsWith("Showing 20 of 25 sessions (use --limit or filters to see more).", defaultList.Stdout.TrimEnd(), StringComparison.Ordinal);

        var fullList = await _cli.RunAsync("raw", "list", "--limit", "25");
        Assert.Equal(0, fullList.ExitCode);
        Assert.Equal(25, fullList.Stdout.Split('\n').Count(line => line.StartsWith("raw:", StringComparison.Ordinal)));
        Assert.DoesNotContain("Showing ", fullList.Stdout, StringComparison.Ordinal);

        var jsonList = await _cli.RunAsync("raw", "list", "--limit", "5", "--json");
        Assert.Equal(0, jsonList.ExitCode);
        var jsonObj = JsonNode.Parse(jsonList.Stdout)!.AsObject();
        Assert.Equal(5, jsonObj["sessions"]!.AsArray().Count);
        Assert.Equal(25, jsonObj["total"]!.GetValue<int>());
        Assert.DoesNotContain("Showing ", jsonList.Stdout, StringComparison.Ordinal);

        var earlyDay = await _cli.RunAsync("raw", "list", "--since", "2026-11-01", "--until", "2026-11-01");
        Assert.Equal(0, earlyDay.ExitCode);
        Assert.Equal(5, earlyDay.Stdout.Split('\n').Count(line => line.StartsWith("raw:", StringComparison.Ordinal)));
        Assert.Contains("session 5", earlyDay.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("session 6", earlyDay.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("Showing ", earlyDay.Stdout, StringComparison.Ordinal);

        var badLimit = await _cli.RunAsync("raw", "list", "--limit", "0");
        Assert.Equal(1, badLimit.ExitCode);
    }

    [Fact]
    public async Task Probe_calls_the_models_without_a_running_service()
    {
        var working = await _cli.RunAsync("probe");
        var workingJson = await _cli.RunAsync("probe", "--json");
        var embeddingJson = await _cli.RunAsync("probe", "embedding", "--json");
        _cli.Models.EmbeddingDown = true;
        var failing = await _cli.RunAsync("probe");
        var failingJson = await _cli.RunAsync("probe", "--json");
        var decisionOnly = await _cli.RunAsync("probe", "decision");

        Assert.Equal(0, working.ExitCode);
        Assert.Contains("embedding (double-embedding): ok in", working.Stdout, StringComparison.Ordinal);
        Assert.Contains("decision (double-decision): ok in", working.Stdout, StringComparison.Ordinal);

        Assert.Equal(0, workingJson.ExitCode);
        var results = JsonNode.Parse(workingJson.Stdout)!["results"]!.AsArray();
        Assert.Equal(2, results.Count);
        Assert.Equal("double-embedding", results[0]!["model"]!.GetValue<string>());
        Assert.Equal("embedding", results[0]!["role"]!.GetValue<string>());
        Assert.Equal("succeeded", results[0]!["outcome"]!.GetValue<string>());
        Assert.NotNull(results[0]!["elapsedMilliseconds"]);

        Assert.Equal(0, embeddingJson.ExitCode);
        var single = JsonNode.Parse(embeddingJson.Stdout)!["results"]!.AsArray();
        Assert.Single(single);
        Assert.Equal("embedding", single[0]!["role"]!.GetValue<string>());

        Assert.Equal(1, failing.ExitCode);
        Assert.Empty(failing.Stderr);
        Assert.Contains("embedding (double-embedding): failed", failing.Stdout, StringComparison.Ordinal);
        Assert.Equal(1, failingJson.ExitCode);
        Assert.Equal("failed", JsonNode.Parse(failingJson.Stdout)!["results"]![0]!["outcome"]!.GetValue<string>());
        Assert.Equal(0, decisionOnly.ExitCode);
        Assert.DoesNotContain("embedding", decisionOnly.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Probe_fails_with_1_when_the_config_lacks_the_models()
    {
        File.WriteAllText(Path.Combine(_cli.Home.TacitHome, "config.yaml"), "machine:\n  name: workstation\n");

        var result = await _cli.RunAsync("probe");
        var json = await _cli.RunAsync("probe", "--json");

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Stderr);
        Assert.Contains("embedding: not configured", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("decision: not configured", result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("()", result.Stdout, StringComparison.Ordinal);

        Assert.Equal(1, json.ExitCode);
        var items = JsonNode.Parse(json.Stdout)!["results"]!.AsArray();
        Assert.Equal(2, items.Count);
        Assert.Null(items[0]!["model"]);
        Assert.Equal("notConfigured", items[0]!["outcome"]!.GetValue<string>());
    }

    [Fact]
    public async Task Status_and_sync_report_both_repositories()
    {
        // Service down fails with Error: on stderr without --help hint.
        var down = await _cli.RunAsync("status");
        Assert.Equal(1, down.ExitCode);
        Assert.Empty(down.Stdout);
        Assert.StartsWith("Error:", down.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("--help", down.Stderr, StringComparison.Ordinal);

        CliHarness.Commit(_cli.Context, "pages/cache.md", "---\ntitle: Cache\nsummary: Cache notes\nupdated: 2026-12-01\n---\nUse Valkey.\n");
        CliHarness.Commit(_cli.Context, "workstreams/my-app.md", "---\nstatus: active\nsummary: Main work\n---\n## State\nRunning.\n");
        CliHarness.Commit(_cli.Context, "workstreams/done-app.md", "---\nstatus: done\nsummary: Done work\n---\n## State\nDone.\n");
        await _cli.StartServiceAsync();

        var status = await _cli.RunAsync("status");
        var statusJson = await _cli.RunAsync("status", "--json");
        var sync = await _cli.RunAsync("sync", "--repo", "context");
        var syncJson = await _cli.RunAsync("sync", "--repo", "context", "--json");
        var reindex = await _cli.RunAsync("reindex");
        var reindexJson = await _cli.RunAsync("reindex", "--json");

        Assert.Equal(0, status.ExitCode);
        Assert.Contains("on workstation", status.Stdout, StringComparison.Ordinal);
        Assert.Contains("  config  " + Path.Combine(_cli.Home.TacitHome, "config.yaml"), status.Stdout, StringComparison.Ordinal);
        Assert.Contains("  logs    " + Path.Combine(_cli.Home.TacitHome, "logs"), status.Stdout, StringComparison.Ordinal);
        Assert.Contains("context (", status.Stdout, StringComparison.Ordinal);
        Assert.Contains("raw (", status.Stdout, StringComparison.Ordinal);
        Assert.Contains("API key from config.yaml", status.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("test-key", status.Stdout, StringComparison.Ordinal);
        Assert.Contains("Context:", status.Stdout, StringComparison.Ordinal);
        Assert.Contains("pages        1", status.Stdout, StringComparison.Ordinal);
        Assert.Contains("workstreams  1 active (2 total)", status.Stdout, StringComparison.Ordinal);
        Assert.Contains("transcripts  0 on this machine (0 total)", status.Stdout, StringComparison.Ordinal);
        Assert.Contains("chunks embedded", status.Stdout, StringComparison.Ordinal);

        var statusNode = JsonNode.Parse(statusJson.Stdout)!;
        Assert.Equal(0, statusNode["generation"]!.GetValue<int>());
        Assert.Equal(1, statusNode["context"]!["pages"]!.GetValue<int>());
        Assert.Equal(1, statusNode["context"]!["activeWorkstreams"]!.GetValue<int>());
        Assert.Equal(2, statusNode["context"]!["totalWorkstreams"]!.GetValue<int>());
        Assert.Equal(0, statusNode["context"]!["totalTranscripts"]!.GetValue<int>());
        Assert.Equal(0, statusNode["context"]!["totalChunks"]!.GetValue<int>());
        Assert.Equal(0, statusNode["context"]!["embeddedChunks"]!.GetValue<int>());

        // Touch config.yaml to verify Notices points to `tacit restart`.
        File.AppendAllText(Path.Combine(_cli.Home.TacitHome, "config.yaml"), "\n# changed\n");
        var changedStatus = await _cli.RunAsync("status");
        Assert.Contains("Notices:", changedStatus.Stdout, StringComparison.Ordinal);
        Assert.Contains("tacit restart", changedStatus.Stdout, StringComparison.Ordinal);

        Assert.Equal(0, sync.ExitCode);
        Assert.StartsWith("context (", sync.Stdout, StringComparison.Ordinal);
        Assert.Contains(": local", sync.Stdout, StringComparison.Ordinal);
        Assert.Equal(0, syncJson.ExitCode);
        var syncRepos = JsonNode.Parse(syncJson.Stdout)!["repos"]!.AsArray();
        Assert.Single(syncRepos);
        Assert.Equal("context", syncRepos[0]!["repo"]!.GetValue<string>());

        Assert.Equal(0, reindex.ExitCode);
        Assert.Contains("Indexed 0 transcripts", reindex.Stdout, StringComparison.Ordinal);
        Assert.Equal(0, reindexJson.ExitCode);
        var reindexNode = JsonNode.Parse(reindexJson.Stdout)!;
        Assert.False(reindexNode.AsObject().ContainsKey("pages"));
        Assert.Equal(0, reindexNode["transcripts"]!.GetValue<int>());

        // Missing workstream runtime failure emits Error: on stderr without --help hint.
        var missingWs = await _cli.RunAsync("ws", "show", "missing-app");
        Assert.Equal(1, missingWs.ExitCode);
        Assert.Empty(missingWs.Stdout);
        Assert.StartsWith("Error:", missingWs.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("--help", missingWs.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Raw_scan_plugin_and_raw_clear_work_end_to_end_via_cli()
    {
        var sessionsDir = Path.Combine(_cli.Home.TacitHome, "sessions-omp");
        Directory.CreateDirectory(sessionsDir);
        var ompPlugin = TestHome.RepoPlugin("omp.py");
        var failingScript = Path.Combine(_cli.Home.TacitHome, "fail-plugin.py");
        File.WriteAllText(failingScript, "import sys\nsys.stdin.read()\nsys.stderr.write('boom')\nsys.exit(3)\n");

        var configPath = Path.Combine(_cli.Home.TacitHome, "config.yaml");
        var yaml = File.ReadAllText(configPath).Replace(
            "  - name: claude\n    contextFile: ~/CLAUDE.md",
            $"  - name: claude\n    contextFile: ~/CLAUDE.md\n  - name: omp\n    contextFile: ~/OMP.md\n    capture:\n      - '{TestHome.PythonExecutable}'\n      - '{ompPlugin}'\n      - '--sessions-dir'\n      - '{sessionsDir}'\n  - name: broken\n    contextFile: ~/BROKEN.md\n    capture:\n      - '{TestHome.PythonExecutable}'\n      - '{failingScript}'",
            StringComparison.Ordinal);
        File.WriteAllText(configPath, yaml);

        await _cli.StartServiceAsync();

        var fresh = Path.Combine(sessionsDir, "recent.jsonl");
        File.WriteAllText(fresh, """
            {"type":"session","cwd":"/tmp/my-app","timestamp":"2026-12-01T09:00:00Z"}
            {"type":"title_change","title":"Fresh active session"}
            {"type":"message","timestamp":"2026-12-01T09:00:00Z","message":{"role":"user","content":"Check whether the forced scan captures active chats."}}
            {"type":"message","timestamp":"2026-12-01T09:05:00Z","message":{"role":"assistant","content":"Forced scan captured it right away."}}
            """ + "\n");
        File.SetLastWriteTimeUtc(fresh, DateTime.UtcNow.AddMinutes(-1));

        // Scanning all clients runs both omp and broken: HTTP 200 with details, CLI exits 1 due to broken client.
        var allScan = await _cli.RunAsync("raw", "scan");
        Assert.Equal(1, allScan.ExitCode);
        Assert.Contains("1 active", allScan.Stdout, StringComparison.Ordinal);
        Assert.Contains("broken: error:", allScan.Stdout, StringComparison.Ordinal);
        Assert.Contains("boom", allScan.Stdout, StringComparison.Ordinal);

        // Scanning just omp with --force succeeds with exit 0 and updates raw list synchronously.
        var forcedScan = await _cli.RunAsync("raw", "scan", "--client", "omp", "--force");
        Assert.Equal(0, forcedScan.ExitCode);
        Assert.Contains("Added 1", forcedScan.Stdout, StringComparison.Ordinal);

        var listed = await _cli.RunAsync("raw", "list", "--limit", "1");
        Assert.Equal(0, listed.ExitCode);
        Assert.Contains("2026-12-01 09:05", listed.Stdout, StringComparison.Ordinal);
        Assert.Contains("[my-app]", listed.Stdout, StringComparison.Ordinal);
        Assert.Contains("Fresh active session", listed.Stdout, StringComparison.Ordinal);

        // Lexical find works via CLI; missing query and invalid --sort exit with usage error 2.
        var found = await _cli.RunAsync("raw", "find", "forced scan");
        Assert.Equal(0, found.ExitCode);
        Assert.Contains($"raw:{TacitContext.Core.Configuration.ContentHash.Of("workstation/omp/2026-12/recent")[..8]}#L", found.Stdout, StringComparison.Ordinal);
        Assert.Contains("workstation/omp", found.Stdout, StringComparison.Ordinal);
        Assert.Equal(2, (await _cli.RunAsync("raw", "find")).ExitCode);
        Assert.Equal(2, (await _cli.RunAsync("raw", "find", "forced", "--sort", "bar")).ExitCode);
        Assert.Equal(2, (await _cli.RunAsync("raw", "find", "forced", "--sort", "")).ExitCode);

        // raw clear requires --yes and rejects conflicting id + --client with exit 2.
        Assert.Equal(2, (await _cli.RunAsync("raw", "clear")).ExitCode);
        Assert.Equal(2, (await _cli.RunAsync("raw", "clear", "workstation/omp/2026-12/recent", "--client", "omp", "--yes")).ExitCode);

        var cleared = await _cli.RunAsync("raw", "clear", "raw:workstation/omp/2026-12/recent", "--yes");
        Assert.Equal(0, cleared.ExitCode);
        Assert.Contains("Cleared 1 transcript (session).", cleared.Stdout, StringComparison.Ordinal);
        Assert.Contains("No transcripts.", (await _cli.RunAsync("raw", "list")).Stdout, StringComparison.Ordinal);

        var scanHelp = await _cli.RunAsync("raw", "scan", "--help");
        Assert.Contains("--rescan", scanHelp.Stdout, StringComparison.Ordinal);
        var clearHelp = await _cli.RunAsync("raw", "clear", "--help");
        Assert.Contains("--yes", clearHelp.Stdout, StringComparison.Ordinal);
        var docsWrite = await _cli.RunAsync("docs", "how-to-write");
        Assert.Equal(0, docsWrite.ExitCode);
        Assert.Contains("raw clear", docsWrite.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Status_reports_capture_observability_relative_times_errors_and_auto_scan_off()
    {
        var sessionsDir = Path.Combine(_cli.Home.TacitHome, "sessions-obs");
        Directory.CreateDirectory(sessionsDir);
        var ompPlugin = TestHome.RepoPlugin("omp.py");
        var failFlag = Path.Combine(_cli.Home.TacitHome, "broken-flag.txt");
        File.WriteAllText(failFlag, "fail");
        var brokenScript = Path.Combine(_cli.Home.TacitHome, "obs-broken.py");
        File.WriteAllText(brokenScript, $$"""
            import os, sys
            sys.stdin.read()
            if os.path.exists({{JsonSerializer.Serialize(failFlag)}}):
                sys.stderr.write("line1\nAuthorization: Bearer sk-cli-secret-1234567890abcdef\nKeyError: 'turns'\n")
                sys.exit(3)
            """);

        var configPath = Path.Combine(_cli.Home.TacitHome, "config.yaml");
        var yaml = File.ReadAllText(configPath)
            .Replace(
                "  - name: claude\n    contextFile: ~/CLAUDE.md",
                $"  - name: claude\n    contextFile: ~/CLAUDE.md\n  - name: omp\n    contextFile: ~/OMP.md\n    capture:\n      - '{TestHome.PythonExecutable}'\n      - '{ompPlugin}'\n      - '--sessions-dir'\n      - '{sessionsDir}'\n  - name: broken\n    contextFile: ~/BROKEN.md\n    capture:\n      - '{TestHome.PythonExecutable}'\n      - '{brokenScript}'",
                StringComparison.Ordinal)
            + "\nraw:\n  scanMinutes: 0\n";
        File.WriteAllText(configPath, yaml);

        await _cli.StartServiceAsync();

        var fresh = Path.Combine(sessionsDir, "chat.jsonl");
        File.WriteAllText(fresh, """
            {"type":"session","cwd":"/tmp/my-app","timestamp":"2026-12-01T09:00:00Z"}
            {"type":"title_change","title":"Observability chat"}
            {"type":"message","timestamp":"2026-12-01T09:00:00Z","message":{"role":"user","content":"Check capture status output."}}
            {"type":"message","timestamp":"2026-12-01T09:05:00Z","message":{"role":"assistant","content":"Status output is visible."}}
            """ + "\n");
        File.SetLastWriteTimeUtc(fresh, DateTime.UtcNow.AddMinutes(-1));

        // Initial state with scanMinutes: 0 and no scans yet.
        var initialText = await _cli.RunAsync("status");
        var initialJson = JsonNode.Parse((await _cli.RunAsync("status", "--json")).Stdout)!;
        Assert.Equal(0, initialText.ExitCode);
        Assert.Equal(0, initialJson["scanMinutes"]!.GetValue<int>());
        Assert.Contains("sessions not captured", initialText.Stdout, StringComparison.Ordinal);
        Assert.Contains("captured (auto-scan off)", initialText.Stdout, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_cli.Home.TacitHome, "state", "capture.db")));

        var initClients = initialJson["clients"]!.AsArray();
        Assert.Null(initClients.Single(c => c!["name"]!.GetValue<string>() == "claude")!["capture"]);
        var initOmp = initClients.Single(c => c!["name"]!.GetValue<string>() == "omp")!["capture"]!;
        Assert.Null(initOmp["lastRunAt"]);
        Assert.Null(initOmp["lastOkAt"]);
        Assert.Null(initOmp["lastCapturedAt"]);
        Assert.Null(initOmp["lastError"]);

        // Dry-run does not touch run status or create capture.db.
        Assert.Equal(1, (await _cli.RunAsync("raw", "scan", "--dry-run")).ExitCode);
        Assert.False(File.Exists(Path.Combine(_cli.Home.TacitHome, "state", "capture.db")));

        // Single-client scan updates only omp.
        Assert.Equal(0, (await _cli.RunAsync("raw", "scan", "--client", "omp", "--force")).ExitCode);
        var afterOmp = await _cli.RunAsync("status");
        Assert.Contains("captured (ok just now, last new just now; auto-scan off)", afterOmp.Stdout, StringComparison.Ordinal);
        Assert.Contains("captured (auto-scan off)", afterOmp.Stdout, StringComparison.Ordinal);

        // Advance injected clock by 2 hours, scan all -> omp has no new sessions, broken fails with redacted error.
        _cli.Home.Clock.Elapse(TimeSpan.FromHours(2));
        Assert.Equal(1, (await _cli.RunAsync("raw", "scan")).ExitCode);

        var afterAll = await _cli.RunAsync("status");
        Assert.Equal(0, afterAll.ExitCode);
        Assert.Contains("captured (ok just now, last new 2h ago; auto-scan off)", afterAll.Stdout, StringComparison.Ordinal);
        Assert.Contains("capture failed (just now)", afterAll.Stdout, StringComparison.Ordinal);
        Assert.Contains("    error: Plugin exited with code 3:", afterAll.Stdout, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", afterAll.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-cli-secret-", afterAll.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("Notices:", afterAll.Stdout, StringComparison.Ordinal);

        var failedJson = JsonNode.Parse((await _cli.RunAsync("status", "--json")).Stdout)!;
        var brokenCapture = failedJson["clients"]!.AsArray().Single(c => c!["name"]!.GetValue<string>() == "broken")!["capture"]!;
        var ompBeforeClear = failedJson["clients"]!.AsArray().Single(c => c!["name"]!.GetValue<string>() == "omp")!["capture"]!.ToJsonString();
        Assert.StartsWith("Plugin exited with code 3: ", brokenCapture["lastError"]!.GetValue<string>(), StringComparison.Ordinal);

        // raw clear (by client and machine) and reindex preserve capture run status.
        Assert.Equal(0, (await _cli.RunAsync("raw", "clear", "--client", "omp", "--yes")).ExitCode);
        Assert.Equal(0, (await _cli.RunAsync("raw", "clear", "--yes")).ExitCode);
        Assert.Equal(0, (await _cli.RunAsync("reindex")).ExitCode);
        var afterClearJson = JsonNode.Parse((await _cli.RunAsync("status", "--json")).Stdout)!;
        Assert.Equal(ompBeforeClear, afterClearJson["clients"]!.AsArray().Single(c => c!["name"]!.GetValue<string>() == "omp")!["capture"]!.ToJsonString());

        // Fixing broken plugin clears lastError and restores healthy output.
        File.Delete(failFlag);
        Assert.Equal(0, (await _cli.RunAsync("raw", "scan", "--client", "broken")).ExitCode);
        var recovered = await _cli.RunAsync("status");
        Assert.DoesNotContain("capture failed", recovered.Stdout, StringComparison.Ordinal);
        Assert.Contains("captured (ok just now, no new yet; auto-scan off)", recovered.Stdout, StringComparison.Ordinal);
    }
}
