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
    public async Task Root_help_is_grouped_compact_and_free_of_framework_artifacts(params string[] args)
    {
        var result = await _cli.RunAsync(args);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Stderr);
        Assert.Contains($"TacitContext {ProductVersion.Current}", result.Stdout, StringComparison.Ordinal);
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

    [Theory]
    [InlineData("page")]
    [InlineData("page", "--", "-h")]
    [InlineData("ws")]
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
    [InlineData("guide", "unknown")]
    public async Task Unknown_commands_and_topics_exit_2_with_guidance_on_stderr(params string[] args)
    {
        var result = await _cli.RunAsync(args);

        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.Stdout);
        Assert.Contains("Error:", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Active_command_usage_errors_exit_2_without_initializing_home()
    {
        string[][] cases =
        [
            ["ws", "new", "my-app", "--summary", "   "],
            ["ws", "update", "", "--log", "hi"],
            ["ws", "list", "--status", "active"],
            ["ws", "new"],
            ["page", "show"],
            ["page", "search"],
            ["raw", "search"],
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
    public async Task Color_is_emitted_only_on_tty_and_suppressed_on_non_tty_or_no_color()
    {
        var commands = new string[][]
        {
            ["--help"],
            ["page", "search", "--help"],
            ["guide", "search"],
            ["guide", "write"],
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
