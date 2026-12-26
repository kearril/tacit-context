using ConsoleAppFramework;
using Microsoft.Extensions.DependencyInjection;
using TacitContext.Cli.Service;
using TacitContext.Core;

namespace TacitContext.Cli;

/// <summary>
/// The process's output streams and terminal capabilities. <see cref="OutInteractive"/> and <see cref="ErrorInteractive"/>
/// default to <see cref="OutColor"/> / <see cref="ErrorColor"/> when omitted so tests can opt into TTY formatting cleanly.
/// </summary>
internal sealed record CliConsole(
    TextWriter Out,
    TextWriter Error,
    bool OutColor = false,
    bool ErrorColor = false,
    int Width = TerminalStyle.DefaultWidth,
    bool? OutInteractive = null,
    bool? ErrorInteractive = null,
    bool Unicode = true)
{
    public bool IsOutInteractive => OutInteractive ?? OutColor;

    public bool IsErrorInteractive => ErrorInteractive ?? ErrorColor;

    public TerminalStyle OutStyle => new(OutColor, Width, IsOutInteractive, Unicode);

    public TerminalStyle ErrorStyle => new(ErrorColor, Width, IsErrorInteractive, Unicode);
}

internal static class CommandLine
{
    public static Task<int> RunAsync(string[] args, TacitOptions options, CliConsole console, CancellationToken cancellationToken = default) =>
        RunAsync(args, options, console, new RealServiceSystem(), cancellationToken);

    internal static async Task<int> RunAsync(
        string[] args, TacitOptions options, CliConsole console, IServiceSystem serviceSystem, CancellationToken cancellationToken = default)
    {
        if (args.Length == 0)
        {
            console.Out.Write(CliHelp.RenderRoot(console.OutStyle));
            return 0;
        }

        if (args is ["-v"] or ["--version"])
        {
            console.Out.WriteLine(ProductVersion.Current);
            return 0;
        }
        if (args[0] is "-v" or "--version")
        {
            WriteError(console.Error, console.ErrorStyle, $"'{args[0]}' takes no additional arguments.", "Run 'tacit --help' for details.");
            return 2;
        }

        args = WithCanonicalWords(args);
        if (TryHandleHelp(args, console, out var helpExit))
            return helpExit;
        if (TryHandleUsageError(args, console, out var usageExit))
            return usageExit;

        // The framework reports through the exit code property; keep the caller's value and restore it afterwards.
        var previous = Environment.ExitCode;
        Environment.ExitCode = 0;
        try
        {
            ConsoleApp.Log = line => console.Out.WriteLine(line);
            ConsoleApp.LogError = line => console.Error.WriteLine(line);

            var app = ConsoleApp.Create()
                .ConfigureServices(services =>
                {
                    services.AddSingleton(new CommandRunner(options, console));
                    services.AddSingleton(serviceSystem);
                });
            app.UseFilter<UsageFilter>();
            app.Add<Commands>();
            app.Add<ContextCommands>();
            app.Add<ServiceCommands>();
            await app.RunAsync(args, cancellationToken);
            return Environment.ExitCode;
        }
        finally
        {
            Environment.ExitCode = previous;
        }
    }

