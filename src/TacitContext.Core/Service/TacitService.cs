using Microsoft.Extensions.Logging;
using TacitContext.Core.Git;
using TacitContext.Core.Injection;
using TacitContext.Core.Models;
using TacitContext.Core.Search;
using TacitContext.Core.Settings;
using TacitContext.Core.Sync;
using TacitContext.Core.Transcripts;
using TacitContext.Core.Writing;

namespace TacitContext.Core.Service;

/// <summary>Result of clearing captured raw transcripts for this machine.</summary>
internal sealed record RawClearResult(int Removed, string Scope);

/// <summary>Which repositories `tacit sync` covers.</summary>
internal enum SyncTarget
{
    All,
    Context,
    Raw,
}

/// <summary>
/// The v2 service of one machine: the index, the writes and searches of the main session, the managed blocks, the two
/// repositories and their syncs, and the background work around them. Every change to context/ (a write, a hand edit, a
/// pull) brings the index and the managed blocks up to date; writes and hand edits are pushed soon after; both
/// repositories are pulled every pullMinutes and sessions are captured every scanMinutes.
/// </summary>
internal sealed partial class TacitService : IAsyncDisposable
{
    /// <summary>How long context/ must stay quiet before hand edits are committed.</summary>
    public static readonly TimeSpan HandEditDelay = TimeSpan.FromSeconds(5);

    private readonly TacitSettings _settings;
    private readonly ILogger _logger;
    private readonly bool _managed;
    private readonly WriteJournal _journal;
    private readonly CancellationTokenSource _stopping = new();
    private readonly List<ITimer> _timers = [];
    private readonly ITimer _handEditTimer;
    private readonly Background _contextChanged;
    private readonly Background _handEdits;
    private readonly Background _pushContext;
    private readonly Background _pushRaw;
    private readonly Background _pull;
    private readonly Background _scan;
    private readonly Background _vectors;
    private readonly TimeProvider _time;
    private readonly ContextInjector _injector;
    private readonly TranscriptCollector _collector;
    private FileSystemWatcher? _watcher;
    private int _appliedGeneration;
    private volatile RestartSnapshot _restart = new(0, null);

    private sealed record RestartSnapshot(int Generation, string? Problem);

