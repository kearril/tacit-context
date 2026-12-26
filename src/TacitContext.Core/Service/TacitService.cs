using Microsoft.Extensions.Logging;
using TacitContext.Core.Configuration;
using TacitContext.Core.Documents;
using TacitContext.Core.Git;
using TacitContext.Core.Injection;
using TacitContext.Core.Logging;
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
internal sealed class TacitService : IAsyncDisposable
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
        Search = new ContextSearch(Index, embed, decide, settings.AbstainThreshold, time, settings.Embedding?.QueryPrefix);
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

    /// <summary>
    /// Refuses a search while a model is not configured: without both, search would silently degrade below the standard
    /// it is built for. A configured model that does not answer is another matter, handled per call.
    /// </summary>
    public void RequireModels()
    {
        var missing = new[] { (_settings.Embedding, ModelRole.Embedding), (_settings.Decision, ModelRole.Decision) }
            .Where(model => model.Item1 is null)
            .Select(model => ModelRoles.Name(model.Item2))
            .ToList();
        if (missing.Count > 0)
            throw new TacitException(TacitError.ModelsNotConfigured,
                $"Not available: the {string.Join(" and ", missing)} model{(missing.Count == 1 ? " is" : "s are")} not configured. "
                + "Configure them in config.yaml (or on the web settings page), then run `tacit restart`. "
                + "For model-free lookup, use `tacit page list --verbose` or `tacit raw find`.");
    }

    /// <summary>How many results a search returns when it does not say.</summary>
    public int TopK => _settings.TopK;

    public TacitStatus Status()
    {
        var restart = _restart;
        var pagesDir = Path.Combine(_settings.ContextPath, "pages");
        var pages = Directory.Exists(pagesDir)
            ? Directory.EnumerateFiles(pagesDir, "*.md").Count(file => Markdown.IsSlug(Path.GetFileNameWithoutExtension(file)))
            : 0;
        var workstreams = Reads.Workstreams();
        var localTranscripts = 0;
        var totalTranscripts = 0;
        if (Directory.Exists(_settings.RawPath))
        {
            var machinePrefix = Path.TrimEndingDirectorySeparator(Path.Combine(_settings.RawPath, _settings.Machine.Name)) + Path.DirectorySeparatorChar;
            var pathComparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            foreach (var file in Directory.EnumerateFiles(_settings.RawPath, "*.jsonl", SearchOption.AllDirectories))
            {
                totalTranscripts++;
                if (file.StartsWith(machinePrefix, pathComparison))
                    localTranscripts++;
            }
        }
        var (embeddedChunks, totalChunks) = Index.ChunkStats();
        var captureRuns = _collector.Marks.ReadRuns();
        return new TacitStatus(
            ProductVersion.Current,
            new TacitFiles(
                _settings.TacitHome, SettingsLoader.PathOf(_settings.TacitHome), ServiceLogFiles.DirectoryOf(_settings.TacitHome)),
            _settings.Machine.Name,
            _settings.Machine.Description,
            [Context.Status, Raw.Status],
            ModelStatusOf(_settings.Embedding),
            ModelStatusOf(_settings.Decision),
            localTranscripts,
            new ContextStatus(
                pages,
                workstreams.Count(workstream => workstream.Status == "active"),
                workstreams.Count,
                totalTranscripts,
                embeddedChunks,
                totalChunks),
            _settings.Clients.Select(client =>
            {
                var captured = client.Capture is { Count: > 0 };
                var capture = captured
                    ? (captureRuns.TryGetValue(client.Name, out var run) ? run : CaptureRunStatus.Empty)
                    : null;
                return new ClientStatus(client.Name, client.ContextFile, HasBlock(client.ContextFile), captured, capture);
            }).ToList(),
            _settings.ScanMinutes,
            ListenerProblem,
            RestartNeeded(),
            restart.Problem,
            restart.Generation,
            Environment.ProcessId,
            _managed);
    }

    private static ModelStatus? ModelStatusOf(ModelConfig? model) =>
        model is null ? null : new ModelStatus(model.Url.ToString(), model.Model, model.ApiKey?.Source);

    /// <summary>Whether saved settings wait for a restart: config.yaml differs from the text the service started from.</summary>
    public bool RestartNeeded()
    {
        try
        {
            return ContentHash.Of(SettingsLoader.Text(SettingsLoader.PathOf(_settings.TacitHome))) != _settings.ConfigHash;
        }
        catch (Exception e) when (e is IOException or TacitException)
        {
            return false;
        }
    }

    /// <summary>Indexes everything again from the files, then fills missing vectors in the background.</summary>
    public (int Pages, int Transcripts) Reindex()
    {
        var counts = Index.Rebuild();
        _vectors.Request();
        return counts;
    }

    private static bool HasBlock(string contextFile) =>
        File.Exists(contextFile) && TextFile.Read(contextFile)?.Text.Contains(ResidentBlock.BeginMarker, StringComparison.Ordinal) == true;

    /// <summary>
    /// The models of the settings, called through the shared client with its short retries. A model that is not
    /// configured is never called; nothing reaches it, as <see cref="RequireModels"/> refuses what would.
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

    /// <summary>
    /// Clears captured transcripts belonging strictly to this machine: one session by id, one client folder, or all of
    /// this machine's raw archives. Commits deletions to git, updates state/capture.db and synchronously updates the index.
    /// </summary>
    public async Task<RawClearResult> ClearRawAsync(string? id, string? client, CancellationToken cancellationToken)
    {
        if (id is not null && string.IsNullOrWhiteSpace(id))
            throw new TacitException(TacitError.RequestInvalid, "id must not be blank.");
        if (client is not null && string.IsNullOrWhiteSpace(client))
            throw new TacitException(TacitError.RequestInvalid, "client must not be blank.");
        var hasId = id is not null;
        var hasClient = client is not null;
        if (hasId && hasClient)
            throw new TacitException(TacitError.RequestInvalid, "Specify either id or client, not both.");

        if (hasId)
        {
            var resolution = Index.ResolveRawId(id!, _time.LocalTimeZone);
            var bare = resolution.Kind switch
            {
                RawIdResolutionKind.Found => resolution.CanonicalId!,
                RawIdResolutionKind.NotFound => throw new TacitException(TacitError.ContextNotFound, $"No transcript {id}."),
                RawIdResolutionKind.Ambiguous => throw new TacitException(TacitError.RawIdAmbiguous, SearchIndex.FormatAmbiguousIdMessage(id!, resolution.Candidates!)),
                _ => throw new TacitException(TacitError.RequestInvalid, $"\"{id}\" is not a valid transcript id (expected [raw:]machine/client/YYYY-MM/session or a hex prefix of at least 6 characters)."),
            };
            var parts = bare.Split('/');
            if (!string.Equals(parts[0], _settings.Machine.Name, StringComparison.Ordinal))
                throw new TacitException(TacitError.RequestInvalid, $"Cannot clear transcripts from machine \"{parts[0]}\"; only \"{_settings.Machine.Name}\" can be cleared here.");

            var relPath = bare + ".jsonl";
            var fullPath = Path.Combine(_settings.RawPath, relPath);
            await Raw.WriteAsync(async () =>
            {
                if (!File.Exists(fullPath))
                    throw new TacitException(TacitError.ContextNotFound, $"No transcript raw:{bare}.");
                File.Delete(fullPath);
                PruneEmptyDirectories(Path.GetDirectoryName(fullPath), _settings.RawPath);
                try
                {
                    await CommitRawDeletionAsync(relPath, $"raw: clear session {bare}");
                }
                finally
                {
                    _collector.Marks.ClearOutput(relPath);
                    Index.SyncLayer(Layers.Raw);
                }
                return 0;
            }, cancellationToken);
            _pushRaw.Request();
            return new RawClearResult(1, "session");
        }

        if (hasClient)
        {
            var trimmedClient = client!.Trim();
            if (!TranscriptCollector.SafeId().IsMatch(trimmedClient))
                throw new TacitException(TacitError.RequestInvalid, $"\"{client}\" is not a valid client name.");

            var relTarget = $"{_settings.Machine.Name}/{trimmedClient}";
            var removed = await Raw.WriteAsync(async () =>
            {
                var count = DeleteTranscriptsUnder(Path.Combine(_settings.RawPath, _settings.Machine.Name, trimmedClient));
                try
                {
                    await CommitRawDeletionAsync(relTarget, $"raw: clear {trimmedClient} sessions on {_settings.Machine.Name}");
                }
                finally
                {
                    _collector.Marks.DeleteClient(trimmedClient);
                    Index.SyncLayer(Layers.Raw);
                }
                return count;
            }, cancellationToken);
            if (removed > 0)
                _pushRaw.Request();
            return new RawClearResult(removed, "client");
        }

        var machineRemoved = await Raw.WriteAsync(async () =>
        {
            var count = DeleteTranscriptsUnder(Path.Combine(_settings.RawPath, _settings.Machine.Name));
            try
            {
                await CommitRawDeletionAsync(_settings.Machine.Name, $"raw: clear all sessions on {_settings.Machine.Name}");
            }
            finally
            {
                _collector.Marks.ClearAll();
                Index.SyncLayer(Layers.Raw);
            }
            return count;
        }, cancellationToken);
        if (machineRemoved > 0)
            _pushRaw.Request();
        return new RawClearResult(machineRemoved, "machine");
    }

    private int DeleteTranscriptsUnder(string folder)
    {
        if (!Directory.Exists(folder))
            return 0;
        var files = Directory.EnumerateFiles(folder, "*.jsonl", SearchOption.AllDirectories).ToList();
        foreach (var file in files)
        {
            File.Delete(file);
            PruneEmptyDirectories(Path.GetDirectoryName(file), _settings.RawPath);
        }
        PruneEmptyDirectories(folder, _settings.RawPath);
        return files.Count;
    }

    private static void PruneEmptyDirectories(string? directory, string root)
    {
        var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        while (directory is not null)
        {
            var currentFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            if (string.Equals(currentFull, rootFull, comparison) || !currentFull.StartsWith(rootFull + Path.DirectorySeparatorChar, comparison))
                break;
            if (!Directory.Exists(currentFull) || Directory.EnumerateFileSystemEntries(currentFull).Any())
                break;
            Directory.Delete(currentFull);
            directory = Path.GetDirectoryName(currentFull);
        }
    }

    private async Task CommitRawDeletionAsync(string target, string message)
    {
        var git = new GitCli(_settings.RawPath);
        if (!git.IsRepositoryRoot())
            return;
        var fullTarget = Path.Combine(_settings.RawPath, target);
        var tracked = await git.TryRunAsync(CancellationToken.None, "ls-files", "--", target);
        if (!File.Exists(fullTarget) && !Directory.Exists(fullTarget) && string.IsNullOrWhiteSpace(tracked.Output))
            return;
        await git.RunAsync(CancellationToken.None, "add", "-A", "--", target);
        if ((await git.TryRunAsync(CancellationToken.None, "diff", "--cached", "--quiet", "--", target)).ExitCode == 0)
            return;
        await git.RunAsync(CancellationToken.None, "commit", "--quiet", "-m", message, "--", target);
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
