using System.Text;
using SimpleExec;

namespace TacitContext.Core.Git;

internal sealed class GitCli(string repository)
{
    private static readonly string[] FixedSettings =
    [
        "-c", "core.quotepath=off",
        "-c", "core.autocrlf=false",
        "-c", "commit.gpgsign=false",
        "-c", "user.name=tacit",
        "-c", "user.email=tacit@localhost",
    ];

    // No BOM: this encoding is also git's stdin, and writing a BOM can cause EPIPE off Windows if git exits early.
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
        try
        {
            var (output, _) = await Command.ReadAsync(
                "git", [.. FixedSettings, .. args], workingDirectory: repository, encoding: Utf8,
                ct: cancellationToken);
            return output;
        }
        catch (Exception e) when (e is ExitCodeReadException or System.ComponentModel.Win32Exception)
        {
            var detail = e is ExitCodeReadException read ? read.StandardError.Trim() : e.Message;
            throw new TacitException(TacitError.GitFailed, $"git {args[0]} failed: {detail}", e);
        }
    }

    public async Task<(int ExitCode, string Output, string Error)> TryRunAsync(CancellationToken cancellationToken, params string[] args)
    {
        var exitCode = 0;
        try
        {
            var (output, error) = await Command.ReadAsync(
                "git", [.. FixedSettings, .. args], workingDirectory: repository, encoding: Utf8,
                handleExitCode: code =>
                {
                    exitCode = code;
                    return true;
                },
                ct: cancellationToken);
            return (exitCode, output, error);
        }
        catch (System.ComponentModel.Win32Exception e)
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
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(limit);
        try
        {
            var (output, _) = await Command.ReadAsync(
                "git", [.. FixedSettings, .. args], workingDirectory: repository, encoding: Utf8,
                configureEnvironment: environment =>
                {
                    environment["GIT_TERMINAL_PROMPT"] = "0";
                    environment["GCM_INTERACTIVE"] = "never";
                    if (!ownSsh)
                        environment["GIT_SSH_COMMAND"] = BatchSsh;
                },
                ct: timeout.Token);
            return output;
        }
        catch (OperationCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TacitException(
                TacitError.GitFailed, $"git {args[0]} did not finish within {(int)limit.TotalSeconds} s and was stopped", e);
        }
        catch (Exception e) when (e is ExitCodeReadException or System.ComponentModel.Win32Exception)
        {
            var detail = e is ExitCodeReadException read ? read.StandardError.Trim() : e.Message;
            throw new TacitException(TacitError.GitFailed, $"git {args[0]} failed: {detail}", e);
        }
    }
}
