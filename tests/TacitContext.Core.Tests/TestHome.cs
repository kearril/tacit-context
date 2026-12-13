using System.Diagnostics;

namespace TacitContext.Core.Tests;

/// <summary>A throwaway user home and <c>TACIT_HOME</c> under %TEMP%.</summary>
internal sealed partial class TestHome : IDisposable
{
    public TestHome()
    {
        Root = Path.Combine(Path.GetTempPath(), "tacit-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(UserHome);
    }

    public string Root { get; }

    public string UserHome => Path.Combine(Root, "home");

    public string TacitHome => Path.Combine(UserHome, ".tacit");

    // In the platform's own form, as the code under test makes every path it is given ("a/b" is a\b on Windows).
    public string PathFor(string name) => Path.GetFullPath(Path.Combine(Root, name));

    /// <summary>The date the test clock shows.</summary>
    public static readonly DateOnly Today = new(2026, 11, 2);

    /// <summary>The clock of the options made here; tests may move it forward.</summary>
    public FixedTime Clock { get; } = new(new DateTimeOffset(Today.ToDateTime(new TimeOnly(10, 0)), TimeSpan.Zero));

    /// <summary>
    /// The secret environment variables the options made here carry. It starts empty, so the machine's own
    /// variables are never read; a test sets the ones it needs, e.g. <c>TACIT_DECISION_API_KEY</c>.
    /// </summary>
    public Dictionary<string, string> EnvironmentVariables { get; } = [];

    /// <summary>The host name supplied through <see cref="TacitOptions.HostName"/>; deterministic by default in tests.</summary>
    public string HostName { get; set; } = "test-machine";

    /// <summary>Options for this home, this clock and the secrets above.</summary>
    public TacitOptions Options()
    {
        var options = new TacitOptions
        {
            TacitHome = TacitHome,
            UserHome = UserHome,
            HostName = HostName,
            Time = Clock,
            Secrets = EnvironmentVariables,
        };
        WithReleaseAddress(ref options);
        return options;
    }

    /// <summary>Points the release check away from GitHub (see TestHomeReleases.cs).</summary>
    partial void WithReleaseAddress(ref TacitOptions options);

    /// <summary>
    /// Runs <c>git</c> in <paramref name="directory"/> and returns its standard output. A commit gets the same author the
    /// service uses, so a test never depends on the identity configured on the machine it runs on. A <c>GIT_EDITOR</c>
    /// from the environment is dropped, since it outranks the <c>core.editor</c> a test passes.
    /// </summary>
    public static string Git(string directory, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8 };
        start.Environment.Remove("GIT_EDITOR");
        foreach (var arg in (string[])["-c", "core.quotepath=off", "-c", "user.name=tacit", "-c", "user.email=tacit@localhost", .. args])
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', args)} failed: {process.StandardError.ReadToEnd()}");
        return output;
    }

    public static string PythonExecutable => OperatingSystem.IsWindows() ? "python" : "python3";

    public static string RepoPlugin(string fileName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "plugins", "capture", fileName);
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException($"Could not locate plugins/capture/{fileName} above {AppContext.BaseDirectory}.");
    }

    public void Dispose()
    {
        try
        {
            // Git marks its object files read-only, which Directory.Delete refuses.
            foreach (var file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(Root, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Left for the system to clean up.
        }
    }
}

/// <summary>
/// A clock that stands still unless moved, in UTC. The code under test creates a timer for each attempt's timeout and
/// for each pause between attempts, and the service a debounced timer for each refresh, which it schedules again with
/// <see cref="ITimer.Change"/>. <see cref="Advance"/> moves the clock without firing timers; <see cref="Elapse"/> moves it
/// and fires the timers now due, so a test decides when an attempt times out, a pause ends or a refresh runs.
/// </summary>
internal sealed class FixedTime(DateTimeOffset now, TimeZoneInfo? localTimeZone = null) : TimeProvider
{
    private readonly Lock _gate = new();
    private readonly List<PendingTimer> _pending = [];
    private readonly List<TimeSpan> _created = [];
    private readonly List<(TimeSpan Duration, TaskCompletionSource<TimeSpan> Created)> _waiters = [];
    private int _claimed;
    private DateTimeOffset _now = now;

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
            return _now;
    }

    public override TimeZoneInfo LocalTimeZone => localTimeZone ?? TimeZoneInfo.Utc;

    /// <summary>Moves the clock forward; no timer fires.</summary>
    public void Advance(TimeSpan by)
    {
        lock (_gate)
            _now += by;
    }

    /// <summary>Moves the clock forward and fires every timer now due, earliest first.</summary>
    public void Elapse(TimeSpan by)
    {
        lock (_gate)
            _now += by;
        while (true)
        {
            PendingTimer? due;
            lock (_gate)
            {
                due = _pending.Where(timer => timer.Due <= _now).OrderBy(timer => timer.Due).FirstOrDefault();
                if (due is not null)
                    _pending.Remove(due);
            }
            if (due is null)
                return;
            due.Fire();
        }
    }

    /// <summary>
    /// Waits for the next timer of <paramref name="duration"/> the code under test creates, and claims it: the next call
    /// looks only at timers created after it. Attempt timeouts and pauses are told apart by their lengths, which is
    /// why a background request that creates timers of its own does not shift what a test waits for.
    /// </summary>
    public Task<TimeSpan> NextTimerAsync(TimeSpan duration)
    {
        lock (_gate)
        {
            for (var i = _claimed; i < _created.Count; i++)
            {
                if (_created[i] == duration)
                {
                    _claimed = i + 1;
                    return Task.FromResult(duration);
                }
            }
            var created = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Add((duration, created));
            return created.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        if (period != Timeout.InfiniteTimeSpan)
            throw new NotSupportedException("Test timers fire once.");
        lock (_gate)
        {
            var timer = new PendingTimer(this, callback, state);
            if (dueTime == Timeout.InfiniteTimeSpan)
                return timer;
            timer.Due = _now + dueTime;
            _pending.Add(timer);
            _created.Add(dueTime);
            var waiter = _waiters.FirstOrDefault(candidate => candidate.Duration == dueTime);
            if (waiter.Created is not null)
            {
                _waiters.Remove(waiter);
                _claimed = _created.Count;
                waiter.Created.SetResult(dueTime);
            }
            return timer;
        }
    }

    private void Forget(PendingTimer timer)
    {
        lock (_gate)
            _pending.Remove(timer);
    }

    /// <summary>Schedules <paramref name="timer"/> again; an infinite due time stops it.</summary>
    private void Reschedule(PendingTimer timer, TimeSpan dueTime)
    {
        lock (_gate)
        {
            _pending.Remove(timer);
            if (dueTime == Timeout.InfiniteTimeSpan)
                return;
            timer.Due = _now + dueTime;
            _pending.Add(timer);
        }
    }

    private sealed class PendingTimer(FixedTime clock, TimerCallback callback, object? state) : ITimer
    {
        public DateTimeOffset Due { get; set; }

        public void Fire() => callback(state);

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            if (period != Timeout.InfiniteTimeSpan)
                throw new NotSupportedException("Test timers fire once.");
            clock.Reschedule(this, dueTime);
            return true;
        }

        public void Dispose() => clock.Forget(this);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
