using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using TacitContext.Core.Tests;

namespace TacitContext.Cli.Tests;

[Collection(CliCollection.Name)]
public sealed class InitAndServeTests : IAsyncLifetime
{
    private readonly CliHarness _cli = new();

    private string Home => _cli.Home.TacitHome;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _cli.DisposeAsync();

    [Fact]
    public async Task Init_makes_the_home_and_both_repositories_and_changes_nothing_when_run_again()
    {
        var first = await _cli.RunAsync("init");
        var commits = TestHome.Git(_cli.Context, "rev-list", "--count", "HEAD");
        var second = await _cli.RunAsync("init");

        Assert.Equal(0, first.ExitCode);
        Assert.Contains("Created the context repository", first.Stdout, StringComparison.Ordinal);
        Assert.Contains("config.yaml", first.Stdout, StringComparison.Ordinal);
        Assert.Contains("settings page", first.Stdout, StringComparison.Ordinal);
        Assert.Contains("tacit probe", first.Stdout, StringComparison.Ordinal);
        Assert.Contains("tacit status", first.Stdout, StringComparison.Ordinal);
        foreach (var folder in new[] { "context/.git", "raw/.git", "cache", "state", "logs" })
            Assert.True(Directory.Exists(Path.Combine(Home, folder)), folder);
        foreach (var absent in new[] { "prompts", "skills", "backups", "bindings.json", "context/recent", "context/candidates.md" })
            Assert.False(Path.Exists(Path.Combine(Home, absent)), absent);
        Assert.Equal("* text=auto eol=lf\n", File.ReadAllText(Path.Combine(_cli.Context, ".gitattributes")));
        Assert.Equal("* text=auto eol=lf\n", File.ReadAllText(Path.Combine(_cli.Raw, ".gitattributes")));
        Assert.Contains("## About me", File.ReadAllText(Path.Combine(_cli.Context, "persona.md")), StringComparison.Ordinal);
        Assert.Empty(TestHome.Git(_cli.Context, "status", "--porcelain"));
        var config = File.ReadAllText(Path.Combine(Home, "config.yaml"));
        // Everything init chose is a default, and the file holds only what differs from the defaults.
        Assert.Equal("", config);

        Assert.Equal(0, second.ExitCode);
        Assert.Contains("Kept the context repository", second.Stdout, StringComparison.Ordinal);
        Assert.Contains("Kept " + Path.Combine(Home, "config.yaml"), second.Stdout, StringComparison.Ordinal);
        Assert.Equal(commits, TestHome.Git(_cli.Context, "rev-list", "--count", "HEAD"));
    }

    [Fact]
    public async Task Init_clones_a_remote_with_commits_and_points_an_empty_one_at_origin()
    {
        var filled = _cli.Home.PathFor("filled.git");
        var empty = _cli.Home.PathFor("empty.git");
        TestHome.Git(_cli.Home.Root, "init", "-q", "--bare", filled);
        TestHome.Git(_cli.Home.Root, "init", "-q", "--bare", empty);
        var seed = _cli.Home.PathFor("seed");
        TestHome.Git(_cli.Home.Root, "clone", "-q", filled, seed);
        CliHarness.Commit(seed, "persona.md", "## Must\n- Answer briefly.\n");
        TestHome.Git(seed, "push", "-q", "origin", "HEAD");

        var result = await _cli.RunAsync("init", "--context-remote", filled, "--raw-remote", empty);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Cloned the context repository", result.Stdout, StringComparison.Ordinal);
        Assert.Equal("## Must\n- Answer briefly.\n", File.ReadAllText(Path.Combine(_cli.Context, "persona.md")));
        Assert.Equal(empty, TestHome.Git(_cli.Raw, "remote", "get-url", "origin").Trim());
        Assert.True(File.Exists(Path.Combine(_cli.Context, ".gitattributes")));
    }

