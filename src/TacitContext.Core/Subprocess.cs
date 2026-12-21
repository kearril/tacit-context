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
    private static readonly TimeSpan DefaultDrainTimeout = TimeSpan.FromSeconds(2);

    public static async Task<SubprocessResult> RunAsync(
        ProcessStartInfo startInfo,
        string? stdin,
        TimeSpan? timeout,
        CancellationToken cancellationToken,
        TimeSpan? drainTimeout = null)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Construct timeout tokens before starting the process so an invalid timeout cannot orphan a child process.
        using var timeoutCts = timeout is { } limit ? new CancellationTokenSource(limit) : null;
        using var linkedCts = timeoutCts is not null
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token)
            : null;
        var runToken = linkedCts?.Token ?? cancellationToken;
        var drainLimit = drainTimeout ?? DefaultDrainTimeout;

        startInfo.UseShellExecute = false;
        startInfo.CreateNoWindow = true;
        startInfo.RedirectStandardInput = stdin is not null;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
            throw new InvalidOperationException($"Failed to start process \"{startInfo.FileName}\".");

        var stdinWriter = stdin is not null ? process.StandardInput : null;
        using var stdoutReader = process.StandardOutput;
        using var stderrReader = process.StandardError;

        // Drain stdout and stderr before writing stdin or waiting so full OS pipe buffers cannot deadlock either side.
        var stdoutTask = stdoutReader.ReadToEndAsync(CancellationToken.None);
        var stderrTask = stderrReader.ReadToEndAsync(CancellationToken.None);
        Task? stdinTask = null;

        try
        {
            if (stdinWriter is not null)
            {
                // Process.StandardInput wraps a synchronous pipe FileStream; offload the write so WaitAsync(runToken)
                // still honors timeout and cancellation even if the child stalls with a full OS pipe buffer.
                // Transfer closing ownership to WriteStdin so the main thread never races on the non-thread-safe writer.
                var writer = stdinWriter;
                stdinWriter = null;
                stdinTask = Task.Run(() => WriteStdin(writer, stdin!), CancellationToken.None);
                await stdinTask.WaitAsync(runToken);
            }

            var stdout = await stdoutTask.WaitAsync(runToken);
            var stderr = await stderrTask.WaitAsync(runToken);
            await WaitForProcessExitAsync(process, runToken);
            return new SubprocessResult(process.ExitCode, stdout, stderr, TimedOut: false);
        }
        catch (OperationCanceledException)
        {
            KillTree(process);
            var stderr = await DrainErrorAsync(process, stdoutTask, stderrTask, stdinTask, drainLimit);
            if (cancellationToken.IsCancellationRequested)
                throw new OperationCanceledException(cancellationToken);

            return new SubprocessResult(-1, "", stderr, TimedOut: true);
        }
        catch
        {
            KillTree(process);
            throw;
        }
        finally
        {
            // Close stdinWriter only if ownership was never handed off to WriteStdin.
            CloseQuietly(stdinWriter);
            // If a grandchild kept a pipe open past drainLimit, disposing the readers above aborts the pending reads;
            // observe their faults so finalization never raises UnobservedTaskException.
            if (stdinTask is not null)
                Observe(stdinTask);
            Observe(stdoutTask);
            Observe(stderrTask);
        }
    }

    private static void WriteStdin(StreamWriter writer, string content)
    {
        try
        {
            writer.Write(content);
            writer.Flush();
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            // The process exited or was killed before consuming stdin; its exit code and stderr carry the real outcome.
        }
        finally
        {
            CloseQuietly(writer);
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
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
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

    private static async Task WaitForProcessExitAsync(Process process, CancellationToken cancellationToken)
    {
        if (process.WaitForExit(0))
            return;

        if (!OperatingSystem.IsWindows())
        {
            await process.WaitForExitAsync(cancellationToken);
            return;
        }

        // On Windows, Process.WaitForExitAsync registers a one-shot PortableThreadPool wait whose CompletionCallback
        // calls Unregister(null) after WaitThread already removed the entry, renting an AutoResetEvent handle that is
        // never returned until GC (1 leaked Win32 Event handle per process). Reading stdout/stderr to EOF first means
        // most exited processes are caught by WaitForExit(0) above; polling covers teardown and early-closed stdio.
        var delayMs = 1;
        while (!process.WaitForExit(0))
        {
            await Task.Delay(delayMs, cancellationToken);
            if (delayMs < 25)
                delayMs = Math.Min(delayMs * 2, 25);
        }
    }

    private static async Task<string> DrainErrorAsync(
        Process process, Task<string> stdoutTask, Task<string> stderrTask, Task? stdinTask, TimeSpan drainLimit)
    {
        using var drainCts = new CancellationTokenSource(drainLimit);
        var exitTask = WaitForProcessExitAsync(process, drainCts.Token);
        var drain = stdinTask is not null
            ? Task.WhenAll(exitTask, stdoutTask, stderrTask, stdinTask)
            : Task.WhenAll(exitTask, stdoutTask, stderrTask);
        // Observe the aggregate task itself so a timeout followed by reader disposal never triggers UnobservedTaskException.
        Observe(drain);
        try
        {
            await drain.WaitAsync(drainCts.Token);
        }
        catch
        {
            // Timeout or stream abort; return whatever stderr finished draining.
        }
        finally
        {
            if (!exitTask.IsCompleted)
            {
                drainCts.Cancel();
                await exitTask.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }

        return stderrTask.IsCompletedSuccessfully ? stderrTask.Result : "";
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
