using System.Reflection;
using System.Text;
using ConsoleAppFramework;
using TacitContext.Core;

namespace TacitContext.Cli.Tests;

[Collection(CliCollection.Name)]
public sealed class HelpAndFormattingTests : IDisposable
{
    private readonly CliHarness _cli = new();

    public void Dispose()
    {
        _cli.Models.Dispose();
        _cli.Home.Dispose();
    }

    [Theory]
    [InlineData()]
    [InlineData("-h")]
    [InlineData("--help")]
    [InlineData("help")]
    public async Task Root_help_lists_all_commands_with_signatures_and_no_framework_artifacts(params string[] args)
    {
        var result = await _cli.RunAsync(args);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Stderr);
        Assert.Contains($"TacitContext {ProductVersion.Current}", result.Stdout, StringComparison.Ordinal);
        AssertNoFrameworkArtifacts(result.Stdout);
        Assert.DoesNotContain("\x1b[", result.Stdout, StringComparison.Ordinal);

        foreach (var command in CliHelp.Commands.Keys)
            Assert.Contains(command, result.Stdout, StringComparison.Ordinal);
        Assert.Contains("raw outline <id>", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("raw locate <id> <query>", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("docs how-to-use", result.Stdout, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("page")]
    [InlineData("ws")]
    [InlineData("raw")]
    [InlineData("service")]
    [InlineData("docs")]
    public async Task Group_help_lists_subcommand_usage_and_options_via_flag_or_help_command(string groupName)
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
            Assert.Contains($"tacit {groupName} {sub}", viaFlag.Stdout, StringComparison.Ordinal);
        if (groupName == "raw")
        {
            Assert.Contains("Shared filters", viaFlag.Stdout, StringComparison.Ordinal);
            Assert.Contains("--around <n>", viaFlag.Stdout, StringComparison.Ordinal);
            Assert.Contains("--sort <mode>", viaFlag.Stdout, StringComparison.Ordinal);
            var scanBlock = viaFlag.Stdout.Split("tacit raw scan", 2)[1].Split("tacit raw clear", 2)[0];
            var clearBlock = viaFlag.Stdout.Split("tacit raw clear", 2)[1];
            Assert.Contains("--client <name>", scanBlock, StringComparison.Ordinal);
            Assert.Contains("--client <name>", clearBlock, StringComparison.Ordinal);
        }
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
        var mixed = await _cli.RunAsync("PAGE", "LIST", "-h");
        var canonical = await _cli.RunAsync("page", "list", "--help");
        Assert.Equal(0, mixed.ExitCode);
        Assert.Equal(canonical.Stdout, mixed.Stdout);
    }

    [Theory]
    [InlineData("page")]
    [InlineData("page", "--", "-h")]
    [InlineData("ws")]
    [InlineData("raw")]
    [InlineData("service")]
    [InlineData("docs")]
    public async Task Group_missing_subcommand_exits_2_and_prints_concise_group_summary_to_stderr(params string[] args)
    {
        var result = await _cli.RunAsync(args);

        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("requires a subcommand", result.Stderr, StringComparison.Ordinal);
        Assert.Contains("Subcommands:", result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Shared filters", result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Usage:", result.Stderr, StringComparison.Ordinal);
        foreach (var sub in CliHelp.Groups[args[0]].Subcommands)
            Assert.Contains(sub, result.Stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("page", "list", "--ws", "my-app", "--all")]
    [InlineData("sync", "--repo", "bogus")]
    [InlineData("probe", "invalid")]
    [InlineData("-v", "extra")]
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
    [InlineData("nonsense")]
    [InlineData("page", "nonsense")]
    [InlineData("raw", "unknown")]
    [InlineData("docs", "unknown")]
    public async Task Unknown_commands_and_topics_exit_2_with_guidance_on_stderr(params string[] args)
    {
        var result = await _cli.RunAsync(args);

        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("Error:", result.Stderr, StringComparison.Ordinal);
        if (args[0] == "raw")
            Assert.DoesNotContain("Shared filters", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Docs_search_and_removed_guide_exit_2_with_concise_errors()
    {
        var docsSearch = await _cli.RunAsync("docs", "search");
        Assert.Equal(2, docsSearch.ExitCode);
        Assert.Empty(docsSearch.Stdout);
        Assert.Contains("tacit page list", docsSearch.Stderr, StringComparison.Ordinal);
        Assert.Contains("tacit raw search", docsSearch.Stderr, StringComparison.Ordinal);
        Assert.Contains("tacit docs how-to-search", docsSearch.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("# TacitContext — How to Search", docsSearch.Stderr, StringComparison.Ordinal);

        var docsSearchHelp = await _cli.RunAsync("docs", "search", "--help");
        Assert.Equal(2, docsSearchHelp.ExitCode);
        Assert.Empty(docsSearchHelp.Stdout);
        Assert.Contains("tacit page list", docsSearchHelp.Stderr, StringComparison.Ordinal);
        Assert.Contains("tacit docs how-to-search", docsSearchHelp.Stderr, StringComparison.Ordinal);

        var oldGuide = await _cli.RunAsync("guide", "search");
        Assert.Equal(2, oldGuide.ExitCode);
        Assert.Empty(oldGuide.Stdout);
        Assert.Contains("Unknown command 'guide'.", oldGuide.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Active_command_usage_errors_exit_2_without_initializing_home()
    {
        string[][] cases =
        [
            ["ws", "new", "my-app", "--summary", "hi"],
            ["ws", "update", "my-app", "--log", "hi"],
            ["ws", "list", "--status", "active"],
            ["ws", "show"],
            ["page", "show"],
            ["page", "search", "q"],
            ["page", "list", "--verbose"],
            ["page", "list", "--limit", "5"],
            ["page", "list", "--standalone"],
            ["page", "list", "--ws", "my-app", "--all"],
            ["raw", "search"],
            ["raw", "list", "--month", "2026-12"],
            ["raw", "show", "foo"],
            ["raw", "show", "abc12"],
            ["raw", "show", "raw:a1b2c3d4#L0-5"],
            ["raw", "show", "raw:a1b2c3d4#L10-5"],
            ["raw", "show", "raw:a1b2c3d4#bad"],
            ["raw", "show", "raw:a1b2c3d4#L1-5", "--tail", "5"],
            ["raw", "show", "raw:a1b2c3d4", "--tail", "0"],
            ["raw", "show", "raw:a1b2c3d4", "--around", "0"],
            ["raw", "show", "raw:a1b2c3d4", "--around", "1"],
            ["raw", "show", "raw:a1b2c3d4", "--from", "1"],
            ["raw", "show", "raw:a1b2c3d4", "--to", "10"],
            ["raw", "show", "raw:a1b2c3d4", "--limit", "10"],
            ["raw", "outline", "foo"],
            ["raw", "outline", "abc12"],
            ["raw", "outline", "raw:a1b2c3d4#L1-5"],
            ["raw", "locate", "foo", "q"],
            ["raw", "locate", "abc12", "q"],
            ["raw", "locate", "raw:a1b2c3d4#L1-5", "q"],
            ["raw", "clear", "foo"],
            ["raw", "clear", "foo", "--yes"],
            ["raw", "clear", "abc12", "--yes"],
            ["raw", "clear", "raw:a1b2c3d4#L1-5", "--yes"],
            ["persona"],
            ["persona", ""],
            ["persona", "", "--json"],
            ["persona", "   "],
            ["persona", "linux", "--all"],
        ];

        foreach (var args in cases)
        {
            var result = await _cli.RunAsync(args);
            Assert.Equal(2, result.ExitCode);
            Assert.NotEmpty(result.Stderr);
        }

        // Invalid id on raw clear fails before checking --yes so users are not prompted to add --yes for a malformed id.
        var badClearWithoutYes = await _cli.RunAsync("raw", "clear", "foo");
        Assert.Equal(2, badClearWithoutYes.ExitCode);
        Assert.Contains("is not a valid transcript id", badClearWithoutYes.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Pass --yes", badClearWithoutYes.Stderr, StringComparison.Ordinal);

        // Disallowed #L on outline, locate, and clear explicitly mention #L rejection.
        foreach (var hashArgs in new string[][]
        {
            ["raw", "outline", "raw:a1b2c3d4#L1-5"],
            ["raw", "locate", "raw:a1b2c3d4#L1-5", "q"],
            ["raw", "clear", "raw:a1b2c3d4#L1-5", "--yes"],
        })
        {
            var hashRes = await _cli.RunAsync(hashArgs);
            Assert.Equal(2, hashRes.ExitCode);
            Assert.Contains("#L", hashRes.Stderr, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Usage_errors_self_heal_with_compact_usage_or_root_help_while_runtime_errors_stay_concise()
    {
        foreach (var unknownArgs in new string[][] { ["nonsense"], ["--foo"] })
        {
            var unknownTop = await _cli.RunAsync(unknownArgs);
            Assert.Equal(2, unknownTop.ExitCode);
            Assert.Empty(unknownTop.Stdout);
            Assert.Contains("Error:", unknownTop.Stderr, StringComparison.Ordinal);
            Assert.Contains("Context:", unknownTop.Stderr, StringComparison.Ordinal);
            Assert.Contains("Docs & Help:", unknownTop.Stderr, StringComparison.Ordinal);
            Assert.Contains("docs how-to-use", unknownTop.Stderr, StringComparison.Ordinal);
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

        // Runtime errors (exit 1) stay concise and do not attach usage or options.
        var runtimeError = await _cli.RunAsync("status");
        Assert.Equal(1, runtimeError.ExitCode);
        Assert.Contains("Error:", runtimeError.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Usage:", runtimeError.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Options:", runtimeError.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Parameterless_commands_reject_extra_arguments_and_unknown_options_with_exit_2()
    {
        var docsSearchArg = await _cli.RunAsync("docs", "how-to-search", "query");
        Assert.Equal(2, docsSearchArg.ExitCode);
        Assert.Empty(docsSearchArg.Stdout);
        Assert.StartsWith("Error: 'tacit docs how-to-search' takes no arguments (unexpected 'query').", docsSearchArg.Stderr, StringComparison.Ordinal);
        Assert.Contains("tacit page list", docsSearchArg.Stderr, StringComparison.Ordinal);
        Assert.Contains("tacit raw search", docsSearchArg.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("# TacitContext — How to Search", docsSearchArg.Stderr, StringComparison.Ordinal);

        var docsUseFlag = await _cli.RunAsync("docs", "how-to-use", "--json");
        Assert.Equal(2, docsUseFlag.ExitCode);
        Assert.Empty(docsUseFlag.Stdout);
        Assert.StartsWith("Error: 'tacit docs how-to-use' takes no arguments (unexpected '--json').", docsUseFlag.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("# TacitContext — How to Use", docsUseFlag.Stderr, StringComparison.Ordinal);

        var docsSearchDoubleDash = await _cli.RunAsync("docs", "how-to-search", "--", "--help");
        Assert.Equal(2, docsSearchDoubleDash.ExitCode);
        Assert.Empty(docsSearchDoubleDash.Stdout);
        Assert.StartsWith("Error: 'tacit docs how-to-search' takes no arguments (unexpected '--').", docsSearchDoubleDash.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("# TacitContext — How to Search", docsSearchDoubleDash.Stderr, StringComparison.Ordinal);

        var docsWriteArgs = await _cli.RunAsync("docs", "how-to-write", "extra1", "extra2");
        Assert.Equal(2, docsWriteArgs.ExitCode);
        Assert.Empty(docsWriteArgs.Stdout);
        Assert.StartsWith("Error: 'tacit docs how-to-write' takes no arguments (unexpected 'extra1').", docsWriteArgs.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("# TacitContext — How to Write", docsWriteArgs.Stderr, StringComparison.Ordinal);

        foreach (var serveArgs in new string[][] { ["serve", "--port", "9999"], ["serve", "extra"] })
        {
            var serveRejected = await _cli.RunAsync(serveArgs);
            Assert.Equal(2, serveRejected.ExitCode);
            Assert.Empty(serveRejected.Stdout);
            Assert.Contains("Usage:", serveRejected.Stderr, StringComparison.Ordinal);
            Assert.Contains("tacit serve --help", serveRejected.Stderr, StringComparison.Ordinal);
        }

        // Normal help and zero-arg invocations keep exiting 0.
        foreach (var okArgs in new string[][]
        {
            ["docs", "how-to-use"],
            ["docs", "how-to-search"],
            ["docs", "how-to-write"],
            ["docs", "how-to-use", "--help"],
            ["docs", "how-to-search", "--help"],
            ["docs", "how-to-write", "-h"],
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
    public async Task Color_is_emitted_only_on_tty_and_suppressed_on_non_tty_or_no_color()
    {
        var commands = new string[][]
        {
            ["--help"],
            ["page", "list", "--help"],
            ["docs", "how-to-use"],
            ["docs", "how-to-search"],
            ["docs", "how-to-write"],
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

        // Root sections list every registered command (plus help) exactly once.
        var rootNames = CliHelp.RootSections
            .SelectMany(section => section.Entries.Select(entry =>
            {
                var tokens = entry.Signature.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                return tokens.Length >= 2 && CliHelp.Groups.ContainsKey(tokens[0])
                    ? $"{tokens[0]} {tokens[1]}"
                    : tokens[0];
            }))
            .ToList();
        Assert.Equal(rootNames.Count, rootNames.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(
            CliHelp.Commands.Keys.OrderBy(k => k, StringComparer.Ordinal),
            rootNames.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal(["<id>", "<query>"], CliHelp.Commands["raw locate"].Arguments.Select(a => a.Name));
        Assert.Equal(
            ["id", "query"],
            registered["raw locate"].GetParameters()
                .Where(p => p.GetCustomAttribute<ArgumentAttribute>() is not null)
                .Select(p => p.Name));
        Assert.DoesNotContain("--outline", CliHelp.Commands["raw show"].Options.Select(o => o.Name));
        Assert.DoesNotContain("--from", CliHelp.Commands["raw show"].Options.Select(o => o.Name));
        Assert.DoesNotContain("--to", CliHelp.Commands["raw show"].Options.Select(o => o.Name));
        Assert.DoesNotContain("--limit", CliHelp.Commands["raw show"].Options.Select(o => o.Name));
        Assert.DoesNotContain("--month", CliHelp.Commands["raw list"].Options.Select(o => o.Name));
        Assert.DoesNotContain("--session", CliHelp.Commands["raw find"].Options.Select(o => o.Name));
        var plainStyle = new TerminalStyle(color: false);
        Assert.DoesNotContain("--month", CliHelp.RenderRoot(plainStyle), StringComparison.Ordinal);
        Assert.DoesNotContain("--month", CliHelp.RenderGroup(CliHelp.Groups["raw"], plainStyle), StringComparison.Ordinal);
        Assert.DoesNotContain("--month", AgentGuide.BuildSearch("/tmp/context"), StringComparison.Ordinal);
        var showHelp = TacitContext.Core.Index.IndexText.CollapseWhitespace(CliHelp.RenderCommand(CliHelp.Commands["raw show"], plainStyle));
        Assert.Contains("does not lift the default 50-line window", showHelp, StringComparison.Ordinal);
        Assert.DoesNotContain("#L42 --full", showHelp, StringComparison.Ordinal);
        var clearHelp = TacitContext.Core.Index.IndexText.CollapseWhitespace(CliHelp.RenderCommand(CliHelp.Commands["raw clear"], plainStyle));
        Assert.Contains("raw:<hash8>", clearHelp, StringComparison.Ordinal);
        Assert.Contains("no #L range", clearHelp, StringComparison.Ordinal);
        Assert.Contains(CliHelp.Commands["raw find"].Notes!, n => n.Contains("tacit raw locate", StringComparison.Ordinal));
        Assert.Contains(CliHelp.Commands["raw show"].Notes!, n => n.Contains("tacit raw outline", StringComparison.Ordinal));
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
        foreach (var type in new[] { typeof(Commands), typeof(ContextCommands), typeof(ServiceCommands) })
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
