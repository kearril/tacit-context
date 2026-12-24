using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using TacitContext.Core;
using TacitContext.Core.Git;
using TacitContext.Core.Tests;
using TacitContext.Core.Transcripts;

// Isolated in its own test assembly so process-wide open handle counts and UnobservedTaskException checks run
// deterministically without forcing the rest of TacitContext.Core.Tests to serialize.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace TacitContext.Subprocess.Tests;

public sealed class SubprocessHandleLeakTests : IDisposable
{
    private static bool _pythonWarmedUp;
    private readonly TestHome _home = new();
    private readonly CapturingLoggerFactory _logs = new();

    public void Dispose() => _home.Dispose();

    private static async Task WarmUpPythonAsync()
    {
        if (_pythonWarmedUp)
            return;

        // Warm up Python startup and stdlib imports outside timed assertions so test order cannot cause cold-start flakes.
        var psi = new ProcessStartInfo
        {
            FileName = TestHome.PythonExecutable,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("import os, subprocess, sys, time");
        _ = await TacitContext.Core.Subprocess.RunAsync(psi, stdin: null, timeout: null, CancellationToken.None);
        _pythonWarmedUp = true;
    }

    private static int OpenHandleCount()
    {
        if (OperatingSystem.IsWindows())
        {
            using var current = Process.GetCurrentProcess();
            return current.HandleCount;
        }

        if (OperatingSystem.IsMacOS())
            return Directory.EnumerateFileSystemEntries("/dev/fd").Count();

        if (OperatingSystem.IsLinux())
            return Directory.EnumerateFileSystemEntries("/proc/self/fd").Count();

        throw new PlatformNotSupportedException("Unsupported platform for handle count measurement.");
    }

    private static async Task<bool> WaitUntilProcessExitsAsync(int pid, TimeSpan timeout)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < timeout)
        {
            if (!IsProcessAlive(pid))
                return true;
            await Task.Delay(TimeSpan.FromMilliseconds(20));
        }

        return !IsProcessAlive(pid);
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private string InitRepo(string name)
    {
        var path = _home.PathFor(name);
        Directory.CreateDirectory(path);
        TestHome.Git(path, "init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(path, "README.md"), "hello\n");
        TestHome.Git(path, "add", "README.md");
        TestHome.Git(path, "commit", "-q", "-m", "init");
        return path;
    }

    private string WriteScript(string name, string body)
    {
        var path = _home.PathFor(Path.Combine("scripts", name));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, body);
        return path;
    }

    private static string QuoteForShell(string value) =>
        "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    [Fact]
    public async Task GitCli_repeated_runs_do_not_leak_handles()
    {
        var repo = InitRepo("git-leak");
        var git = new GitCli(repo);

        // Warm up JIT, type loading and git invocation before measuring.
        _ = await git.RunAsync(CancellationToken.None, "rev-parse", "--git-dir");
        _ = await git.TryRunAsync(CancellationToken.None, "symbolic-ref", "--quiet", "--short", "HEAD");

        var before = OpenHandleCount();
        for (var i = 0; i < 10; i++)
        {
            if ((i & 1) == 0)
                _ = await git.RunAsync(CancellationToken.None, "rev-parse", "--git-dir");
            else
                _ = await git.TryRunAsync(CancellationToken.None, "symbolic-ref", "--quiet", "--short", "HEAD");
        }
        var after = OpenHandleCount();

        Assert.True(after - before <= 4, $"Expected handle delta <= 4 across 10 GitCli calls without GC, got {after - before} (before={before}, after={after}).");
    }