    private static bool TryHandleHelp(string[] args, CliConsole console, out int exitCode)
    {
        exitCode = 0;
        var outStyle = console.OutStyle;
        var errStyle = console.ErrorStyle;

        if (args[0] == "help")
        {
            if (args.Length == 1)
            {
                console.Out.Write(CliHelp.RenderRoot(outStyle));
                return true;
            }
            if (args.Any(IsHelpFlag) || (args.Length == 2 && string.Equals(args[1], "help", StringComparison.OrdinalIgnoreCase)))
            {
                console.Out.Write(CliHelp.RenderCommand(CliHelp.Commands["help"], outStyle));
                return true;
            }
            var topic = WithCanonicalWords(args[1..]);
            if (topic.Length == 1 && CliHelp.Groups.TryGetValue(topic[0], out var group))
            {
                console.Out.Write(CliHelp.RenderGroup(group, outStyle));
                return true;
            }
            var joined = string.Join(' ', topic);
            if (CliHelp.Commands.TryGetValue(joined, out var command))
            {
                console.Out.Write(CliHelp.RenderCommand(command, outStyle));
                return true;
            }

            WriteError(console.Error, errStyle, $"Unknown help topic '{string.Join(' ', args[1..])}'.", "Run 'tacit --help' to list commands.");
            exitCode = 2;
            return true;
        }

        var (key, wordCount) = MatchCommand(args);
        if (!HasHelpFlag(args, wordCount))
            return false;

        if (key is null)
        {
            // e.g. `tacit --help` or `tacit -h`, vs `tacit nonsense --help`.
            if (IsHelpFlag(args[0]))
            {
                console.Out.Write(CliHelp.RenderRoot(outStyle));
                return true;
            }
            WriteRootError(console.Error, errStyle, UnknownTopLevel(args[0]));
            exitCode = 2;
            return true;
        }

        if (wordCount == 1 && CliHelp.Groups.TryGetValue(key, out var matchedGroup))
        {
            if (args.Length >= 2 && !args[1].StartsWith('-'))
            {
                WriteUnknownSubcommandError(console.Error, errStyle, matchedGroup, args[1]);
                exitCode = 2;
                return true;
            }
            console.Out.Write(CliHelp.RenderGroup(matchedGroup, outStyle));
            return true;
        }
        if (CliHelp.Commands.TryGetValue(key, out var matchedCommand))
        {
            console.Out.Write(CliHelp.RenderCommand(matchedCommand, outStyle));
            return true;
        }
        return false;
    }

    private static bool TryHandleUsageError(string[] args, CliConsole console, out int exitCode)
    {
        exitCode = 0;
        var errStyle = console.ErrorStyle;

        if (!CliHelp.Words.ContainsKey(args[0]))
        {
            WriteRootError(console.Error, errStyle, UnknownTopLevel(args[0]));
            exitCode = 2;
            return true;
        }

        if (CliHelp.Groups.TryGetValue(args[0], out var group))
        {
            if (args.Length == 1 || args[1].StartsWith('-'))
            {
                WriteGroupError(console.Error, errStyle, $"'tacit {group.Name}' requires a subcommand.", group);
                exitCode = 2;
                return true;
            }
            if (!group.Subcommands.Contains(args[1], StringComparer.OrdinalIgnoreCase))
            {
                WriteUnknownSubcommandError(console.Error, errStyle, group, args[1]);
                exitCode = 2;
                return true;
            }
        }

        var (key, wordCount) = MatchCommand(args);
        if (key is not null && CliHelp.Commands.TryGetValue(key, out var command))
        {
            // ConsoleAppFramework skips argument validation for parameterless commands; guard them here.
            if (command.Arguments.Count == 0 && command.Options.Count == 0 && args.Length > wordCount)
            {
                var message = $"'tacit {command.Name}' takes no arguments (unexpected '{args[wordCount]}').";
                if (string.Equals(command.Name, "docs how-to-search", StringComparison.OrdinalIgnoreCase))
                    WriteError(console.Error, errStyle, message, "To search context, run 'tacit page search \"<query>\"' or 'tacit raw search \"<query>\"'.");
                else
                    WriteUsageError(console.Error, errStyle, message, command.Name);
                exitCode = 2;
                return true;
            }

            if (command.RequiresArguments && args.Length == wordCount)
            {
                WriteUsageError(console.Error, errStyle, $"'tacit {command.Name}' requires arguments.", command.Name);
                exitCode = 2;
                return true;
            }
        }

        return false;
    }

    private static void WriteUnknownSubcommandError(TextWriter error, TerminalStyle style, HelpGroup group, string subcommand)
    {
        if (string.Equals(group.Name, "docs", StringComparison.OrdinalIgnoreCase)
            && string.Equals(subcommand, "search", StringComparison.OrdinalIgnoreCase))
        {
            WriteDocsSearchError(error, style, group);
            return;
        }
        WriteGroupError(error, style, $"Unknown subcommand '{subcommand}' for 'tacit {group.Name}'.", group);
    }

