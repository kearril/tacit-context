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
    public async Task Guide_subcommands_print_references_without_a_running_service()
    {
        var contextPath = Path.GetFullPath(_cli.Context);

        var search = await _cli.RunAsync("guide", "search");
        Assert.Equal(0, search.ExitCode);
        Assert.Contains($"Context directory: {contextPath}", search.Stdout, StringComparison.Ordinal);
        Assert.Contains("tacit page list", search.Stdout, StringComparison.Ordinal);
        Assert.Contains("tacit page show <slug>", search.Stdout, StringComparison.Ordinal);
        Assert.Contains("tacit page search", search.Stdout, StringComparison.Ordinal);
        Assert.Contains("tacit raw find", search.Stdout, StringComparison.Ordinal);
        Assert.Contains("tacit raw search", search.Stdout, StringComparison.Ordinal);
        Assert.Contains("tacit raw show", search.Stdout, StringComparison.Ordinal);

        var write = await _cli.RunAsync("guide", "write");
        Assert.Equal(0, write.ExitCode);
        Assert.Contains($"Context directory: {contextPath}", write.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(Path.Combine(contextPath, "persona.md"), write.Stdout, StringComparison.Ordinal);
        Assert.Contains("tacit ws new <name>", write.Stdout, StringComparison.Ordinal);
        Assert.Contains("tacit ws update <name>", write.Stdout, StringComparison.Ordinal);
        Assert.Contains("tacit check", write.Stdout, StringComparison.Ordinal);
        Assert.Contains("pages/<slug>.md", write.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("tacit search", write.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("tacit page new", write.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("tacit page supersede", write.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("candidates.md", write.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Guide_resolves_configured_memory_path_and_falls_back_when_config_is_missing()
    {
        var customContext = _cli.Home.PathFor("custom-context");
        File.WriteAllText(Path.Combine(_cli.Home.TacitHome, "config.yaml"), $"context:\n  path: {customContext}\n");

        foreach (var sub in new[] { "search", "write" })
        {
            var configured = await _cli.RunAsync("guide", sub);
            Assert.Equal(0, configured.ExitCode);
            Assert.Contains($"Context directory: {Path.GetFullPath(customContext)}", configured.Stdout, StringComparison.Ordinal);
        }

        File.Delete(Path.Combine(_cli.Home.TacitHome, "config.yaml"));
        foreach (var sub in new[] { "search", "write" })
        {
            var fallback = await _cli.RunAsync("guide", sub);
            Assert.Equal(0, fallback.ExitCode);
            Assert.Contains($"Context directory: {Path.GetFullPath(Path.Combine(_cli.Home.TacitHome, "context"))}", fallback.Stdout, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_command_that_needs_the_service_fails_with_1_when_it_is_not_running()
    {
        var result = await _cli.RunAsync("page", "search", "foo");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains($"tacit serve is not running on 127.0.0.1:{_cli.Port}", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_config_without_models_still_says_the_service_is_not_running()
    {
        File.WriteAllText(Path.Combine(_cli.Home.TacitHome, "config.yaml"), $"server:\n  port: {_cli.Port}\n");

        var result = await _cli.RunAsync("page", "search", "foo");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("tacit serve is not running", result.Stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("nonsense")]
    [InlineData("search", "foo")]
    [InlineData("search")]
    [InlineData("page")]
    [InlineData("page", "show")]
    [InlineData("page", "search")]
    [InlineData("page", "get", "x")]
    [InlineData("page", "new", "x", "--title", "X")]
    [InlineData("page", "update", "x")]
    [InlineData("page", "corroborate", "x")]
    [InlineData("page", "supersede", "a", "b")]
    [InlineData("page", "history", "x")]
    [InlineData("raw", "search")]
    [InlineData("persona")]
    [InlineData("persona", "")]
    [InlineData("persona", "", "--json")]
    [InlineData("persona", "   ")]
    [InlineData("persona", "linux", "--all")]
    [InlineData("rules", "list")]
    [InlineData("rules", "show", "linux")]
    [InlineData("review")]
    [InlineData("review", "approve")]
    [InlineData("sync", "--repo", "elsewhere")]
    [InlineData("ws", "list", "--status", "active")]
    [InlineData("ws", "set", "app", "--section", "State")]
    [InlineData("ws", "log", "app")]
    [InlineData("ws", "status", "app", "done")]
    [InlineData("ws", "new")]
    [InlineData("ws", "new", "app")]
    [InlineData("ws", "new", "app", "--summary", "   ")]
    [InlineData("ws", "update", "app")]
    [InlineData("ws", "update", "", "--log", "hi")]
    public async Task Usage_errors_and_removed_commands_exit_with_2(params string[] args)
    {
        var result = await _cli.RunAsync(args);

        Assert.Equal(2, result.ExitCode);
        Assert.NotEmpty(result.Stderr);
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
        CliHarness.Commit(_cli.Context, "pages/older.md",
            "---\ntitle: Older Note\nsummary: Earlier guide\nupdated: 2026-01-01\n---\n\nOld details.\n");
        CliHarness.Commit(_cli.Context, "pages/alpha.md",
            "---\ntitle: Alpha Note\nupdated: 2026-01-01\n---\n\nSame day, no summary.\n");
        CliHarness.Commit(_cli.Context, "pages/newer.md",
            "---\ntitle: Newer Cache\nsummary: Valkey setup\nupdated: 2026-10-15\n---\n\nUse Valkey for the session cache. See [[older]] and [[missing]].\n");
        CliHarness.Commit(_cli.Context, "pages/undated.md",
            "---\ntitle: \"\"\nsummary: No date yet\n---\n\nLine 1.\nLine 2.\n");
        CliHarness.Commit(_cli.Raw, "workstation/claude/2026-10/s1.jsonl",
            """{"ts":"2026-10-30T09:00:00Z","role":"user","text":"RawOnlyKeyword appears only in transcripts."}""" + "\n");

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

        var listed = await _cli.RunAsync("page", "list");
        Assert.Equal(0, listed.ExitCode);
        Assert.DoesNotContain(_cli.Context, listed.Stdout, StringComparison.Ordinal);
        Assert.Equal(
            [
                "pages/newer.md  2026-10-15  Newer Cache",
                "pages/alpha.md  2026-01-01  Alpha Note",
                "pages/older.md  2026-01-01  Older Note",
                "pages/undated.md  -  undated",
            ],
            listed.Stdout.TrimEnd().Split('\n'));

        var limited = await _cli.RunAsync("page", "list", "--limit", "1");
        Assert.Equal(0, limited.ExitCode);
        Assert.Equal("pages/newer.md  2026-10-15  Newer Cache", limited.Stdout.TrimEnd());

        var verbose = await _cli.RunAsync("page", "list", "--verbose");
        Assert.Equal(0, verbose.ExitCode);
        Assert.Equal(
            [
                "pages/newer.md  2026-10-15  7L  Newer Cache — Valkey setup",
                "pages/alpha.md  2026-01-01  6L  Alpha Note",
                "pages/older.md  2026-01-01  7L  Older Note — Earlier guide",
                "pages/undated.md  -  7L  undated — No date yet",
            ],
            verbose.Stdout.TrimEnd().Split('\n'));

        var jsonList = await _cli.RunAsync("page", "list", "--json");
        Assert.Equal(0, jsonList.ExitCode);
        Assert.Equal(7, JsonNode.Parse(jsonList.Stdout)!["pages"]![0]!["lines"]!.GetValue<int>());

        Assert.NotEqual(0, (await _cli.RunAsync("page", "list", "--limit", "0")).ExitCode);
        Assert.NotEqual(0, (await _cli.RunAsync("page", "list", "--limit", "-1")).ExitCode);

        var pageSearch = await _cli.RunAsync("page", "search", "Valkey");
        Assert.Equal(0, pageSearch.ExitCode);
        Assert.DoesNotContain(_cli.Context, pageSearch.Stdout, StringComparison.Ordinal);
        Assert.Contains("1. pages/newer.md#L7-7  (2026-10-15)  Newer Cache", pageSearch.Stdout, StringComparison.Ordinal);
        Assert.Contains("   Summary: Valkey setup", pageSearch.Stdout, StringComparison.Ordinal);
        Assert.Contains("   Match: Use Valkey for the session cache.", pageSearch.Stdout, StringComparison.Ordinal);
        Assert.Contains("   Links: pages/older.md", pageSearch.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("pages/missing.md", pageSearch.Stdout, StringComparison.Ordinal);

        var rawSearch = await _cli.RunAsync("raw", "search", "RawOnlyKeyword");
        Assert.Equal(0, rawSearch.ExitCode);
        Assert.Contains("raw:workstation/claude/2026-10/s1", rawSearch.Stdout, StringComparison.Ordinal);

        var pageMiss = await _cli.RunAsync("page", "search", "RawOnlyKeyword");
        Assert.Equal(0, pageMiss.ExitCode);
        Assert.Equal("No relevant context.", pageMiss.Stdout.Trim());

        Assert.NotEqual(0, (await _cli.RunAsync("page", "search", "   ")).ExitCode);
        Assert.NotEqual(0, (await _cli.RunAsync("page", "search", "Valkey", "--limit", "0")).ExitCode);
        Assert.NotEqual(0, (await _cli.RunAsync("raw", "search", "   ")).ExitCode);
        Assert.NotEqual(0, (await _cli.RunAsync("raw", "search", "RawOnlyKeyword", "--limit", "-1")).ExitCode);
    }

    [Fact]
    public async Task Page_show_prints_body_without_frontmatter_and_validates_input()
    {
        CliHarness.Commit(_cli.Context, "pages/newer.md",
            "---\ntitle: Newer Cache\nsummary: Valkey setup\nupdated: 2026-10-15\n---\n\nUse Valkey for the session cache.\nSecond line.\n");
        CliHarness.Commit(_cli.Context, "pages/plain.md", "No frontmatter here.\n");
        CliHarness.Commit(_cli.Context, "pages/broken.md", "---\ntitle: [unclosed\n---\n\nBroken header body.\n");
        CliHarness.Commit(_cli.Context, "pages/empty.md", "---\ntitle: Empty\nsummary: Empty page\nupdated: 2026-10-15\n---\n\n");
        CliHarness.Commit(_cli.Context, "pages/spaced.md",
            "---\ntitle: Spaced\nsummary: Spaced lines\nupdated: 2026-10-15\n---\n\nLine one  \nLine two.\n");
        await _cli.StartServiceAsync();

        var expected = "Use Valkey for the session cache.\nSecond line.";
        foreach (var input in new[] { "newer", "newer.md", "pages/newer.md" })
        {
            var shown = await _cli.RunAsync("page", "show", input);
            Assert.Equal(0, shown.ExitCode);
            Assert.Equal(expected, shown.Stdout.TrimEnd('\r', '\n'));
            Assert.DoesNotContain("---", shown.Stdout, StringComparison.Ordinal);
            Assert.DoesNotContain("title:", shown.Stdout, StringComparison.Ordinal);
            Assert.DoesNotContain("summary:", shown.Stdout, StringComparison.Ordinal);
            Assert.DoesNotContain("updated:", shown.Stdout, StringComparison.Ordinal);
            Assert.DoesNotContain("# Newer Cache", shown.Stdout, StringComparison.Ordinal);
        }

        var plain = await _cli.RunAsync("page", "show", "plain");
        Assert.Equal(0, plain.ExitCode);
        Assert.Equal("No frontmatter here.", plain.Stdout.TrimEnd('\r', '\n'));

        var broken = await _cli.RunAsync("page", "show", "broken");
        Assert.Equal(0, broken.ExitCode);
        Assert.Equal("Broken header body.", broken.Stdout.TrimEnd('\r', '\n'));

        var empty = await _cli.RunAsync("page", "show", "empty");
        Assert.Equal(0, empty.ExitCode);
        Assert.Equal("", empty.Stdout.Trim());

        var spaced = await _cli.RunAsync("page", "show", "spaced");
        Assert.Equal(0, spaced.ExitCode);
        Assert.Equal("Line one  \nLine two.", spaced.Stdout.TrimEnd('\r', '\n'));

        var json = await _cli.RunAsync("page", "show", "newer", "--json");
        Assert.Equal(0, json.ExitCode);
        var document = JsonNode.Parse(json.Stdout)!;
        Assert.Equal("newer", document["slug"]!.GetValue<string>());
        Assert.Contains("title: Newer Cache", document["text"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("Use Valkey for the session cache.", document["text"]!.GetValue<string>(), StringComparison.Ordinal);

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
    public async Task Workstream_show_omits_frontmatter_and_duplicate_wikilink_references()
    {
        CliHarness.Commit(_cli.Context, "pages/cache.md",
            "---\ntitle: Cache Guide\nsummary: Valkey setup\nupdated: 2026-10-15\n---\n\nUse Valkey.\n");
        CliHarness.Commit(_cli.Context, "workstreams/app.md",
            "---\nstatus: active\nsummary: App work\n---\n\n## Background\nApp background.\n\n## State\nUse [[cache]] here.\n\n## References\n- [[cache]]\n");
        CliHarness.Commit(_cli.Context, "workstreams/annotated.md",
            "---\nstatus: paused\nsummary: Annotated\n---\n\n## State\nSee [[cache]].\n\n## References\n- [[cache]] — preferred guide\n");
        CliHarness.Commit(_cli.Context, "workstreams/aliased.md",
            "---\nstatus: active\nsummary: Aliased\n---\n\n## State\nSee [[cache]].\n\n## References\n- [[cache|Cache Guide]]\n");
        CliHarness.Commit(_cli.Context, "workstreams/unresolved.md",
            "---\nstatus: active\nsummary: Unresolved\n---\n\n## State\nSee [[missing]].\n\n## References\n- [[missing]]\n- [[Cache-Choice]]\n");
        await _cli.StartServiceAsync();

        var shown = await _cli.RunAsync("ws", "show", "app");
        Assert.Equal(0, shown.ExitCode);
        Assert.DoesNotContain("status: active", shown.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("summary: App work", shown.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("## References", shown.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("- [[cache]]", shown.Stdout, StringComparison.Ordinal);
        Assert.Contains("## Background\nApp background.", shown.Stdout, StringComparison.Ordinal);
        Assert.Contains("## State\nUse [[cache]] here.", shown.Stdout, StringComparison.Ordinal);
        Assert.Contains("--- Referenced pages ---\n- pages/cache.md: Cache Guide — Valkey setup", shown.Stdout, StringComparison.Ordinal);

        var annotated = await _cli.RunAsync("ws", "show", "annotated");
        Assert.Equal(0, annotated.ExitCode);
        Assert.Contains("## References\n- [[cache]] — preferred guide", annotated.Stdout, StringComparison.Ordinal);
        Assert.Contains("--- Referenced pages ---", annotated.Stdout, StringComparison.Ordinal);

        var aliased = await _cli.RunAsync("ws", "show", "aliased");
        Assert.Equal(0, aliased.ExitCode);
        Assert.DoesNotContain("## References", aliased.Stdout, StringComparison.Ordinal);
        Assert.Contains("--- Referenced pages ---\n- pages/cache.md: Cache Guide — Valkey setup", aliased.Stdout, StringComparison.Ordinal);

        var unresolved = await _cli.RunAsync("ws", "show", "unresolved");
        Assert.Equal(0, unresolved.ExitCode);
        Assert.Contains("## References\n- [[missing]]\n- [[Cache-Choice]]", unresolved.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("--- Referenced pages ---", unresolved.Stdout, StringComparison.Ordinal);

        var json = await _cli.RunAsync("ws", "show", "app", "--json");
        Assert.Equal(0, json.ExitCode);
        Assert.Contains("status: active", JsonNode.Parse(json.Stdout)!["text"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Workstream_show_appends_referenced_page_summaries_and_omits_when_none()
    {
        CliHarness.Commit(_cli.Context, "pages/cache.md",
            "---\ntitle: Cache Guide\nsummary: Valkey setup\nupdated: 2026-10-15\n---\n\nUse Valkey.\n");
        CliHarness.Commit(_cli.Context, "pages/tls.md",
            "---\ntitle: TLS Guide\nupdated: 2026-10-16\n---\n\nUse fullchain.\n");
        await _cli.StartServiceAsync();

        Assert.Equal(0, (await _cli.RunAsync("ws", "new", "app", "--summary", "App work",
            "--background", "See [[cache|Valkey]], [[missing]], [[tls]] and [[cache]] again. Ignore `[[tls]]`.",
            "--state", "Initial")).ExitCode);
        var shown = await _cli.RunAsync("ws", "show", "app");
        Assert.Equal(0, shown.ExitCode);
        Assert.Contains(
            "--- Referenced pages ---\n- pages/cache.md: Cache Guide — Valkey setup\n- pages/tls.md: TLS Guide",
            shown.Stdout,
            StringComparison.Ordinal);
        Assert.DoesNotContain("TLS Guide —", shown.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("missing.md", shown.Stdout, StringComparison.Ordinal);

        var shownJson = await _cli.RunAsync("ws", "show", "app", "--json");
        var refs = JsonNode.Parse(shownJson.Stdout)!["referencedPages"]!.AsArray();
        Assert.Equal(["cache", "tls"], refs.Select(item => item!["slug"]!.GetValue<string>()));

        Assert.Equal(0, (await _cli.RunAsync("ws", "new", "plain", "--summary", "No links", "--state", "Only `[[cache]]` in code.")).ExitCode);
        var plainShown = await _cli.RunAsync("ws", "show", "plain");
        Assert.Equal(0, plainShown.ExitCode);
        Assert.DoesNotContain("--- Referenced pages ---", plainShown.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Workstreams_sort_by_status_cap_logs_to_four_and_enforce_guards()
    {
        await _cli.StartServiceAsync();

        Assert.Equal(0, (await _cli.RunAsync("ws", "new", "zeta-done", "--summary", "Done work")).ExitCode);
        Assert.Equal(0, (await _cli.RunAsync("ws", "update", "zeta-done", "--status", "done")).ExitCode);
        Assert.Equal(0, (await _cli.RunAsync("ws", "new", "beta-paused", "--summary", "Paused work")).ExitCode);
        Assert.Equal(0, (await _cli.RunAsync("ws", "update", "beta-paused", "--status", "paused")).ExitCode);
        Assert.Equal(0, (await _cli.RunAsync("ws", "new", "omega-active", "--summary", "Active omega")).ExitCode);
        Assert.Equal(0, (await _cli.RunAsync("ws", "new", "alpha-active", "--summary", "Active alpha")).ExitCode);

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

        // Duplicate new, missing update, invalid status, and secrets are refused (exit 1).
        Assert.Equal(1, (await _cli.RunAsync("ws", "new", "alpha-active", "--summary", "Dup")).ExitCode);
        Assert.Equal(1, (await _cli.RunAsync("ws", "update", "ghost", "--log", "hi")).ExitCode);
        Assert.False(File.Exists(Path.Combine(_cli.Context, "workstreams", "ghost.md")));
        Assert.Equal(1, (await _cli.RunAsync("ws", "update", "alpha-active", "--status", "invalid")).ExitCode);
        Assert.Equal(1, (await _cli.RunAsync("ws", "update", "alpha-active", "--summary", "line1\nline2")).ExitCode);

        const string secret = "ghp_123456789012345678901234567890123456";
        Assert.Equal(1, (await _cli.RunAsync("ws", "update", "alpha-active", "--log", "token " + secret)).ExitCode);
        Assert.Equal(0, (await _cli.RunAsync("ws", "update", "alpha-active", "--log", "token " + secret, "--confirm-no-secret")).ExitCode);

        // Rolling log retains only the latest 4 entries.
        for (var i = 1; i <= 6; i++)
            Assert.Equal(0, (await _cli.RunAsync("ws", "update", "omega-active", "--log", $"step {i}")).ExitCode);
        var shown = (await _cli.RunAsync("ws", "show", "omega-active")).Stdout;
        Assert.DoesNotContain("step 1", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("step 2", shown, StringComparison.Ordinal);
        foreach (var i in Enumerable.Range(3, 4))
            Assert.Contains($"- 2026-11-02 (workstation): step {i}", shown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_refused_write_exits_1_with_the_reason_on_stderr()
    {
        await _cli.StartServiceAsync();
        await _cli.RunAsync("ws", "new", "app", "--summary", "App work");

        var again = await _cli.RunAsync("ws", "new", "app", "--summary", "App work");

        Assert.Equal(1, again.ExitCode);
        Assert.Empty(again.Stdout);
        Assert.NotEmpty(again.Stderr);
    }

    [Fact]
    public async Task Empty_page_list_prints_no_pages_and_json_prints_service_answer()
    {
        await _cli.StartServiceAsync();

        var plain = await _cli.RunAsync("page", "list");
        var json = await _cli.RunAsync("page", "list", "--json");

        Assert.Equal(0, plain.ExitCode);
        Assert.Equal("No pages.", plain.Stdout.Trim());
        Assert.Equal(0, json.ExitCode);
        Assert.Equal("{\"pages\":[]}", json.Stdout.Trim());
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
        for (var n = 6; n <= 60; n++)
            lines.Add($$"""{"ts":"2026-10-30T09:{{n % 60:00}}:00Z","role":"user","text":"line {{n}}"}""");
        CliHarness.Commit(_cli.Raw, "workstation/claude/2026-10/s1.jsonl", string.Join('\n', lines) + "\n");
        await _cli.StartServiceAsync();

        var folded = (await _cli.RunAsync("raw", "show", "raw:workstation/claude/2026-10/s1", "--limit", "5")).Stdout;
        Assert.Contains("raw:workstation/claude/2026-10/s1  lines 1-5 of 60  (my-app)  Fix sqlite lock", folded, StringComparison.Ordinal);
        Assert.Contains("L2 [09:00] user:\nLine one\nwith real newline.", folded, StringComparison.Ordinal);
        Assert.Contains("[L3-L4: 2 tools — pass --tools to expand]", folded, StringComparison.Ordinal);
        Assert.DoesNotContain("Edit: src/db.cs", folded, StringComparison.Ordinal);
        Assert.Contains("L5 [09:01] assistant:\nFixed with WAL.", folded, StringComparison.Ordinal);

        var expanded = (await _cli.RunAsync("raw", "show", "raw:workstation/claude/2026-10/s1", "--from", "2", "--to", "5", "--tools")).Stdout;
        Assert.Contains("L3 [09:00] tool: Edit: src/db.cs", expanded, StringComparison.Ordinal);
        Assert.Contains("L4 [09:00] tool: Bash: dotnet test", expanded, StringComparison.Ordinal);

        var range = (await _cli.RunAsync("raw", "show", "workstation/claude/2026-10/s1#L40-52")).Stdout;
        Assert.Contains("lines 40-52 of 60  (my-app)  Fix sqlite lock", range, StringComparison.Ordinal);
        Assert.Contains("L52 [09:52] user:\nline 52", range, StringComparison.Ordinal);

        var tail = (await _cli.RunAsync("raw", "show", "workstation/claude/2026-10/s1", "--tail", "2")).Stdout;
        Assert.Contains("lines 59-60 of 60", tail, StringComparison.Ordinal);
        Assert.Contains("L60", tail, StringComparison.Ordinal);

        var pastEnd = (await _cli.RunAsync("raw", "show", "workstation/claude/2026-10/s1", "--from", "100")).Stdout;
        Assert.Contains("no lines at L100 (total 60)", pastEnd, StringComparison.Ordinal);

        var missing = await _cli.RunAsync("raw", "show", "workstation/claude/2026-10/none");
        Assert.Equal(1, missing.ExitCode);

        var listed = (await _cli.RunAsync("raw", "list", "--cwd", "my-app")).Stdout;
        Assert.Contains("raw:workstation/claude/2026-10/s1", listed, StringComparison.Ordinal);
        Assert.Contains("60L", listed, StringComparison.Ordinal);
        Assert.Contains("[my-app]", listed, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Raw_show_prints_footer_pagination_hint_only_when_truncated_and_keeps_json_clean()
    {
        static string BuildTranscript(int count) =>
            string.Join('\n', Enumerable.Range(1, count)
                .Select(n => $$"""{"ts":"2026-10-30T09:00:00Z","role":"user","text":"line {{n}}"}""")) + "\n";

        CliHarness.Commit(_cli.Raw, "workstation/claude/2026-10/short50.jsonl", BuildTranscript(50));
        CliHarness.Commit(_cli.Raw, "workstation/claude/2026-10/oneover51.jsonl", BuildTranscript(51));
        CliHarness.Commit(_cli.Raw, "workstation/claude/2026-10/medium55.jsonl", BuildTranscript(55));
        CliHarness.Commit(_cli.Raw, "workstation/claude/2026-10/long170.jsonl", BuildTranscript(170));
        await _cli.StartServiceAsync();

        var mediumDefault = await _cli.RunAsync("raw", "show", "workstation/claude/2026-10/medium55");
        Assert.Equal(0, mediumDefault.ExitCode);
        Assert.EndsWith("[5 more lines after L50 (total 55) — pass #L51-55 or --tail 5]", mediumDefault.Stdout.TrimEnd(), StringComparison.Ordinal);

        var mediumSlice = await _cli.RunAsync("raw", "show", "workstation/claude/2026-10/medium55#L35-49");
        Assert.Equal(0, mediumSlice.ExitCode);
        Assert.EndsWith("[6 more lines after L49 (total 55) — pass #L50-55 or --tail 6]", mediumSlice.Stdout.TrimEnd(), StringComparison.Ordinal);

        var longDefault = await _cli.RunAsync("raw", "show", "workstation/claude/2026-10/long170");
        Assert.Equal(0, longDefault.ExitCode);
        Assert.EndsWith("[120 more lines after L50 (total 170) — pass #L51-100 or --tail 50]", longDefault.Stdout.TrimEnd(), StringComparison.Ordinal);

        var oneOver = await _cli.RunAsync("raw", "show", "workstation/claude/2026-10/oneover51");
        Assert.Equal(0, oneOver.ExitCode);
        Assert.EndsWith("[1 more line after L50 (total 51) — pass #L51 or --tail 1]", oneOver.Stdout.TrimEnd(), StringComparison.Ordinal);

        var mediumTail = await _cli.RunAsync("raw", "show", "workstation/claude/2026-10/medium55", "--tail", "12");
        Assert.Equal(0, mediumTail.ExitCode);
        Assert.DoesNotContain("more line", mediumTail.Stdout, StringComparison.Ordinal);

        var shortDefault = await _cli.RunAsync("raw", "show", "workstation/claude/2026-10/short50");
        Assert.Equal(0, shortDefault.ExitCode);
        Assert.DoesNotContain("more line", shortDefault.Stdout, StringComparison.Ordinal);

        var jsonTruncated = await _cli.RunAsync("raw", "show", "workstation/claude/2026-10/medium55", "--json");
        Assert.Equal(0, jsonTruncated.ExitCode);
        Assert.DoesNotContain("more lines after", jsonTruncated.Stdout, StringComparison.Ordinal);
        var jsonObj = JsonNode.Parse(jsonTruncated.Stdout)!.AsObject();
        Assert.Equal(1, jsonObj["from"]!.GetValue<int>());
        Assert.Equal(50, jsonObj["to"]!.GetValue<int>());
        Assert.Equal(55, jsonObj["total"]!.GetValue<int>());
        Assert.Equal(
            ["cwd", "from", "id", "lines", "title", "to", "total"],
            jsonObj.Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal));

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
        for (var i = 1; i <= 25; i++)
        {
            var day = i <= 5 ? "2026-11-01" : "2026-11-10";
            var minute = (i - 1) % 60;
            var jsonl = $$"""{"ts":"{{day}}T10:{{minute:00}}:00Z","role":"user","text":"session {{i}}"}""" + "\n";
            CliHarness.Commit(_cli.Raw, $"workstation/claude/2026-11/s{i:D2}.jsonl", jsonl);
        }
        await _cli.StartServiceAsync();

        var defaultList = await _cli.RunAsync("raw", "list");
        Assert.Equal(0, defaultList.ExitCode);
        var sessionLines = defaultList.Stdout.Split('\n').Where(line => line.StartsWith("raw:", StringComparison.Ordinal)).ToList();
        Assert.Equal(20, sessionLines.Count);
        Assert.Contains("raw:workstation/claude/2026-11/s25", sessionLines[0], StringComparison.Ordinal);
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
        Assert.Contains("raw:workstation/claude/2026-11/s05", earlyDay.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("raw:workstation/claude/2026-11/s06", earlyDay.Stdout, StringComparison.Ordinal);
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
        Assert.DoesNotContain("candidates", status.Stdout, StringComparison.OrdinalIgnoreCase);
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
        Assert.True(statusNode["context"]!["embeddedChunks"]!.GetValue<int>() <= statusNode["context"]!["totalChunks"]!.GetValue<int>());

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
        Assert.Contains("Indexed 1 pages and 0 transcripts", reindex.Stdout, StringComparison.Ordinal);
        Assert.Equal(0, reindexJson.ExitCode);
        var reindexNode = JsonNode.Parse(reindexJson.Stdout)!;
        Assert.Equal(1, reindexNode["pages"]!.GetValue<int>());
        Assert.Equal(0, reindexNode["transcripts"]!.GetValue<int>());

        // Refused write (secret) emits Error: on stderr without --help hint.
        var refused = await _cli.RunAsync("ws", "new", "secret-ws", "--summary", "Token ghp_abcdefghijklmnopqrstuvwxyz0123456789");
        Assert.Equal(1, refused.ExitCode);
        Assert.Empty(refused.Stdout);
        Assert.StartsWith("Error:", refused.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("--help", refused.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Status_without_models_omits_pending_and_points_to_config_and_fast_search()
    {
        File.WriteAllText(Path.Combine(_cli.Home.TacitHome, "config.yaml"), $"server:\n  port: {_cli.Port}\nmachine:\n  name: workstation\n");
        CliHarness.Commit(_cli.Context, "pages/cache.md", "---\ntitle: Cache\nsummary: Cache notes\nupdated: 2026-12-01\n---\nUse Valkey.\n");
        await _cli.StartServiceAsync();

        var status = await _cli.RunAsync("status");

        Assert.Equal(0, status.ExitCode);
        Assert.DoesNotContain("set on the settings page", status.Stdout, StringComparison.Ordinal);
        Assert.Contains("config.yaml", status.Stdout, StringComparison.Ordinal);
        Assert.Contains("raw find", status.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("raw search --fast", status.Stdout, StringComparison.Ordinal);
        Assert.Contains("0/1 chunks embedded", status.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("pending", status.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sync_shows_pulled_when_remote_advances_while_status_omits_pulled()
    {
        var remote = _cli.Home.PathFor("context-remote.git");
        TestHome.Git(_cli.Home.Root, "init", "-q", "--bare", remote);
        TestHome.Git(_cli.Context, "remote", "add", "origin", remote);
        TestHome.Git(_cli.Context, "push", "-q", "-u", "origin", "HEAD");
        await _cli.StartServiceAsync();
        await _cli.IdleAsync();

        var peer = _cli.Home.PathFor("peer-context");
        TestHome.Git(_cli.Home.Root, "clone", "-q", remote, peer);
        CliHarness.Commit(peer, "pages/from-peer.md", "---\ntitle: From Peer\nsummary: Pulled note\nupdated: 2026-12-02\n---\nSynced from peer.\n");
        TestHome.Git(peer, "push", "-q", "origin", "HEAD");

        var sync = await _cli.RunAsync("sync", "--repo", "context");
        var status = await _cli.RunAsync("status");

        Assert.Equal(0, sync.ExitCode);
        Assert.StartsWith("context (", sync.Stdout, StringComparison.Ordinal);
        Assert.Contains(", pulled", sync.Stdout, StringComparison.Ordinal);
        Assert.Equal(0, status.ExitCode);
        Assert.DoesNotContain(", pulled", status.Stdout, StringComparison.Ordinal);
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

        // Lexical find works via CLI; legacy --fast, missing query and invalid --sort exit with usage error 2.
        var found = await _cli.RunAsync("raw", "find", "forced scan");
        Assert.Equal(0, found.ExitCode);
        Assert.Contains("raw:workstation/omp/2026-12/recent#L", found.Stdout, StringComparison.Ordinal);
        Assert.Equal(2, (await _cli.RunAsync("raw", "search", "forced scan", "--fast")).ExitCode);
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
        var guideWrite = await _cli.RunAsync("guide", "write");
        Assert.Contains("raw clear", guideWrite.Stdout, StringComparison.Ordinal);
    }
}
