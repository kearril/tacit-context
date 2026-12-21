using System.Diagnostics;

namespace TacitContext.Core;

internal sealed record SubprocessResult(int ExitCode, string Stdout, string Stderr, bool TimedOut);

/// <summary>
/// Runs an external process with redirected standard streams and deterministically disposes the stream handles on every
/// exit path (normal exit, error, timeout, or cancellation). <see cref="Process.Dispose()"/> alone does not close
/// redirected <see cref="Process.StandardInput"/>, <see cref="Process.StandardOutput"/> or
/// <see cref="Process.StandardError"/>, leaving OS pipe handles open until finalization.
/// </summary>
internal static class Subprocess
{
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(2);

    public static async Task<SubprocessResult> RunAsync(
        ProcessStartInfo startInfo,
        string? stdin,
        TimeSpan? timeout,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        startInfo.UseShellExecute = false;
        startInfo.CreateNoWindow = true;
        startInfo.RedirectStandardInput = stdin is not null;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
            throw new InvalidOperationException($"Failed to start process \"{startInfo.FileName}\".");

        using var stdinWriter = stdin is not null ? process.StandardInput : null;
        using var stdoutReader = process.StandardOutput;
        using var stderrReader = process.StandardError;

        // Drain stdout and stderr before writing stdin or waiting so full OS pipe buffers cannot deadlock either side.
        var stdoutTask = stdoutReader.ReadToEndAsync(CancellationToken.None);
        var stderrTask = stderrReader.ReadToEndAsync(CancellationToken.None);

        using var timeoutCts = timeout is { } limit ? new CancellationTokenSource(limit) : null;
        using var linkedCts = timeoutCts is not null
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token)
            : null;
        var runToken = linkedCts?.Token ?? cancellationToken;

        try
        {
            if (stdinWriter is not null)
            {
                try
                {
                    await stdinWriter.WriteAsync(stdin.AsMemory(), runToken);
                    await stdinWriter.FlushAsync(runToken);
                }
                catch (IOException)
                {
                    // The process exited before consuming stdin; its exit code and stderr carry the real error.
                }

                CloseQuietly(stdinWriter);
            }

            await process.WaitForExitAsync(runToken);
            var stdout = await stdoutTask.WaitAsync(runToken);
            var stderr = await stderrTask.WaitAsync(runToken);
            return new SubprocessResult(process.ExitCode, stdout, stderr, TimedOut: false);
        }
        catch (OperationCanceledException)
        {
            KillTree(process);
            CloseQuietly(stdinWriter);
            var stderr = await DrainErrorAsync(process, stdoutTask, stderrTask);
            if (cancellationToken.IsCancellationRequested)
                throw new OperationCanceledException(cancellationToken);

            return new SubprocessResult(-1, "", stderr, TimedOut: true);
        }
        finally
        {
            // If a grandchild kept a pipe open past DrainTimeout, disposing the readers above aborts the pending reads;
            // observe their faults so finalization never raises UnobservedTaskException.
            Observe(stdoutTask);
            Observe(stderrTask);
        }
    }

    private static void CloseQuietly(StreamWriter? writer)
    {
        if (writer is null)
            return;
        try
        {
            writer.Close();
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static void KillTree(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Best-effort cleanup on timeout/cancellation.
        }
    }

    private static async Task<string> DrainErrorAsync(Process process, Task<string> stdoutTask, Task<string> stderrTask)
    {
        try
        {
            await Task.WhenAll(process.WaitForExitAsync(CancellationToken.None), stdoutTask, stderrTask).WaitAsync(DrainTimeout);
            return stderrTask.IsCompletedSuccessfully ? stderrTask.Result : "";
        }
        catch
        {
            return stderrTask.IsCompletedSuccessfully ? stderrTask.Result : "";
        }
    }

    private static void Observe(Task task)
    {
        if (task.IsCompleted)
        {
            if (task.IsFaulted)
                _ = task.Exception;
            return;
        }

        _ = task.ContinueWith(
            static completed => _ = completed.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }
}