    [Fact]
    public async Task Check_reads_the_configured_context_offline_and_fails_on_problems()
    {
        await _cli.InitAsync();
        var clean = await _cli.RunAsync("check");
        var pagesDir = Path.Combine(_cli.Context, "pages");
        Directory.CreateDirectory(pagesDir);
        File.WriteAllText(Path.Combine(pagesDir, "notes.md"), "---\ntitle: Notes\nsummary: Summary\nupdated: 2026-11-01\n---\n\nSee [[missing-page]].\n");
        var broken = await _cli.RunAsync("check");
        var elsewhere = await _cli.RunAsync("check", "--context", _cli.Home.PathFor("nowhere"));
        File.AppendAllText(Path.Combine(Home, "config.yaml"), "language: zh\nbackup: { enabled: true }\n");
        var badConfig = await _cli.RunAsync("check");

        Assert.Equal(0, clean.ExitCode);
        Assert.Contains("no problems", clean.Stdout, StringComparison.Ordinal);
        Assert.Equal(1, broken.ExitCode);
        Assert.Contains("pages/notes.md: links to [[missing-page]]", broken.Stdout, StringComparison.Ordinal);
        Assert.Equal(1, elsewhere.ExitCode);
        Assert.Contains("the folder does not exist", elsewhere.Stdout, StringComparison.Ordinal);
        Assert.Contains("pages/notes.md: links to [[missing-page]]", badConfig.Stdout, StringComparison.Ordinal);
        Assert.Contains("language: Unknown key.", badConfig.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("no problems", badConfig.Stdout, StringComparison.Ordinal);
        Assert.Equal(1, badConfig.ExitCode);
    }

    [Fact]
    public async Task Check_reports_config_problem_totals_and_json_contract()
    {
        // Uninitialized home (missing config.yaml) fails to stderr with Error:.
        var uninitText = await _cli.RunAsync("check");
        Assert.Equal(1, uninitText.ExitCode);
        Assert.StartsWith("Error:", uninitText.Stderr, StringComparison.Ordinal);
        Assert.Empty(uninitText.Stdout);
        var uninitJson = await _cli.RunAsync("check", "--json");
        Assert.Equal(1, uninitJson.ExitCode);
        Assert.StartsWith("Error:", uninitJson.Stderr, StringComparison.Ordinal);
        Assert.Empty(uninitJson.Stdout);

        await _cli.InitAsync();
        var cleanJson = await _cli.RunAsync("check", "--json");
        Assert.Equal(0, cleanJson.ExitCode);
        Assert.Empty(cleanJson.Stderr);
        var cleanNode = JsonNode.Parse(cleanJson.Stdout)!;
        Assert.True(cleanNode["ok"]!.GetValue<bool>());
        Assert.Empty(cleanNode["configProblems"]!.AsArray());
        Assert.Empty(cleanNode["problems"]!.AsArray());

        // Regression: valid context/ + two unknown keys in config.yaml must report 2 problem(s) and never "no problems".
        var configPath = Path.Combine(Home, "config.yaml");
        var originalConfig = File.ReadAllText(configPath);
        File.WriteAllText(configPath, originalConfig + "\nlanguage: zh\nbackup:\n  enabled: true\n");
        var badConfigText = await _cli.RunAsync("check");
        Assert.Equal(1, badConfigText.ExitCode);
        Assert.Empty(badConfigText.Stderr);
        Assert.DoesNotContain("no problems", badConfigText.Stdout, StringComparison.Ordinal);
        Assert.Contains("2 problem(s).", badConfigText.Stdout, StringComparison.Ordinal);

        var badConfigJson = await _cli.RunAsync("check", "--json");
        Assert.Equal(1, badConfigJson.ExitCode);
        var badConfigNode = JsonNode.Parse(badConfigJson.Stdout)!;
        Assert.False(badConfigNode["ok"]!.GetValue<bool>());
        Assert.Equal(2, badConfigNode["configProblems"]!.AsArray().Count);
        Assert.Empty(badConfigNode["problems"]!.AsArray());

        // Explicit --context skips config.yaml validation.
        var explicitContext = await _cli.RunAsync("check", "--context", _cli.Context, "--json");
        Assert.Equal(0, explicitContext.ExitCode);
        var explicitNode = JsonNode.Parse(explicitContext.Stdout)!;
        Assert.True(explicitNode["ok"]!.GetValue<bool>());
        Assert.Empty(explicitNode["configProblems"]!.AsArray());

        // Broken YAML syntax records the parse error in configProblems and falls back to <TACIT_HOME>/context.
        File.WriteAllText(configPath, "server:\n  port: [unterminated\n");
        var brokenYaml = await _cli.RunAsync("check", "--json");
        Assert.Equal(1, brokenYaml.ExitCode);
        var brokenYamlNode = JsonNode.Parse(brokenYaml.Stdout)!;
        Assert.False(brokenYamlNode["ok"]!.GetValue<bool>());
        Assert.Single(brokenYamlNode["configProblems"]!.AsArray());
        Assert.Empty(brokenYamlNode["problems"]!.AsArray());

        // Restore valid config and introduce a context/ problem only.
        File.WriteAllText(configPath, originalConfig);
        var pagesDir = Path.Combine(_cli.Context, "pages");
        Directory.CreateDirectory(pagesDir);
        File.WriteAllText(Path.Combine(pagesDir, "notes.md"), "---\ntitle: Notes\nsummary: Summary\nupdated: 2026-11-01\n---\n\nSee [[missing-page]].\n");
        var contextOnly = await _cli.RunAsync("check", "--json");
        Assert.Equal(1, contextOnly.ExitCode);
        var contextOnlyNode = JsonNode.Parse(contextOnly.Stdout)!;
        Assert.False(contextOnlyNode["ok"]!.GetValue<bool>());
        Assert.Empty(contextOnlyNode["configProblems"]!.AsArray());
        Assert.Single(contextOnlyNode["problems"]!.AsArray());
    }

    [Fact]
    public async Task Init_refuses_a_folder_with_files_that_is_not_a_repository()
    {
        Directory.CreateDirectory(_cli.Context);
        File.WriteAllText(Path.Combine(_cli.Context, "notes.txt"), "mine");

        var result = await _cli.RunAsync("init");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("is not a git repository", result.Stderr, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(Home, "config.yaml")));
    }

