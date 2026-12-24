using System.Reflection;
using System.Text;
using ConsoleAppFramework;
using TacitContext.Core;

namespace TacitContext.Cli.Tests;

[Collection(CliCollection.Name)]
public sealed class HelpAndFormattingTests : IAsyncLifetime
{
    private readonly CliHarness _cli = new();

    public Task InitializeAsync() => _cli.InitAsync();

    public async Task DisposeAsync() => await _cli.DisposeAsync();

    [Theory]
    [InlineData()]
    [InlineData("-h")]
    [InlineData("--help")]
    [InlineData("help")]
    public async Task Root_help_is_grouped_compact_and_free_of_framework_artifacts(params string[] args)
    {
        var result = await _cli.RunAsync(args);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Stderr);
        Assert.Contains($"TacitContext {ProductVersion.Current}", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("Usage: tacit <command> [options]", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("Context:", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("Service & Setup:", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("restart", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("Help:", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("Global Options:", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("-h, --help", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("-v, --version", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("tacit guide search|write", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("tacit <command> --help", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("Exit codes:", result.Stdout, StringComparison.Ordinal);
        AssertNoFrameworkArtifacts(result.Stdout);
        Assert.DoesNotContain("\x1b[", result.Stdout, StringComparison.Ordinal);

        var lineCount = result.Stdout.TrimEnd().Split('\n').Length;
        Assert.True(lineCount <= 30, $"Root help has {lineCount} lines, expected at most 30.");

        var narrow = await _cli.RunAsync(args, width: 80);
        var narrowLines = narrow.Stdout.TrimEnd().Split('\n').Length;
        Assert.True(narrowLines <= 30, $"Root help at width 80 has {narrowLines} lines, expected at most 30.");
    }

    [Theory]
    [InlineData("page")]
    [InlineData("ws")]
    [InlineData("raw")]
    [InlineData("guide")]
    public async Task Group_help_lists_all_subcommands_via_flag_or_help_command(string groupName)
    {
        var viaFlag = await _cli.RunAsync(groupName, "--help");
        var viaHelp = await _cli.RunAsync("help", groupName);
        var group = CliHelp.Groups[groupName];

        Assert.Equal(0, viaFlag.ExitCode);
        Assert.Equal(0, viaHelp.ExitCode);
        Assert.Equal(viaFlag.Stdout, viaHelp.Stdout);
        Assert.Contains("Usage:", viaFlag.Stdout, StringComparison.Ordinal);
        Assert.Contains("Subcommands:", viaFlag.Stdout, StringComparison.Ordinal);
        foreach (var sub in group.Subcommands)
            Assert.Contains(sub, viaFlag.Stdout, StringComparison.Ordinal);
        AssertNoFrameworkArtifacts(viaFlag.Stdout);
    }

    [Fact]
    public async Task Every_registered_command_renders_clean_help_with_examples()
    {
        foreach (var (name, spec) in CliHelp.Commands)
        {
            var words = name.Split(' ');
            var viaFlag = await _cli.RunAsync([.. words, "--help"]);
            var viaHelp = await _cli.RunAsync(["help", .. words]);

            Assert.Equal(0, viaFlag.ExitCode);
            Assert.Equal(0, viaHelp.ExitCode);
            Assert.Equal(viaFlag.Stdout, viaHelp.Stdout);
            Assert.Contains("Usage:", viaFlag.Stdout, StringComparison.Ordinal);
            Assert.Contains("tacit ", viaFlag.Stdout, StringComparison.Ordinal);
            Assert.Contains("Examples:", viaFlag.Stdout, StringComparison.Ordinal);
            Assert.True(spec.Examples.Count > 0, $"Command '{name}' has no examples.");
            AssertNoFrameworkArtifacts(viaFlag.Stdout);
            Assert.DoesNotContain("\x1b[", viaFlag.Stdout, StringComparison.Ordinal);

            foreach (var option in spec.Options.Where(option => option.Required))
                Assert.Contains("(required)", viaFlag.Stdout, StringComparison.Ordinal);
        }

        // Case-insensitive lookup and short flag.
        var mixed = await _cli.RunAsync("PAGE", "SEARCH", "-h");
        var canonical = await _cli.RunAsync("page", "search", "--help");
        Assert.Equal(0, mixed.ExitCode);
        Assert.Equal(canonical.Stdout, mixed.Stdout);
    }

    [Fact]
    public async Task Help_flag_text_inside_option_value_is_written_not_intercepted()
    {
        await _cli.StartServiceAsync();

        var result = await _cli.RunAsync("ws", "new", "dash-h", "--summary", "Flag test", "--state", "Run tacit -h or --help.");

        Assert.Equal(0, result.ExitCode);
        var ws = await _cli.RunAsync("ws", "show", "dash-h");
        Assert.Contains("Run tacit -h or --help.", ws.Stdout, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("page")]
    [InlineData("page", "--json")]
    [InlineData("page", "--")]
    [InlineData("page", "--", "-h")]
    [InlineData("ws")]
    [InlineData("ws", "--status", "active")]
    [InlineData("raw")]
    [InlineData("guide")]
    public async Task Group_missing_subcommand_exits_2_and_prints_group_subcommands_to_stderr(params string[] args)
    {
        var result = await _cli.RunAsync(args);

        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("requires a subcommand", result.Stderr, StringComparison.Ordinal);
        Assert.Contains("Subcommands:", result.Stderr, StringComparison.Ordinal);
        foreach (var sub in CliHelp.Groups[args[0]].Subcommands)
            Assert.Contains(sub, result.Stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ws", "new", "my-app")]
    [InlineData("ws", "update", "my-app")]
    [InlineData("sync", "--repo", "bogus")]
    [InlineData("sync", "--repo", "0")]
    [InlineData("probe", "invalid")]
    [InlineData("probe", "0")]
    [InlineData("-v", "extra")]
    [InlineData("-v", "--help")]
    [InlineData("--version", "extra")]
    [InlineData("--version", "-h")]
    public async Task Usage_exceptions_print_consistent_error_and_help_hint(params string[] args)
    {
        var result = await _cli.RunAsync(args);

        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("Error:", result.Stderr, StringComparison.Ordinal);
        Assert.Contains("--help", result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Unknown command", result.Stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("help", "unknown")]
    [InlineData("nonsense")]
    [InlineData("nonsense", "--help")]
    [InlineData("page", "nonsense")]
    [InlineData("page", "nonsense", "--help")]
    [InlineData("guide", "unknown")]
    public async Task Unknown_commands_and_topics_exit_2_with_guidance_on_stderr(params string[] args)
    {
        var result = await _cli.RunAsync(args);

        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("Error:", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Usage_errors_self_heal_with_compact_usage_or_root_help_while_runtime_errors_stay_concise()
    {
        foreach (var unknownArgs in new string[][] { ["search", "foo"], ["--foo"], ["-x"], ["--"] })
        {
            var unknownTop = await _cli.RunAsync(unknownArgs);
            Assert.Equal(2, unknownTop.ExitCode);
            Assert.Empty(unknownTop.Stdout);
            Assert.Contains("Error:", unknownTop.Stderr, StringComparison.Ordinal);
            Assert.Contains("Context:", unknownTop.Stderr, StringComparison.Ordinal);
            Assert.Contains("Help:", unknownTop.Stderr, StringComparison.Ordinal);
            Assert.Contains("guide", unknownTop.Stderr, StringComparison.Ordinal);
            Assert.DoesNotContain("Run 'tacit --help' for details.", unknownTop.Stderr, StringComparison.Ordinal);
        }

        var missingArgs = await _cli.RunAsync("raw", "find");
        Assert.Equal(2, missingArgs.ExitCode);
        Assert.Empty(missingArgs.Stdout);
        Assert.Contains("Error:", missingArgs.Stderr, StringComparison.Ordinal);
        Assert.Contains("Usage:", missingArgs.Stderr, StringComparison.Ordinal);
        Assert.Contains("Arguments:", missingArgs.Stderr, StringComparison.Ordinal);
        Assert.Contains("Options:", missingArgs.Stderr, StringComparison.Ordinal);
        foreach (var opt in new[] { "--cwd", "--since", "--any", "--sort" })
            Assert.Contains(opt, missingArgs.Stderr, StringComparison.Ordinal);
        Assert.Contains("tacit raw find --help", missingArgs.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Examples:", missingArgs.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Notes:", missingArgs.Stderr, StringComparison.Ordinal);

        var badFlag = await _cli.RunAsync("raw", "search", "q", "--host", "dev");
        Assert.Equal(2, badFlag.ExitCode);
        Assert.Empty(badFlag.Stdout);
        Assert.Contains("Error:", badFlag.Stderr, StringComparison.Ordinal);
        Assert.Contains("Usage:", badFlag.Stderr, StringComparison.Ordinal);
        Assert.Contains("Options:", badFlag.Stderr, StringComparison.Ordinal);
        foreach (var opt in new[] { "--machine", "--cwd", "--since" })
            Assert.Contains(opt, badFlag.Stderr, StringComparison.Ordinal);
        Assert.Contains("tacit raw search --help", badFlag.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Examples:", badFlag.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Notes:", badFlag.Stderr, StringComparison.Ordinal);

        var wsNewMissing = await _cli.RunAsync("ws", "new", "my-app");
        Assert.Equal(2, wsNewMissing.ExitCode);
        Assert.Empty(wsNewMissing.Stdout);
        Assert.Contains("Error:", wsNewMissing.Stderr, StringComparison.Ordinal);
        Assert.Contains("Usage:", wsNewMissing.Stderr, StringComparison.Ordinal);
        Assert.Contains("Options:", wsNewMissing.Stderr, StringComparison.Ordinal);
        Assert.Contains("--summary", wsNewMissing.Stderr, StringComparison.Ordinal);
        Assert.Contains("tacit ws new --help", wsNewMissing.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Examples:", wsNewMissing.Stderr, StringComparison.Ordinal);

        var wsUpdateEmpty = await _cli.RunAsync("ws", "update", "my-app");
        Assert.Equal(2, wsUpdateEmpty.ExitCode);
        Assert.Empty(wsUpdateEmpty.Stdout);
        Assert.Contains("Error:", wsUpdateEmpty.Stderr, StringComparison.Ordinal);
        Assert.Contains("Usage:", wsUpdateEmpty.Stderr, StringComparison.Ordinal);
        Assert.Contains("Options:", wsUpdateEmpty.Stderr, StringComparison.Ordinal);
        Assert.Contains("--log", wsUpdateEmpty.Stderr, StringComparison.Ordinal);
        Assert.Contains("--state", wsUpdateEmpty.Stderr, StringComparison.Ordinal);
        Assert.Contains("tacit ws update --help", wsUpdateEmpty.Stderr, StringComparison.Ordinal);

        // Runtime/business errors (exit 1) stay concise and do not attach usage or options.
        var serviceDown = await _cli.RunAsync("status");
        Assert.Equal(1, serviceDown.ExitCode);
        Assert.Contains("Error:", serviceDown.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Usage:", serviceDown.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Options:", serviceDown.Stderr, StringComparison.Ordinal);

        await _cli.StartServiceAsync();
        var missingPage = await _cli.RunAsync("page", "show", "nonexistent");
        Assert.Equal(1, missingPage.ExitCode);
        Assert.Contains("Error:", missingPage.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Usage:", missingPage.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Options:", missingPage.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Parameterless_commands_reject_extra_arguments_and_unknown_options_with_exit_2()
    {
        var guideSearchArg = await _cli.RunAsync("guide", "search", "query");
        Assert.Equal(2, guideSearchArg.ExitCode);
        Assert.Empty(guideSearchArg.Stdout);
        Assert.StartsWith("Error: 'tacit guide search' takes no arguments (unexpected 'query').", guideSearchArg.Stderr, StringComparison.Ordinal);
        Assert.Contains("# TacitContext — Search Reference", guideSearchArg.Stderr, StringComparison.Ordinal);

        var guideSearchFlag = await _cli.RunAsync("guide", "search", "--json");
        Assert.Equal(2, guideSearchFlag.ExitCode);
        Assert.Empty(guideSearchFlag.Stdout);
        Assert.StartsWith("Error: 'tacit guide search' takes no arguments (unexpected '--json').", guideSearchFlag.Stderr, StringComparison.Ordinal);
        Assert.Contains("# TacitContext — Search Reference", guideSearchFlag.Stderr, StringComparison.Ordinal);

        var guideSearchDoubleDash = await _cli.RunAsync("guide", "search", "--", "--help");
        Assert.Equal(2, guideSearchDoubleDash.ExitCode);
        Assert.Empty(guideSearchDoubleDash.Stdout);
        Assert.StartsWith("Error: 'tacit guide search' takes no arguments (unexpected '--').", guideSearchDoubleDash.Stderr, StringComparison.Ordinal);
        Assert.Contains("# TacitContext — Search Reference", guideSearchDoubleDash.Stderr, StringComparison.Ordinal);

        var guideWriteArgs = await _cli.RunAsync("guide", "write", "extra1", "extra2");
        Assert.Equal(2, guideWriteArgs.ExitCode);
        Assert.Empty(guideWriteArgs.Stdout);
        Assert.StartsWith("Error: 'tacit guide write' takes no arguments (unexpected 'extra1').", guideWriteArgs.Stderr, StringComparison.Ordinal);
        Assert.Contains("# TacitContext — Write Reference", guideWriteArgs.Stderr, StringComparison.Ordinal);

        foreach (var serveArgs in new string[][] { ["serve", "--port", "9999"], ["serve", "extra"] })
        {
            var serveRejected = await _cli.RunAsync(serveArgs);
            Assert.Equal(2, serveRejected.ExitCode);
            Assert.Empty(serveRejected.Stdout);
            Assert.StartsWith($"Error: 'tacit serve' takes no arguments (unexpected '{serveArgs[1]}').", serveRejected.Stderr, StringComparison.Ordinal);
            Assert.Contains("Usage:", serveRejected.Stderr, StringComparison.Ordinal);
            Assert.Contains("tacit serve --help", serveRejected.Stderr, StringComparison.Ordinal);
        }

        // Normal help and zero-arg invocations keep exiting 0.
        foreach (var okArgs in new string[][]
        {
            ["guide", "search"],
            ["guide", "write"],
            ["guide", "search", "--help"],
            ["guide", "write", "-h"],
            ["serve", "--help"],
        })
        {
            var ok = await _cli.RunAsync(okArgs);
            Assert.Equal(0, ok.ExitCode);
            Assert.Empty(ok.Stderr);
            Assert.NotEmpty(ok.Stdout);
        }
    }

    [Fact]
    public async Task Guide_search_and_write_are_focused_accurate_and_plain_when_not_a_tty()
    {
        var searchPlain = await _cli.RunAsync("guide", "search");
        var searchColored = await _cli.RunAsync(["guide", "search"], outColor: true);
        var writePlain = await _cli.RunAsync("guide", "write");
        var writeColored = await _cli.RunAsync(["guide", "write"], outColor: true);

        Assert.Equal(0, searchPlain.ExitCode);
        Assert.Equal(0, writePlain.ExitCode);
        Assert.DoesNotContain("\x1b[", searchPlain.Stdout, StringComparison.Ordinal);
        Assert.Contains("\x1b[", searchColored.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("\x1b[", writePlain.Stdout, StringComparison.Ordinal);
        Assert.Contains("\x1b[", writeColored.Stdout, StringComparison.Ordinal);

        foreach (var token in new[]
        {
            "Context directory:",
            "tacit page list",
            "one-line summaries",
            "tacit page search",
            "tacit page show",
            "tacit ws list",
            "tacit ws show",
            "tacit raw find",
            "zero-model",
            "folded tool",
            "--tools",
            "tacit raw search",
            "decision model",
            "`AND`/`OR`/`NOT`",
            "tacit raw list",
            "tacit raw show",
            "--cwd",
            "--since",
            "--until",
            "--machine",
            "--client",
        })
            Assert.Contains(token, searchPlain.Stdout, StringComparison.Ordinal);

        foreach (var excluded in new[] { "ws update", "ws new", "frontmatter", "persona.md", "raw clear", "reindex", "--fast", "tacit search" })
            Assert.DoesNotContain(excluded, searchPlain.Stdout, StringComparison.Ordinal);

        // raw search precedes raw find in both the Transcripts list and Examples.
        var transcriptsPos = searchPlain.Stdout.IndexOf("## Transcripts", StringComparison.Ordinal);
        var examplesPos = searchPlain.Stdout.IndexOf("Examples:", StringComparison.Ordinal);
        Assert.True(transcriptsPos >= 0 && examplesPos > transcriptsPos);
        var listSearchPos = searchPlain.Stdout.IndexOf("tacit raw search", transcriptsPos, StringComparison.Ordinal);
        var listFindPos = searchPlain.Stdout.IndexOf("tacit raw find", transcriptsPos, StringComparison.Ordinal);
        Assert.True(listSearchPos > transcriptsPos && listSearchPos < listFindPos && listFindPos < examplesPos);
        var exSearchPos = searchPlain.Stdout.IndexOf("tacit raw search", examplesPos, StringComparison.Ordinal);
        var exFindPos = searchPlain.Stdout.IndexOf("tacit raw find", examplesPos, StringComparison.Ordinal);
        Assert.True(exSearchPos > examplesPos && exSearchPos < exFindPos);

        foreach (var token in new[]
        {
            "Context directory:",
            "tacit ws new",
            "tacit ws update",
            "replace their entire section",
            "latest 4 kept",
            "--confirm-no-secret",
            "only two keys",
            "tacit page list --verbose",
            "tacit page search",
            "only these three single-line YAML frontmatter keys",
            "updated: YYYY-MM-DD",
            "[[slug]]",
            "persona.md",
            "top-level `- ` bullet",
            "no spaces inside braces",
            "{expr}",
            "tacit check",
            "Read-only diagnostics",
            "State-changing admin commands",
            "raw clear",
        })
            Assert.Contains(token, writePlain.Stdout, StringComparison.Ordinal);

        foreach (var legacy in new[] { "--fast", "tacit search", "tacit page supersede", "--file", "--body", "tacit rules", "tacit review", "candidates.md", "tacit ws set", "tacit ws log", "tacit ws status" })
            Assert.DoesNotContain(legacy, writePlain.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Color_is_emitted_only_on_tty_and_suppressed_on_non_tty_or_no_color()
    {
        await _cli.StartServiceAsync();

        var commands = new string[][]
        {
            ["--help"],
            ["page", "search", "--help"],
            ["guide", "search"],
            ["guide", "write"],
            ["status"],
            ["probe"],
        };

        foreach (var args in commands)
        {
            var plain = await _cli.RunAsync(args, outColor: false);
            var tty = await _cli.RunAsync(args, outColor: true);

            Assert.Equal(0, plain.ExitCode);
            Assert.Equal(0, tty.ExitCode);
            Assert.DoesNotContain("\x1b[", plain.Stdout, StringComparison.Ordinal);
            Assert.Contains("\x1b[", tty.Stdout, StringComparison.Ordinal);
        }

        // NO_COLOR disables styling even when stdout is a terminal.
        var previousNoColor = Environment.GetEnvironmentVariable("NO_COLOR");
        try
        {
            Environment.SetEnvironmentVariable("NO_COLOR", "1");
            Assert.False(TerminalStyle.AllowsColor(isTerminal: true));
            Environment.SetEnvironmentVariable("NO_COLOR", null);
            Assert.False(TerminalStyle.AllowsColor(isTerminal: false));
        }
        finally
        {
            Environment.SetEnvironmentVariable("NO_COLOR", previousNoColor);
        }
    }

    [Theory]
    [InlineData("-v")]
    [InlineData("--version")]
    public async Task Version_prints_single_plain_version_line(string flag)
    {
        var plain = await _cli.RunAsync([flag], outColor: false);
        var tty = await _cli.RunAsync([flag], outColor: true);

        Assert.Equal(0, plain.ExitCode);
        Assert.Empty(plain.Stderr);
        Assert.Equal(ProductVersion.Current, plain.Stdout.Trim());
        Assert.DoesNotContain('\n', plain.Stdout.Trim());
        Assert.DoesNotContain("\x1b[", plain.Stdout, StringComparison.Ordinal);
        Assert.Equal(plain.Stdout, tty.Stdout);
    }

    [Fact]
    public async Task Probe_check_and_search_help_match_contract()
    {
        var probe = await _cli.RunAsync("probe", "--help");
        Assert.Equal(0, probe.ExitCode);
        Assert.DoesNotContain("Subcommands:", probe.Stdout, StringComparison.Ordinal);
        Assert.Contains("[role]", probe.Stdout, StringComparison.Ordinal);
        Assert.Contains("Print machine-readable JSON", probe.Stdout, StringComparison.Ordinal);

        var check = await _cli.RunAsync("check", "--help");
        Assert.Equal(0, check.ExitCode);
        Assert.DoesNotContain("v2 formats", check.Stdout, StringComparison.Ordinal);
        Assert.Contains("Print machine-readable JSON", check.Stdout, StringComparison.Ordinal);

        var pageList = await _cli.RunAsync("page", "list", "--help");
        Assert.Equal(0, pageList.ExitCode);
        Assert.Contains("--verbose", pageList.Stdout, StringComparison.Ordinal);

        var pageShow = await _cli.RunAsync("page", "show", "--help");
        Assert.Equal(0, pageShow.ExitCode);
        Assert.Contains("tacit page show <slug>", pageShow.Stdout, StringComparison.Ordinal);
        Assert.Contains("Page slug or pages/<slug>.md path", pageShow.Stdout, StringComparison.Ordinal);

        var pageSearch = await _cli.RunAsync("page", "search", "--help");
        Assert.Equal(0, pageSearch.ExitCode);
        Assert.Contains("Notes:", pageSearch.Stdout, StringComparison.Ordinal);
        Assert.Contains("Boolean operators", pageSearch.Stdout, StringComparison.Ordinal);

        var rawSearch = await _cli.RunAsync("raw", "search", "--help");
        Assert.Equal(0, rawSearch.ExitCode);
        Assert.Contains("Notes:", rawSearch.Stdout, StringComparison.Ordinal);
        Assert.Contains("--since", rawSearch.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("--fast", rawSearch.Stdout, StringComparison.Ordinal);
        Assert.Contains("tacit raw find", rawSearch.Stdout, StringComparison.Ordinal);

        var rawFind = await _cli.RunAsync("raw", "find", "--help");
        Assert.Equal(0, rawFind.ExitCode);
        Assert.Contains("Notes:", rawFind.Stdout, StringComparison.Ordinal);
        Assert.Contains("--any", rawFind.Stdout, StringComparison.Ordinal);
        Assert.Contains("--sort", rawFind.Stdout, StringComparison.Ordinal);
        Assert.Contains("--tools", rawFind.Stdout, StringComparison.Ordinal);

        var rawGroup = await _cli.RunAsync("raw", "--help");
        Assert.Equal(0, rawGroup.ExitCode);
        Assert.Contains("find", rawGroup.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Help_catalog_matches_registered_commands_arguments_and_options()
    {
        var registered = RegisteredCommands();
        var catalog = CliHelp.Commands.Keys.Where(name => name != "help").ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Equal(registered.Keys.OrderBy(k => k, StringComparer.Ordinal), catalog.OrderBy(k => k, StringComparer.Ordinal));

        foreach (var (name, method) in registered)
        {
            var help = CliHelp.Commands[name];
            var parameters = method.GetParameters()
                .Where(p => p.ParameterType != typeof(CancellationToken) && p.ParameterType != typeof(ConsoleAppContext))
                .ToList();
            var args = parameters.Where(p => p.GetCustomAttribute<ArgumentAttribute>() is not null).ToList();
            var options = parameters.Where(p => p.GetCustomAttribute<ArgumentAttribute>() is null).ToList();

            Assert.Equal(args.Count, help.Arguments.Count);

            var expectedOptions = options
                .Select(p => ("--" + ToKebabCase(p.Name!), p.ParameterType == typeof(bool)))
                .OrderBy(pair => pair.Item1, StringComparer.Ordinal)
                .ToList();
            var actualOptions = help.Options
                .Select(o => (o.Name, o.IsFlag))
                .OrderBy(pair => pair.Name, StringComparer.Ordinal)
                .ToList();

            Assert.Equal(expectedOptions, actualOptions);
        }

        // Every two-word command belongs to a group, and every group subcommand exists.
        foreach (var name in catalog.Where(k => k.Contains(' ')))
        {
            var parts = name.Split(' ', 2);
            Assert.True(CliHelp.Groups.TryGetValue(parts[0], out var group), $"Missing group '{parts[0]}' for '{name}'.");
            Assert.Contains(parts[1], group.Subcommands);
        }
        foreach (var group in CliHelp.Groups.Values)
        {
            foreach (var sub in group.Subcommands)
                Assert.True(CliHelp.Commands.ContainsKey($"{group.Name} {sub}"), $"Group '{group.Name}' references missing command '{sub}'.");
        }

        // Root sections list every top-level entry exactly once.
        var rootNames = CliHelp.RootSections.SelectMany(section => section.Entries.Select(entry => entry.Name)).ToList();
        Assert.Equal(rootNames.Count, rootNames.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(
            CliHelp.Words.Keys.OrderBy(k => k, StringComparer.Ordinal),
            rootNames.OrderBy(k => k, StringComparer.Ordinal));
    }

    private static void AssertNoFrameworkArtifacts(string output)
    {
        Assert.DoesNotContain("[0]", output, StringComparison.Ordinal);
        Assert.DoesNotContain("<string>", output, StringComparison.Ordinal);
        Assert.DoesNotContain("string?", output, StringComparison.Ordinal);
        Assert.DoesNotContain("[Default: null]", output, StringComparison.Ordinal);
    }

    private static Dictionary<string, MethodInfo> RegisteredCommands()
    {
        var result = new Dictionary<string, MethodInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var type in new[] { typeof(Commands), typeof(ContextCommands) })
        {
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                var commandAttr = method.CustomAttributes.FirstOrDefault(attr => attr.AttributeType == typeof(CommandAttribute));
                if (commandAttr?.ConstructorArguments is [{ Value: string { Length: > 0 } name }])
                    result[name] = method;
            }
        }
        return result;
    }

    private static string ToKebabCase(string camel)
    {
        var sb = new StringBuilder(camel.Length + 4);
        for (var i = 0; i < camel.Length; i++)
        {
            var ch = camel[i];
            if (char.IsUpper(ch) && i > 0)
                sb.Append('-');
            sb.Append(char.ToLowerInvariant(ch));
        }
        return sb.ToString();
    }
}
