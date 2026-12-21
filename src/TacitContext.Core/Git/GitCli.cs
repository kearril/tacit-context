using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace TacitContext.Core.Git;

internal sealed class GitCli(string repository, string executable = "git")
{
    private static readonly string[] FixedSettings =
    [
        "-c", "core.quotepath=off",
        "-c", "core.autocrlf=false",
        "-c", "commit.gpgsign=false",
        "-c", "user.name=tacit",
        "-c", "user.email=tacit@localhost",
    ];

    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    internal static readonly TimeSpan RemoteTimeout = TimeSpan.FromSeconds(60);

    internal static readonly TimeSpan CloneTimeout = TimeSpan.FromMinutes(10);

    private const string BatchSsh = "ssh -o BatchMode=yes -o ConnectTimeout=15";

    public bool IsRepositoryRoot()
    {
        var dotGit = Path.Combine(repository, ".git");
        return Directory.Exists(dotGit) || File.Exists(dotGit);
    }

    public async Task<string> RunAsync(CancellationToken cancellationToken, params string[] args)
    {
        var (exitCode, output, error) = await TryRunAsync(cancellationToken, args);
        if (exitCode != 0)
            throw new TacitException(TacitError.GitFailed, $"git {args[0]} failed: {error.Trim()}");
        return output;
    }

    public async Task<(int ExitCode, string Output, string Error)> TryRunAsync(CancellationToken cancellationToken, params string[] args)
    {
        var startInfo = CreateStartInfo(args);
        try
        {
            var result = await Subprocess.RunAsync(startInfo, stdin: null, timeout: null, cancellationToken);
            return (result.ExitCode, result.Stdout, result.Stderr);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            throw new TacitException(TacitError.GitFailed, $"git {args[0]} failed: {e.Message}", e);
        }
    }

    public Task<string> RunRemoteAsync(CancellationToken cancellationToken, params string[] args) =>
        RunRemoteAsync(RemoteTimeout, cancellationToken, args);

    public async Task<string> RunRemoteAsync(TimeSpan limit, CancellationToken cancellationToken, params string[] args)
    {
        var ownSsh = Environment.GetEnvironmentVariable("GIT_SSH_COMMAND") is { Length: > 0 }
            || Environment.GetEnvironmentVariable("GIT_SSH") is { Length: > 0 }
            || (await TryRunAsync(cancellationToken, "config", "--get", "core.sshCommand")).Output.Trim().Length > 0;
        var startInfo = CreateStartInfo(args);
        startInfo.Environment["GIT_TERMINAL_PROMPT"] = "0";
        startInfo.Environment["GCM_INTERACTIVE"] = "never";
        if (!ownSsh)
            startInfo.Environment["GIT_SSH_COMMAND"] = BatchSsh;

        SubprocessResult result;
        try
        {
            result = await Subprocess.RunAsync(startInfo, stdin: null, timeout: limit, cancellationToken);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            throw new TacitException(TacitError.GitFailed, $"git {args[0]} failed: {e.Message}", e);
        }

        if (result.TimedOut)
            throw new TacitException(
                TacitError.GitFailed, $"git {args[0]} did not finish within {(int)limit.TotalSeconds} s and was stopped");
        if (result.ExitCode != 0)
            throw new TacitException(TacitError.GitFailed, $"git {args[0]} failed: {result.Stderr.Trim()}");
        return result.Stdout;
    }

    private ProcessStartInfo CreateStartInfo(string[] args)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = repository,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8,
        };
        foreach (var setting in FixedSettings)
            startInfo.ArgumentList.Add(setting);
        foreach (var arg in args)
            startInfo.ArgumentList.Add(arg);
        return startInfo;
    }
}
