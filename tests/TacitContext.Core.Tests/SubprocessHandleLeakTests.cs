using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using TacitContext.Core.Git;
using TacitContext.Core.Transcripts;

// SubprocessHandleLeakTests asserts process-wide open handle counts and UnobservedTaskException, which concurrent
// test classes opening sockets, SQLite databases and git processes would otherwise perturb.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace TacitContext.Core.Tests;

public sealed class SubprocessHandleLeakTests : IDisposable
{
    private readonly TestHome _home = new();
    private readonly CapturingLoggerFactory _logs = new();

    public void Dispose() => _home.Dispose();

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
        for (var i = 0; i < 30; i++)
        {
            if ((i & 1) == 0)
                _ = await git.RunAsync(CancellationToken.None, "rev-parse", "--git-dir");
            else
                _ = await git.TryRunAsync(CancellationToken.None, "symbolic-ref", "--quiet", "--short", "HEAD");
        }
        var after = OpenHandleCount();

        Assert.True(after - before <= 4, $"Expected handle delta <= 4 across 30 GitCli calls without GC, got {after - before} (before={before}, after={after}).");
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
        for (var i = 0; i < 30; i++)
            _ = await collector.ScanAsync(sources, dryRun: true, CancellationToken.None);
        var after = OpenHandleCount();

        Assert.True(after - before <= 4, $"Expected handle delta <= 4 across 30 TranscriptCollector scans without GC, got {after - before} (before={before}, after={after}).");
    }

    [Fact]
    public async Task GitCli_remote_timeout_kills_process_tree_and_does_not_leak_handles_or_unobserved_exceptions()
    {
        var repo = InitRepo("git-timeout");
        var pidFile = _home.PathFor("grandchild.pid");
        var slowScript = WriteScript("slow_ssh.py", $$"""
            import subprocess, sys, time
            sys.stderr.write("ssh hanging\n")
            sys.stderr.flush()
            child = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(30)"])
            with open({{JsonSerializer.Serialize(pidFile)}}, "w", encoding="utf-8") as f:
                f.write(str(child.pid))
            time.sleep(30)
            """);
        var sshCommand = $"{QuoteForShell(TestHome.PythonExecutable)} {QuoteForShell(slowScript)}";
        TestHome.Git(repo, "config", "core.sshCommand", sshCommand);

        var git = new GitCli(repo);
        var limit = TimeSpan.FromMilliseconds(350);
        var unobserved = new ConcurrentQueue<Exception>();
        void OnUnobserved(object? _, UnobservedTaskExceptionEventArgs e)
        {
            unobserved.Enqueue(e.Exception);
            e.SetObserved();
        }

        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            // Warm up timeout path and verify the grandchild process was actually killed.
            var warmup = await Assert.ThrowsAsync<TacitException>(() =>
                git.RunRemoteAsync(limit, CancellationToken.None, "fetch", "ssh://example.invalid/repo.git"));
            Assert.Equal(TacitError.GitFailed, warmup.Error);
            Assert.Contains("did not finish within", warmup.Message, StringComparison.Ordinal);

            Assert.True(File.Exists(pidFile), "Expected slow_ssh.py to spawn and record its grandchild PID before timing out.");
            var grandchildPid = int.Parse(File.ReadAllText(pidFile).Trim(), CultureInfo.InvariantCulture);
            Assert.False(IsProcessAlive(grandchildPid), $"Expected grandchild process {grandchildPid} to be killed with the process tree.");

            var before = OpenHandleCount();
            for (var i = 0; i < 5; i++)
            {
                var ex = await Assert.ThrowsAsync<TacitException>(() =>
                    git.RunRemoteAsync(limit, CancellationToken.None, "fetch", "ssh://example.invalid/repo.git"));
                Assert.Equal(TacitError.GitFailed, ex.Error);
                Assert.Contains("did not finish within", ex.Message, StringComparison.Ordinal);
            }
            var after = OpenHandleCount();

            Assert.True(after - before <= 4, $"Expected handle delta <= 4 across 5 timed-out GitCli remote calls without GC, got {after - before} (before={before}, after={after}).");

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
            // Warm up timeout path once.
            var first = await collector.ScanAsync(sources, dryRun: true, CancellationToken.None);
            Assert.Single(first.Clients);
            Assert.Contains("timed out", first.Clients[0].Error, StringComparison.Ordinal);

            var before = OpenHandleCount();
            for (var i = 0; i < 5; i++)
            {
                var scan = await collector.ScanAsync(sources, dryRun: true, CancellationToken.None);
                Assert.Single(scan.Clients);
                Assert.Contains("timed out", scan.Clients[0].Error, StringComparison.Ordinal);
            }
            var after = OpenHandleCount();

            Assert.True(after - before <= 4, $"Expected handle delta <= 4 across 5 timed-out plugin scans without GC, got {after - before} (before={before}, after={after}).");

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

        // Detached grandchild holds stdout open for 0.6s after the parent is killed so DrainTimeout (50ms) expires
        // while ReadToEndAsync is still pending, exercising reader disposal + aggregate/stream task fault observation.
        var lingerPipeScript = WriteScript("linger_pipe.py", """
            import os, subprocess, sys, time
            kwargs = {"close_fds": False}
            if os.name == "nt":
                kwargs["creationflags"] = subprocess.CREATE_NEW_PROCESS_GROUP
            else:
                kwargs["start_new_session"] = True
            subprocess.Popen([sys.executable, "-c", "import time; time.sleep(0.6)"], **kwargs)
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

            var stalled = await Subprocess.RunAsync(
                stalledPsi,
                stdin: largeStdin,
                timeout: TimeSpan.FromMilliseconds(250),
                CancellationToken.None);
            sw.Stop();

            Assert.True(stalled.TimedOut);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"Blocked large stdin write ignored timeout (elapsed={sw.Elapsed}).");

            var lingerPsi = new ProcessStartInfo
            {
                FileName = TestHome.PythonExecutable,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            lingerPsi.ArgumentList.Add(lingerPipeScript);

            var lingered = await Subprocess.RunAsync(
                lingerPsi,
                stdin: null,
                timeout: TimeSpan.FromMilliseconds(250),
                CancellationToken.None,
                drainTimeout: TimeSpan.FromMilliseconds(50));
            Assert.True(lingered.TimedOut);

            // Wait past the detached grandchild's 0.6s lifetime so any pending read faults settle before GC checks.
            await Task.Delay(TimeSpan.FromMilliseconds(800));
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
        var aliasCmd = $"!{QuoteForShell(TestHome.PythonExecutable)} {QuoteForShell(loudScript)}";
        var (loudCode, loudOut, loudErr) = await git.TryRunAsync(CancellationToken.None, "-c", $"alias.loud={aliasCmd}", "loud");
        Assert.Equal(0, loudCode);
        Assert.True(loudOut.Length >= 80 * 4096, $"Expected >= 320 KB stdout, got {loudOut.Length}.");
        Assert.True(loudErr.Length >= 80 * 4096, $"Expected >= 320 KB stderr, got {loudErr.Length}.");
    }
}