    private static void WriteDocsSearchError(TextWriter error, TerminalStyle style, HelpGroup group)
    {
        error.WriteLine($"{style.ErrorPrefix} Unknown subcommand 'search' for 'tacit docs'.");
        error.WriteLine(style.Dim("To search context, run 'tacit page search \"<query>\"' or 'tacit raw search \"<query>\"'; run 'tacit docs how-to-search' for the search guide."));
        error.WriteLine();
        error.Write(CliHelp.RenderGroupSummary(group, style));
    }

    private static string UnknownTopLevel(string arg) =>
        arg.StartsWith('-') ? $"Unknown option '{arg}'." : $"Unknown command '{arg}'.";

    private static void WriteError(TextWriter error, TerminalStyle style, string message, string hint)
    {
        error.WriteLine($"{style.ErrorPrefix} {message}");
        error.WriteLine(style.Dim(hint));
    }

    private static void WriteRootError(TextWriter error, TerminalStyle style, string message)
    {
        error.WriteLine($"{style.ErrorPrefix} {message}");
        error.WriteLine();
        error.Write(CliHelp.RenderRoot(style));
    }

    private static void WriteGroupError(TextWriter error, TerminalStyle style, string message, HelpGroup group)
    {
        error.WriteLine($"{style.ErrorPrefix} {message}");
        error.WriteLine();
        error.Write(CliHelp.RenderGroupSummary(group, style));
    }

    internal static void WriteUsageError(TextWriter error, TerminalStyle style, string message, string? commandName)
    {
        error.WriteLine($"{style.ErrorPrefix} {message}");
        if (!string.IsNullOrWhiteSpace(commandName) && CliHelp.Commands.TryGetValue(commandName, out var command))
        {
            error.WriteLine();
            error.Write(CliHelp.RenderUsage(command, style));
        }
        else
        {
            error.WriteLine(style.Dim("Run 'tacit --help' for details."));
        }
    }

    private static bool IsHelpFlag(string arg) => arg is "-h" or "--help";

    private static bool HasHelpFlag(string[] args, int startIndex)
    {
        for (var i = startIndex; i < args.Length; i++)
        {
            if (args[i] == "--")
                return false;
            if (IsHelpFlag(args[i]))
                return true;
        }
        return false;
    }

    private static (string? Key, int WordCount) MatchCommand(string[] args)
    {
        if (args.Length == 0 || !CliHelp.Words.TryGetValue(args[0], out var subs))
            return (null, 0);
        if (args.Length >= 2 && subs.Contains(args[1], StringComparer.OrdinalIgnoreCase))
            return ($"{args[0]} {args[1]}", 2);
        return (args[0], 1);
    }

    // ConsoleAppFramework matches command names case-sensitively; canonicalize only the command words.
    private static string[] WithCanonicalWords(string[] args)
    {
        var words = (string[])args.Clone();
        if (words.Length == 0 || !CliHelp.Words.TryGetValue(words[0], out var verbs))
            return words;
        words[0] = Canonical(words[0], [.. CliHelp.Words.Keys]);
        if (words.Length > 1)
            words[1] = Canonical(words[1], verbs);
        return words;
    }

    private static string Canonical(string word, string[] names) =>
        names.FirstOrDefault(name => string.Equals(name, word, StringComparison.OrdinalIgnoreCase)) ?? word;
}

internal sealed class UsageFilter(CommandRunner run, ConsoleAppFilter next) : ConsoleAppFilter(next)
{
    public override async Task InvokeAsync(ConsoleAppContext context, CancellationToken cancellationToken)
    {
        run.CommandName = context.CommandName;
        try
        {
            await Next.InvokeAsync(context, cancellationToken);
        }
        catch (ArgumentParseFailedException e)
        {
            Environment.ExitCode = 2;
            CommandLine.WriteUsageError(run.Console.Error, run.Console.ErrorStyle, e.Message, context.CommandName);
        }
    }
}
