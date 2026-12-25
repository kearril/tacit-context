using TacitContext.Core;
using TacitContext.Core.Settings;
using TacitContext.Core.Writing;

namespace TacitContext.Cli;

/// <summary>What every command shares: exit codes and the call to the running service.</summary>
internal sealed class CommandRunner(TacitOptions options, CliConsole console)
{
    public TacitOptions Options => options;

    public CliConsole Console => console;

    public string? CommandName { get; set; }

    /// <summary>0 success, 1 failed (the service down or refusing included), 2 a usage error.</summary>
    public async Task<int> Execute(Func<Task<int>> body)
    {
        try
        {
            return await body();
        }
        catch (UsageException e)
        {
            CommandLine.WriteUsageError(console.Error, console.ErrorStyle, e.Message, CommandName);
            return 2;
        }
        catch (Exception e) when (e is TacitException or ServiceException or IOException or UnauthorizedAccessException)
        {
            return Error(e.Message);
        }
    }

    public Task<int> WithService(Func<ServiceClient, Task<int>> call) => Execute(async () =>
    {
        using var api = new ServiceClient(() => SettingsLoader.Port(options));
        return await call(api);
    });

    /// <summary>Prints the answer as JSON, or as the text the command makes of it.</summary>
    public int Print<T>(ServiceReply reply, bool json, Func<T, string> text)
    {
        console.Out.WriteLine(json ? reply.Json : text(reply.Read<T>()).TrimEnd());
        return 0;
    }

    /// <summary>Runs a potentially slow async operation under a stderr spinner when interactive and not emitting JSON.</summary>
    public async Task<T> SpinAsync<T>(string label, bool json, Func<Task<T>> action)
    {
        await using var spinner = TerminalSpinner.Start(console, label, enabled: !json);
        return await action();
    }

    /// <summary>A write's result: the message on stdout when written, else Error: on stderr.</summary>
    public int Written(ServiceReply reply, bool json)
    {
        var result = reply.Read<WriteResult>();
        if (json)
            console.Out.WriteLine(reply.Json);
        else if (result.Status == WriteStatus.Written)
            console.Out.WriteLine(console.OutStyle.Ok(result.Message));
        else
            return Error(result.Message);
        return result.Status == WriteStatus.Written ? 0 : 1;
    }

    /// <summary>Writes a failure or refusal message to stderr with a consistent Error: prefix and returns exit code 1.</summary>
    public int Error(string message)
    {
        console.Error.WriteLine($"{console.ErrorStyle.ErrorPrefix} {message}");
        return 1;
    }
}

internal sealed class UsageException(string message) : Exception(message);