    public TacitService(TacitSettings settings, TimeProvider time, ILogger logger, Embed embed, Decide decide, bool managed = false)
    {
        _settings = settings;
        _time = time;
        _logger = logger;
        _managed = managed;
        _injector = new ContextInjector(settings.ContextPath, settings.Machine.Name, settings.Machine.Description,
            settings.Clients.Select(client => new ContextClient(client.Name, client.ContextFile)).ToList());
        _collector = new TranscriptCollector(settings.RawPath, settings.StatePath, settings.Machine.Name,
            TimeSpan.FromMinutes(settings.IdleMinutes), time, logger);
        // Built last of what holds a resource: an argument refused above leaves no open database behind.
        Index = new SearchIndex(settings.IndexPath, settings.ContextPath, settings.RawPath, settings.Embedding?.Model);
        _journal = new WriteJournal(Path.Combine(settings.StatePath, "journal-context.json"), logger);
        Context = new RepoSync("context", settings.ContextPath, settings.StatePath, logger, _journal, ReplayAsync, OnContextPulled);
        Raw = new RepoSync("raw", settings.RawPath, settings.StatePath, logger, pulled: OnRawPulled);
        Writes = new ContextWrites(settings.ContextPath, settings.Machine.Name, time,
            new WriteHooks((write, ct) => Context.WriteAsync(write, ct), OnCommitted));
        Search = new ContextSearch(
            Index,
            embed,
            decide,
            settings.AbstainThreshold,
            time,
            settings.Embedding?.QueryPrefix,
            hasEmbedding: settings.Embedding is not null,
            hasDecision: settings.Decision is not null);
        Reads = new ContextReads(settings.ContextPath, settings.RawPath, settings.Machine.Name, settings.Clients.Select(client => client.Name).ToList(), Index, time);

        _vectors = new Background("Embedding", logger,
            () => settings.Embedding is null ? Task.CompletedTask : Index.FillVectorsAsync(embed.Invoke, _stopping.Token));
        _contextChanged = new Background("Refreshing after a change to context/", logger, OnContextChangedAsync);
        _pushContext = new Background("Syncing context/", logger, () => Context.SyncAsync(manual: false, _stopping.Token));
        _pushRaw = new Background("Syncing raw/", logger, () => Raw.SyncAsync(manual: false, _stopping.Token));
        _handEdits = new Background("Committing hand edits", logger, CommitHandEditsAsync);
        _pull = new Background("Pulling", logger, PullAsync);
        _scan = new Background("Capturing sessions", logger, () => ScanAsync(dryRun: false, _stopping.Token));
        _handEditTimer = time.CreateTimer(_ => _handEdits.Request(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public SearchIndex Index { get; }

    public ContextWrites Writes { get; }

    public ContextSearch Search { get; }

    public RepoSync Context { get; }

    public RepoSync Raw { get; }

    public ContextReads Reads { get; }

    /// <summary>Why only 127.0.0.1 is listened on, when the other addresses could not be; the host sets it.</summary>
    public string? ListenerProblem { get; set; }

    /// <summary>Records the initial state of this service instance before its listener accepts traffic.</summary>
    public void SetRestartState(int appliedGeneration, int generation, string? problem = null)
    {
        Volatile.Write(ref _appliedGeneration, appliedGeneration);
        _restart = new RestartSnapshot(generation, problem);
    }

    /// <summary>Atomically records a rolled-back restart attempt on the still-running service.</summary>
    public void RecordRestartRollback(int generation, string problem) =>
        _restart = new RestartSnapshot(generation, problem);

    /// <summary>
    /// Marks that a new restart has been accepted: clears any earlier problem and resets the reported generation
    /// back to the last applied generation so a poller waiting on an earlier rollback cannot misread the cleared
    /// problem as a successful restart.
    /// </summary>
    public void BeginRestart() =>
        _restart = new RestartSnapshot(Volatile.Read(ref _appliedGeneration), null);

    /// <summary>How many results a search returns when it does not say.</summary>
    public int TopK => _settings.TopK;

    /// <summary>Indexes everything again from the files, then fills missing vectors in the background.</summary>
    public (int Pages, int Transcripts) Reindex()
    {
        var counts = Index.Rebuild();
        _vectors.Request();
        return counts;
    }

    /// <summary>
    /// The models of the settings, called through the shared client with its short retries. Unconfigured models return
    /// null and <see cref="ContextSearch"/> falls back with explicit not-configured notes without calling them.
    /// </summary>
    public static (Embed Embed, Decide Decide) Models(TacitSettings settings, HttpClient http, TimeProvider time, ILogger logger)
    {
        var client = new ModelClient(http, time, logger);
        Embed embed = settings.Embedding is { } embedding ? new EmbeddingModel(client, embedding).EmbedAsync : (_, _) => Task.FromResult<float[][]?>(null);
        Decide decide = settings.Decision is { } decision
            ? new SystemOneDecisionModel(client, decision).ChooseAsync
            : (_, _, _, _) => Task.FromResult<IReadOnlyDictionary<string, double>?>(null);
        return (embed, decide);
    }

    /// <summary>
    /// Brings the index and the managed blocks up to date, then starts watching context/ and the timers. Both repositories
    /// must be git repositories (`tacit init` makes them).
    /// </summary>
    public void Start() => Start(watch: true);

    // Tests drive file changes through OnFileChanged instead of the watcher, whose events arrive on their own time.
    internal void Start(bool watch)
    {
        foreach (var path in new[] { _settings.ContextPath, _settings.RawPath })
            if (!new GitCli(path).IsRepositoryRoot())
                throw new TacitException(TacitError.NotInitialized, $"{path} is not a git repository. Run `tacit init` first.");

        Index.SyncAll();
        Refresh();
        _vectors.Request();
        if (watch)
            _watcher = Watch(_settings.ContextPath);
        Every(_settings.PullMinutes, _pull);
        Every(_settings.ScanMinutes, _scan);
        _pull.Request();
        // Sessions already on disk are captured now, not a scan period after every start.
        if (_settings.ScanMinutes > 0)
            _scan.Request();
    }

    /// <summary>Syncs now, as `tacit sync` asks: a pause the user resolved with git is cleared.</summary>
    public async Task<IReadOnlyList<RepoStatus>> SyncAsync(SyncTarget target, CancellationToken cancellationToken)
    {
        var repos = target switch
        {
            SyncTarget.Context => new[] { Context },
            SyncTarget.Raw => [Raw],
            _ => [Context, Raw],
        };
        var statuses = new List<RepoStatus>();
        foreach (var repo in repos)
            statuses.Add(await repo.SyncAsync(manual: true, cancellationToken));
        return statuses;
    }

    /// <summary>Captures client sessions into raw/ and synchronously indexes them; a dry run only counts.</summary>
    public async Task<TranscriptScan> ScanAsync(
        bool dryRun, CancellationToken cancellationToken, bool force = false, bool rescan = false, string? client = null)
    {
        List<TranscriptSource> sources;
        if (client is not null)
        {
            if (string.IsNullOrWhiteSpace(client))
                throw new TacitException(TacitError.RequestInvalid, "client must not be blank.");
            var trimmed = client.Trim();
            var match = _settings.Clients.FirstOrDefault(item => string.Equals(item.Name, trimmed, StringComparison.Ordinal));
            if (match is not { Capture.Count: > 0 })
                throw new TacitException(TacitError.RequestInvalid, $"Client \"{trimmed}\" is not configured with a capture plugin.");
            sources = [new TranscriptSource(match.Name, match.Capture)];
        }
        else
        {
            sources = _settings.Clients
                .Where(item => item.Capture is { Count: > 0 })
                .Select(item => new TranscriptSource(item.Name, item.Capture!))
                .ToList();
        }

        if (dryRun)
            return await _collector.ScanAsync(sources, dryRun: true, cancellationToken, force, rescan);
        var scan = await Raw.WriteAsync(() => _collector.ScanAsync(sources, dryRun: false, cancellationToken, force, rescan), cancellationToken);
        if (scan.Added + scan.Updated > 0)
        {
            Index.SyncLayer(Layers.Raw);
            _vectors.Request();
            _pushRaw.Request();
        }
        return scan;
    }

    public async ValueTask DisposeAsync()
    {
        _watcher?.Dispose();
        _handEditTimer.Dispose();
        foreach (var timer in _timers)
            timer.Dispose();
        foreach (var work in AllWork)
            work.Close();
        await _stopping.CancelAsync();
        await IdleAsync();
        Index.Dispose();
        _stopping.Dispose();
    }

    /// <summary>Waits until no background work is queued or running, including work queued by other work.</summary>
    internal async Task IdleAsync()
    {
        while (AllWork.Select(work => work.Completion).Where(task => !task.IsCompleted).ToList() is { Count: > 0 } running)
            await Task.WhenAll(running);
    }

    private Background[] AllWork => [_handEdits, _contextChanged, _pushContext, _pushRaw, _pull, _scan, _vectors];

    private Task<(WriteResult Result, string? Commit)> ReplayAsync(WriteOp op, CancellationToken cancellationToken) =>
        Writes.ReplayAsync(op, cancellationToken);

    private Task OnContextChangedAsync()
    {
        Index.SyncLayer(Layers.Page);
        Refresh();
        _vectors.Request();
        return Task.CompletedTask;
    }

    private async Task CommitHandEditsAsync()
    {
        // The index and blocks follow the files on disk; they need not wait for git, nor for git to succeed.
        _contextChanged.Request();
        if (await Context.CommitHandEditsAsync(_stopping.Token))
            _pushContext.Request();
    }

    private async Task PullAsync()
    {
        await Context.SyncAsync(manual: false, _stopping.Token);
        await Raw.SyncAsync(manual: false, _stopping.Token);
    }

    // Under the sync lock: refresh page index so searches immediately see pulled pages.
    private void OnContextPulled()
    {
        Index.SyncLayer(Layers.Page);
        _contextChanged.Request();
    }

    private void OnRawPulled()
    {
        Index.SyncLayer(Layers.Raw);
        _vectors.Request();
    }

    // Runs under the write lock; the push it asks for waits for that lock, so it follows the write.
    private void OnCommitted(WriteOp op)
    {
        _journal.Add(op);
        _contextChanged.Request();
        _pushContext.Request();
    }

    private void Refresh()
    {
        var result = _injector.Refresh();
        foreach (var file in result.Failed)
            _logger.LogWarning("The managed block of {File} was not updated: its markers are broken or it is not UTF-8.", file);
    }

    private void Every(int minutes, Background work)
    {
        if (minutes <= 0)
            return;
        // A one-shot timer armed again on each tick, so ticks never pile up behind slow work.
        var period = TimeSpan.FromMinutes(minutes);
        ITimer? timer = null;
        timer = _time.CreateTimer(_ =>
        {
            work.Request();
            try
            {
                timer?.Change(period, Timeout.InfiniteTimeSpan);
            }
            catch (ObjectDisposedException)
            {
                // Stopping.
            }
        }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        timer.Change(period, Timeout.InfiniteTimeSpan);
        _timers.Add(timer);
    }

    private FileSystemWatcher Watch(string path)
    {
        var watcher = new FileSystemWatcher(path) { IncludeSubdirectories = true, InternalBufferSize = 64 * 1024 };
        try
        {
            FileSystemEventHandler changed = (_, e) => OnFileChanged(e.FullPath);
            watcher.Changed += changed;
            watcher.Created += changed;
            watcher.Deleted += changed;
            watcher.Renamed += (_, e) => OnFileChanged(e.FullPath);
            watcher.Error += (_, _) => DelayHandEdits();
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch
        {
            watcher.Dispose();
            throw;
        }
    }

    internal void OnFileChanged(string fullPath)
    {
        var relative = Path.GetRelativePath(_settings.ContextPath, fullPath).Replace('\\', '/');
        if (relative == ".git" || relative.StartsWith(".git/", StringComparison.Ordinal))
            return;
        DelayHandEdits();
    }

    // Each change starts the wait again, so a burst of saves is committed once.
    private void DelayHandEdits()
    {
        try
        {
            _handEditTimer.Change(HandEditDelay, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
            // Stopping.
        }
    }

    /// <summary>
    /// Background work run one at a time. A request while a run waits to start joins it; a request during a run queues
    /// one more, so a change made while it ran is not missed. Failures are logged, never thrown.
    /// </summary>
    private sealed class Background(string what, ILogger logger, Func<Task> work)
    {
        private readonly Lock _gate = new();
        private Task _tail = Task.CompletedTask;
        private bool _waiting;
        private bool _closed;

        public Task Completion
        {
            get
            {
                lock (_gate)
                    return _tail;
            }
        }

        public void Request()
        {
            lock (_gate)
            {
                if (_waiting || _closed)
                    return;
                _waiting = true;
                _tail = _tail.ContinueWith(_ => RunAsync(), TaskScheduler.Default).Unwrap();
            }
        }

        public void Close()
        {
            lock (_gate)
                _closed = true;
        }

        private async Task RunAsync()
        {
            lock (_gate)
                _waiting = false;
            try
            {
                await work();
            }
            catch (OperationCanceledException)
            {
                // Stopping.
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                logger.LogWarning(e, "{Work} failed: {Message}", what, e.Message);
            }
        }
    }
}