    [Fact]
    public async Task TranscriptCollector_repeated_scans_do_not_leak_handles()
    {
        var raw = InitRepo("raw-leak");
        var state = _home.PathFor("state-leak");
        var script = WriteScript("noop_plugin.py", """
            import json, sys
            sys.stdin.read()
            print(json.dumps({"type": "waiting", "count": 0}))
            """);
        var collector = new TranscriptCollector(raw, state, "dev-box", TimeSpan.FromMinutes(5), _home.Clock, _logs.CreateLogger("capture"));
        var sources = new[] { new TranscriptSource("mock", [TestHome.PythonExecutable, script]) };

        // Warm up before measuring.
        _ = await collector.ScanAsync(sources, dryRun: true, CancellationToken.None);

        var before = OpenHandleCount();
        for (var i = 0; i < 10; i++)
            _ = await collector.ScanAsync(sources, dryRun: true, CancellationToken.None);
        var after = OpenHandleCount();

        Assert.True(after - before <= 4, $"Expected handle delta <= 4 across 10 TranscriptCollector scans without GC, got {after - before} (before={before}, after={after}).");
    }

    [Fact]
    public async Task GitCli_remote_timeout_kills_process_tree_and_does_not_leak_handles_or_unobserved_exceptions()
    {
        var repo = InitRepo("git-timeout");
        var pidFile = _home.PathFor("grandchild.pid");
        var slowScript = WriteScript("slow_ssh.py", $$"""
            import os, subprocess, sys, time
            sys.stderr.write("ssh hanging\n")
            sys.stderr.flush()
            child = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(30)"])
            pid_path = {{JsonSerializer.Serialize(pidFile)}}
            tmp_path = pid_path + ".tmp"
            with open(tmp_path, "w", encoding="utf-8") as f:
                f.write(str(child.pid))
            os.replace(tmp_path, pid_path)
            time.sleep(30)
            """);
        var warmupScript = WriteScript("warmup_ssh.py", """
            import os, subprocess, sys, time
            sys.exit(1)
            """);
        var warmupSshCommand = $"{QuoteForShell(TestHome.PythonExecutable)} {QuoteForShell(warmupScript.Replace('\\', '/'))}";
        var sshCommand = $"{QuoteForShell(TestHome.PythonExecutable)} {QuoteForShell(slowScript.Replace('\\', '/'))}";
        TestHome.Git(repo, "config", "core.sshCommand", sshCommand);

        var git = new GitCli(repo);
        // Warm up the git -> sh -> python process chain without a timeout so cold MSYS2/Python startup on Windows CI
        // does not consume the timeout window below before slow_ssh.py writes grandchild.pid.
        _ = await git.TryRunAsync(CancellationToken.None, "-c", $"core.sshCommand={warmupSshCommand}", "fetch", "ssh://example.invalid/repo.git");

        var limit = TimeSpan.FromMilliseconds(250);
        var unobserved = new ConcurrentQueue<Exception>();
        void OnUnobserved(object? _, UnobservedTaskExceptionEventArgs e)
        {
            unobserved.Enqueue(e.Exception);
            e.SetObserved();
        }

        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            // Verify the timeout path kills the grandchild process tree, leaving headroom for Windows CI scheduling jitter.
            var warmup = await Assert.ThrowsAsync<TacitException>(() =>
                git.RunRemoteAsync(TimeSpan.FromSeconds(2), CancellationToken.None, "fetch", "ssh://example.invalid/repo.git"));
            Assert.Equal(TacitError.GitFailed, warmup.Error);
            Assert.Contains("did not finish within", warmup.Message, StringComparison.Ordinal);

            Assert.True(File.Exists(pidFile), $"Expected slow_ssh.py to spawn and record its grandchild PID before timing out (message={warmup.Message}).");
            var grandchildPid = int.Parse(File.ReadAllText(pidFile).Trim(), CultureInfo.InvariantCulture);
            Assert.True(
                await WaitUntilProcessExitsAsync(grandchildPid, TimeSpan.FromSeconds(2)),
                $"Expected grandchild process {grandchildPid} to be killed with the process tree.");

            var before = OpenHandleCount();
            for (var i = 0; i < 2; i++)
            {
                var ex = await Assert.ThrowsAsync<TacitException>(() =>
                    git.RunRemoteAsync(limit, CancellationToken.None, "fetch", "ssh://example.invalid/repo.git"));
                Assert.Equal(TacitError.GitFailed, ex.Error);
                Assert.Contains("did not finish within", ex.Message, StringComparison.Ordinal);
            }
            var after = OpenHandleCount();

            Assert.True(after - before <= 4, $"Expected handle delta <= 4 across timed-out GitCli remote calls without GC, got {after - before} (before={before}, after={after}).");

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.Empty(unobserved);
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobserved;
        }
    }

    [Fact]
    public async Task TranscriptCollector_timeout_and_cancellation_do_not_leak_handles_or_unobserved_exceptions()
    {
        await WarmUpPythonAsync();
        var raw = InitRepo("raw-timeout");
        var state = _home.PathFor("state-timeout");
        var slowScript = WriteScript("slow_plugin.py", """
            import subprocess, sys, time
            sys.stdin.read()
            sys.stderr.write("still scanning\n")
            sys.stderr.flush()
            subprocess.Popen([sys.executable, "-c", "import time; time.sleep(30)"])
            time.sleep(30)
            """);
        var warmupCollector = new TranscriptCollector(raw, state, "dev-box", TimeSpan.FromMinutes(5), _home.Clock, _logs.CreateLogger("capture"), TimeSpan.FromSeconds(1));
        var collector = new TranscriptCollector(raw, state, "dev-box", TimeSpan.FromMinutes(5), _home.Clock, _logs.CreateLogger("capture"), TimeSpan.FromMilliseconds(250));
        var sources = new[] { new TranscriptSource("slow", [TestHome.PythonExecutable, slowScript]) };

        var unobserved = new ConcurrentQueue<Exception>();
        void OnUnobserved(object? _, UnobservedTaskExceptionEventArgs e)
        {
            unobserved.Enqueue(e.Exception);
            e.SetObserved();
        }

        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            // Warm up with enough budget for cold Python startup and verify stderr diagnostics survive timeout.
            var first = await warmupCollector.ScanAsync(sources, dryRun: true, CancellationToken.None);
            Assert.Single(first.Clients);
            Assert.Contains("timed out", first.Clients[0].Error, StringComparison.Ordinal);
            Assert.Contains("still scanning", first.Clients[0].Error, StringComparison.Ordinal);

            var before = OpenHandleCount();
            for (var i = 0; i < 2; i++)
            {
                var scan = await collector.ScanAsync(sources, dryRun: true, CancellationToken.None);
                Assert.Single(scan.Clients);
                Assert.Contains("timed out", scan.Clients[0].Error, StringComparison.Ordinal);
            }
            var after = OpenHandleCount();

            Assert.True(after - before <= 4, $"Expected handle delta <= 4 across timed-out plugin scans without GC, got {after - before} (before={before}, after={after}).");

            // External cancellation must propagate OperationCanceledException without leaking handles.
            using var cancelCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
            var beforeCancel = OpenHandleCount();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                collector.ScanAsync(sources, dryRun: true, cancelCts.Token));
            var afterCancel = OpenHandleCount();

            Assert.True(afterCancel - beforeCancel <= 4, $"Expected handle delta <= 4 on cancelled plugin scan without GC, got {afterCancel - beforeCancel} (before={beforeCancel}, after={afterCancel}).");

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.Empty(unobserved);
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobserved;
        }
    }

    [Fact]
    public async Task Subprocess_timeout_breaks_blocked_large_stdin_and_observes_expired_drain_faults()
    {
        await WarmUpPythonAsync();
        var unobserved = new ConcurrentQueue<Exception>();
        void OnUnobserved(object? _, UnobservedTaskExceptionEventArgs e)
        {
            unobserved.Enqueue(e.Exception);
            e.SetObserved();
        }

        // Script never reads stdin and sleeps: a payload larger than the OS pipe buffer (256 KB) blocks synchronous
        // pipe writes until timeout kills the process.
        var stalledStdinScript = WriteScript("stalled_stdin.py", """
            import time
            time.sleep(30)
            """);

        // Script writes a sentinel and closes stdout/stderr while staying alive, verifying exit wait still honors
        // timeout after both output pipes reach EOF and preserves the flushed stderr sentinel.
        var closedStdioScript = WriteScript("closed_stdio.py", """
            import os, sys, time
            sys.stderr.write("stdio-closed\n")
            sys.stderr.flush()
            sys.stdout.close()
            sys.stderr.close()
            os.close(1)
            os.close(2)
            time.sleep(30)
            """);

        // Script closes stdout/stderr early and exits after a brief pause with a non-zero exit code, verifying exit
        // polling waits for true termination and reads the exact ExitCode.
        var closedStdioExitScript = WriteScript("closed_stdio_exit.py", """
            import os, sys, time
            sys.stdout.write("done-output\n")
            sys.stdout.flush()
            sys.stdout.close()
            sys.stderr.close()
            os.close(1)
            os.close(2)
            time.sleep(0.08)
            sys.exit(7)
            """);

        // An intermediate child spawns a short detached sleeper inheriting stdout/stderr and exits immediately,
        // severing the PPID chain so Kill(entireProcessTree: true) leaves the detached sleeper holding the pipe open
        // past DrainTimeout (50ms), genuinely exercising reader disposal + stream task fault observation.
        var lingerPidFile = _home.PathFor("linger.pid");
        var spawnerScript = WriteScript("spawn_detached.py", $$"""
            import os, subprocess, sys
            sleeper = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(2.0)"], close_fds=False)
            pid_path = {{JsonSerializer.Serialize(lingerPidFile)}}
            tmp_path = pid_path + ".tmp"
            with open(tmp_path, "w", encoding="utf-8") as f:
                f.write(str(sleeper.pid))
            os.replace(tmp_path, pid_path)
            """);
        var lingerPipeScript = WriteScript("linger_pipe.py", $$"""
            import subprocess, sys, time
            helper = subprocess.Popen([sys.executable, {{JsonSerializer.Serialize(spawnerScript)}}], close_fds=False)
            helper.wait()
            time.sleep(30)
            """);

        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            var largeStdin = new string('a', 256 * 1024);
            var sw = Stopwatch.StartNew();
            var stalledPsi = new ProcessStartInfo
            {
                FileName = TestHome.PythonExecutable,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            stalledPsi.ArgumentList.Add(stalledStdinScript);

            var stalled = await TacitContext.Core.Subprocess.RunAsync(
                stalledPsi,
                stdin: largeStdin,
                timeout: TimeSpan.FromMilliseconds(250),
                CancellationToken.None);
            sw.Stop();

            Assert.True(stalled.TimedOut);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"Blocked large stdin write ignored timeout (elapsed={sw.Elapsed}).");

            var closedStdioPsi = new ProcessStartInfo
            {
                FileName = TestHome.PythonExecutable,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            closedStdioPsi.ArgumentList.Add(closedStdioScript);
            var closedSw = Stopwatch.StartNew();
            var closedStdio = await TacitContext.Core.Subprocess.RunAsync(
                closedStdioPsi,
                stdin: null,
                timeout: TimeSpan.FromMilliseconds(400),
                CancellationToken.None);
            closedSw.Stop();

            Assert.True(closedStdio.TimedOut);
            Assert.Contains("stdio-closed", closedStdio.Stderr, StringComparison.Ordinal);
            Assert.True(closedSw.Elapsed < TimeSpan.FromSeconds(5), $"Early-closed stdio process ignored timeout (elapsed={closedSw.Elapsed}).");

            var closedExitPsi = new ProcessStartInfo
            {
                FileName = TestHome.PythonExecutable,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            closedExitPsi.ArgumentList.Add(closedStdioExitScript);
            var closedExitSw = Stopwatch.StartNew();
            var closedExit = await TacitContext.Core.Subprocess.RunAsync(
                closedExitPsi,
                stdin: null,
                timeout: TimeSpan.FromSeconds(5),
                CancellationToken.None);
            closedExitSw.Stop();

            Assert.False(closedExit.TimedOut);
            Assert.Equal(7, closedExit.ExitCode);
            Assert.Equal("done-output", closedExit.Stdout.Trim());
            Assert.True(closedExitSw.Elapsed >= TimeSpan.FromMilliseconds(60), $"Expected exit wait to cover the post-close sleep (elapsed={closedExitSw.Elapsed}).");

            var lingerPsi = new ProcessStartInfo
            {
                FileName = TestHome.PythonExecutable,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            lingerPsi.ArgumentList.Add(lingerPipeScript);

            var lingerSw = Stopwatch.StartNew();
            var lingered = await TacitContext.Core.Subprocess.RunAsync(
                lingerPsi,
                stdin: null,
                timeout: TimeSpan.FromMilliseconds(800),
                CancellationToken.None,
                drainTimeout: TimeSpan.FromMilliseconds(50));
            lingerSw.Stop();

            Assert.True(lingered.TimedOut);
            Assert.True(File.Exists(lingerPidFile), "Expected detached sleeper PID to be recorded before timeout.");
            var lingerPid = int.Parse(File.ReadAllText(lingerPidFile).Trim(), CultureInfo.InvariantCulture);
            Assert.True(IsProcessAlive(lingerPid), "Expected detached sleeper to survive KillTree so DrainTimeout genuinely expires.");
            Assert.True(lingerSw.Elapsed >= TimeSpan.FromMilliseconds(830) && lingerSw.Elapsed < TimeSpan.FromMilliseconds(2500),
                $"Expected RunAsync to return right after timeout + DrainTimeout without waiting for the 2s sleeper (elapsed={lingerSw.Elapsed}).");

            // Wait for the detached sleeper to exit naturally so any pending read faults settle before GC checks.
            Assert.True(await WaitUntilProcessExitsAsync(lingerPid, TimeSpan.FromSeconds(4)));
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.Empty(unobserved);
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobserved;
        }
    }

    [Fact]
    public async Task GitCli_maps_errors_and_handles_large_concurrent_stdout_and_stderr_without_deadlock()
    {
        var repo = InitRepo("git-compat");
        var git = new GitCli(repo);

        // Non-zero exit in RunAsync throws GitFailed carrying trimmed stderr.
        var badRef = await Assert.ThrowsAsync<TacitException>(() =>
            git.RunAsync(CancellationToken.None, "rev-parse", "--verify", "refs/heads/does-not-exist"));
        Assert.Equal(TacitError.GitFailed, badRef.Error);
        Assert.StartsWith("git rev-parse failed:", badRef.Message, StringComparison.Ordinal);

        // TryRunAsync returns exit code, stdout and stderr without throwing.
        var (exitCode, output, error) = await git.TryRunAsync(CancellationToken.None, "rev-parse", "--verify", "refs/heads/does-not-exist");
        Assert.NotEqual(0, exitCode);
        Assert.Equal("", output);
        Assert.NotEmpty(error.Trim());

        // Missing executable maps Win32Exception to GitFailed.
        var missingGit = new GitCli(repo, executable: "tacit-nonexistent-git-binary-xyz");
        var missingEx = await Assert.ThrowsAsync<TacitException>(() =>
            missingGit.TryRunAsync(CancellationToken.None, "status"));
        Assert.Equal(TacitError.GitFailed, missingEx.Error);
        Assert.StartsWith("git status failed:", missingEx.Message, StringComparison.Ordinal);

        // Simultaneous large stdout + stderr (>256 KB each) must drain concurrently without pipe deadlock.
        var loudScript = WriteScript("loud.py", """
            import sys
            chunk = "x" * 4096 + "\n"
            for _ in range(80):
                sys.stdout.write(chunk)
                sys.stderr.write(chunk)
            sys.stdout.flush()
            sys.stderr.flush()
            """);
        var aliasCmd = $"!{QuoteForShell(TestHome.PythonExecutable)} {QuoteForShell(loudScript.Replace('\\', '/'))}";
        var (loudCode, loudOut, loudErr) = await git.TryRunAsync(CancellationToken.None, "-c", $"alias.loud={aliasCmd}", "loud");
        Assert.Equal(0, loudCode);
        Assert.True(loudOut.Length >= 80 * 4096, $"Expected >= 320 KB stdout, got {loudOut.Length}.");
        Assert.True(loudErr.Length >= 80 * 4096, $"Expected >= 320 KB stderr, got {loudErr.Length}.");
    }
}