    [Fact]
    public async Task Init_refuses_a_path_that_differs_from_the_config()
    {
        await _cli.RunAsync("init");

        var result = await _cli.RunAsync("init", "--context", _cli.Home.PathFor("elsewhere"));

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("context.path", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Serve_answers_until_cancelled()
    {
        await _cli.InitAsync();
        using var stop = new CancellationTokenSource();
        var serving = _cli.RunAsync(["serve"], cancellationToken: stop.Token);
        var status = await StatusAsync(_cli.Port);
        await stop.CancelAsync();
        var served = await serving;

        Assert.NotNull(status);
        Assert.Equal(0, served.ExitCode);
        Assert.Contains($"listening on http://127.0.0.1:{_cli.Port}/", served.Stdout, StringComparison.Ordinal);
        Assert.Contains("private networks only", served.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Serve_starts_right_after_init_without_models()
    {
        await _cli.RunAsync("init");
        File.WriteAllText(Path.Combine(Home, "config.yaml"), $"server:\n  port: {_cli.Port}\n");
        using var stop = new CancellationTokenSource();
        var serving = _cli.RunAsync(["serve"], cancellationToken: stop.Token);
        var status = await StatusAsync(_cli.Port);
        using var http = new HttpClient();
        using var search = await http.PostAsync($"http://127.0.0.1:{_cli.Port}/api/pages/search", Body("""{"query":"anything"}"""));
        await stop.CancelAsync();
        var served = await serving;

        Assert.Equal(0, served.ExitCode);
        Assert.Null(status!["embedding"]);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, search.StatusCode);
    }

    [Fact]
    public async Task A_restart_applies_the_saved_settings_in_the_same_process()
    {
        await _cli.InitAsync();
        using var stop = new CancellationTokenSource();
        var serving = _cli.RunAsync(["serve"], cancellationToken: stop.Token);
        await StatusAsync(_cli.Port);
        File.WriteAllText(Path.Combine(Home, "config.yaml"), _cli.Config.Replace("name: workstation", "name: workstation\n  description: Main box", StringComparison.Ordinal));
        var pending = await StatusAsync(_cli.Port);

        await RestartAsync(_cli.Port);
        var restarted = await StatusAsync(_cli.Port, status => !status["restartNeeded"]!.GetValue<bool>());
        await stop.CancelAsync();
        var served = await serving;

        Assert.True(pending!["restartNeeded"]!.GetValue<bool>());
        Assert.NotNull(restarted);
        Assert.Null(restarted["restartProblem"]);
        Assert.Equal(0, served.ExitCode);
    }

    [Fact]
    public async Task A_restart_whose_settings_do_not_start_keeps_the_running_ones()
    {
        await _cli.InitAsync();
        using var taken = new TcpListener(IPAddress.Loopback, 0);
        taken.Start();
        var takenPort = ((IPEndPoint)taken.LocalEndpoint).Port;
        using var stop = new CancellationTokenSource();
        var serving = _cli.RunAsync(["serve"], cancellationToken: stop.Token);
        await StatusAsync(_cli.Port);
        File.WriteAllText(Path.Combine(Home, "config.yaml"), _cli.Config.Replace($"port: {_cli.Port}", $"port: {takenPort}", StringComparison.Ordinal));

        await RestartAsync(_cli.Port);
        var kept = await StatusAsync(_cli.Port, status => status["restartProblem"] is not null);
        await stop.CancelAsync();
        var served = await serving;

        Assert.Contains($"Port {takenPort} is in use", kept!["restartProblem"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.True(kept["restartNeeded"]!.GetValue<bool>());
        Assert.Equal(0, served.ExitCode);
    }

    private static StringContent Body(string json) => new(json, System.Text.Encoding.UTF8, "application/json");

    private static async Task RestartAsync(int port)
    {
        using var http = new HttpClient();
        using var response = await http.PostAsync($"http://127.0.0.1:{port}/api/restart", Body("{}"));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
    }

    // Polls the status until the service answers and the condition holds; null after about fifteen seconds.
    private static async Task<JsonNode?> StatusAsync(int port, Func<JsonNode, bool>? until = null)
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(2) };
        http.DefaultRequestHeaders.ConnectionClose = true;
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(15))
        {
            try
            {
                var status = JsonNode.Parse(await http.GetStringAsync($"http://127.0.0.1:{port}/api/status"))!;
                if (until is null || until(status))
                    return status;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
            {
            }
            await Task.Delay(50);
        }
        return null;
    }

    [Fact]
    public async Task Restart_command_waits_for_generation_handles_noop_rollback_and_offline()
    {
        await _cli.InitAsync();

        // Offline service fails with Error: on stderr.
        var offline = await _cli.RunAsync("restart");
        Assert.Equal(1, offline.ExitCode);
        Assert.StartsWith("Error:", offline.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("--help", offline.Stderr, StringComparison.Ordinal);

        using var stop = new CancellationTokenSource();
        var serving = _cli.RunAsync(["serve"], cancellationToken: stop.Token);
        var initial = await StatusAsync(_cli.Port);
        Assert.Equal(0, initial!["generation"]!.GetValue<int>());

        // Valid config change: restart applies, generation increments, status reflects new description.
        var updatedConfig = _cli.Config.Replace("name: workstation", "name: workstation\n  description: Reloaded box", StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(Home, "config.yaml"), updatedConfig);
        var applied = await _cli.RunAsync("restart");
        Assert.Equal(0, applied.ExitCode);
        Assert.Empty(applied.Stderr);
        var afterApplied = await _cli.RunAsync("status", "--json");
        Assert.Equal(0, afterApplied.ExitCode);
        var afterAppliedNode = JsonNode.Parse(afterApplied.Stdout)!;
        Assert.Equal("Reloaded box", afterAppliedNode["description"]!.GetValue<string>());
        Assert.False(afterAppliedNode["restartNeeded"]!.GetValue<bool>());
        Assert.Equal(1, afterAppliedNode["generation"]!.GetValue<int>());

        // No-op restart: still waits for generation to increment and service is immediately reachable after.
        var noop = await _cli.RunAsync("restart", "--json");
        Assert.Equal(0, noop.ExitCode);
        var noopNode = JsonNode.Parse(noop.Stdout)!;
        Assert.True(noopNode["restarted"]!.GetValue<bool>());
        Assert.Null(noopNode["problem"]);
        var afterNoop = await _cli.RunAsync("status", "--json");
        Assert.Equal(0, afterNoop.ExitCode);
        Assert.Equal(2, JsonNode.Parse(afterNoop.Stdout)!["generation"]!.GetValue<int>());

        // Invalid config rollback: text mode prints Error: to stderr (exit 1); --json prints structured JSON to stdout (exit 1).
        File.WriteAllText(Path.Combine(Home, "config.yaml"), updatedConfig + "\nunknownKey: nope\n");
        var rolledBackText = await _cli.RunAsync("restart");
        Assert.Equal(1, rolledBackText.ExitCode);
        Assert.Empty(rolledBackText.Stdout);
        Assert.StartsWith("Error:", rolledBackText.Stderr, StringComparison.Ordinal);
        Assert.Contains("unknownKey", rolledBackText.Stderr, StringComparison.Ordinal);

        var rolledBackJson = await _cli.RunAsync("restart", "--json");
        Assert.Equal(1, rolledBackJson.ExitCode);
        Assert.Empty(rolledBackJson.Stderr);
        var rolledBackNode = JsonNode.Parse(rolledBackJson.Stdout)!;
        Assert.False(rolledBackNode["restarted"]!.GetValue<bool>());
        Assert.Contains("unknownKey", rolledBackNode["problem"]!.GetValue<string>(), StringComparison.Ordinal);

        await stop.CancelAsync();
        var served = await serving;
        Assert.Equal(0, served.ExitCode);
    }

    [Fact]
    public async Task Serve_on_a_port_in_use_leaves_the_index_alone()
    {
        await _cli.InitAsync();
        // As a running serve holds it: on all addresses, where a probe of loopback alone may still bind beside it.
        using var taken = new TcpListener(IPAddress.Any, _cli.Port);
        taken.Start();

        var refused = await _cli.RunAsync("serve");

        Assert.Equal(1, refused.ExitCode);
        Assert.StartsWith("Error:", refused.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("--help", refused.Stderr, StringComparison.Ordinal);
        Assert.Contains($"Port {_cli.Port} is in use", refused.Stderr, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(Home, "cache", "index.db")));
    }
}
