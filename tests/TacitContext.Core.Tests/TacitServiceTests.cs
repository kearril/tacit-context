using Microsoft.Extensions.Logging.Abstractions;
using TacitContext.Core.Search;
using TacitContext.Core.Service;
using TacitContext.Core.Settings;
using TacitContext.Core.Sync;
using TacitContext.Core.Transcripts;

namespace TacitContext.Core.Tests;

public sealed class TacitServiceFixture : IDisposable
{
    private readonly TestHome _home = new();

    public TacitServiceFixture()
    {
        foreach (var repo in new[] { "context", "raw" })
        {
            var remote = RemotePath(repo);
            Directory.CreateDirectory(remote);
            TestHome.Git(remote, "init", "-q", "--bare", "-b", "main");
            var seed = _home.PathFor("seed-" + repo);
            Directory.CreateDirectory(seed);
            TestHome.Git(seed, "init", "-q", "-b", "main");
            File.WriteAllText(Path.Combine(seed, ".gitattributes"), "* text=auto eol=lf\n");
            if (repo == "context")
                File.WriteAllText(Path.Combine(seed, "persona.md"), "## Must\n- Answer in English.\n");
            TestHome.Git(seed, "add", ".");
            TestHome.Git(seed, "commit", "-q", "-m", "init");
            TestHome.Git(seed, "push", "-q", remote, "main");
            TestHome.Git(_home.PathFor("."), "clone", "-q", remote, TemplateClone(repo));
        }
    }

    public string RemotePath(string repo) => _home.PathFor(repo + ".git");

    public string TemplateClone(string repo) => _home.PathFor("template-" + repo);

    public void Dispose() => _home.Dispose();
}

public sealed class TacitServiceTests : IClassFixture<TacitServiceFixture>, IAsyncDisposable
{
    private readonly TacitServiceFixture _fixture;
    private readonly TestHome _home = new();
    private readonly List<TacitService> _services = [];

    public TacitServiceTests(TacitServiceFixture fixture)
    {
        _fixture = fixture;
        foreach (var repo in new[] { "context", "raw" })
            TestHome.CopyDirectory(_fixture.RemotePath(repo), _home.PathFor(repo + ".git"));
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var service in _services)
            await service.DisposeAsync();
        _home.Dispose();
    }

    private string Sessions => _home.PathFor("sessions");

    private TacitSettings Settings(string machine, bool cloned = true)
    {
        var home = _home.PathFor(machine);
        if (cloned)
            foreach (var repo in new[] { "context", "raw" })
                TestHome.CopyGitRepo(_fixture.TemplateClone(repo), Path.Combine(home, repo), _fixture.RemotePath(repo), _home.PathFor(repo + ".git"));
        return new TacitSettings
        {
            TacitHome = home,
            ConfigHash = "",
            Port = 18990,
            Machine = new MachineConfig(machine, null),
            ContextPath = Path.Combine(home, "context"),
            RawPath = Path.Combine(home, "raw"),
            ScanMinutes = 60,
            IdleMinutes = 5,
            PullMinutes = 30,
            Clients = [new ClientSettings("claude", Path.Combine(home, "CLAUDE.md"), [TestHome.PythonExecutable, TestHome.RepoPlugin("claude.py"), "--sessions-dir", Sessions])],
            Embedding = new ModelConfig(new Uri("http://localhost:9/v1"), "stub", null, ModelProvider.Generic),
            Decision = new ModelConfig(new Uri("http://localhost:9/v1"), "stub", null, ModelProvider.Generic),
            TopK = 5,
            AbstainThreshold = 0.85,
        };
    }

    private TacitService Start(string machine, bool watch = false)
    {
        var service = Create(Settings(machine));
        service.Start(watch);
        return service;
    }

    private TacitService Create(TacitSettings settings)
    {
        var service = new TacitService(settings, _home.Clock, NullLogger.Instance,
            (_, _) => Task.FromResult<float[][]?>(null), (_, _, _, _) => Task.FromResult<IReadOnlyDictionary<string, double>?>(null));
        _services.Add(service);
        return service;
    }

    private string Remote(string repo, params string[] args) => TestHome.Git(_home.PathFor(repo + ".git"), args);

    [Fact]
    public void Start_refuses_repositories_that_are_not_initialized()
    {
        var settings = Settings("box-a", cloned: false);
        Directory.CreateDirectory(settings.ContextPath);
        var service = Create(settings);

        var refused = Assert.Throws<TacitException>(service.Start);

        Assert.Equal(TacitError.NotInitialized, refused.Error);
    }

    [Fact]
    public async Task Start_renders_the_blocks_and_workstream_status_update_is_pushed_and_rendered()
    {
        var service = Start("box-a");
        Assert.Contains("Answer in English.", File.ReadAllText(Path.Combine(_home.PathFor("box-a"), "CLAUDE.md")), StringComparison.Ordinal);

        var wsPath = Path.Combine(_home.PathFor("box-a"), "context", "workstreams", "my-app.md");
        Directory.CreateDirectory(Path.GetDirectoryName(wsPath)!);
        File.WriteAllText(wsPath, "---\nstatus: active\nsummary: Cache move\n---\n\n## State\nMoving the cache.\n");
        service.OnFileChanged(wsPath);
        _home.Clock.Elapse(TacitService.HandEditDelay);
        await service.IdleAsync();

        Assert.Equal("manual: workstreams/my-app.md", Remote("context", "log", "-1", "--format=%s").Trim());
        Assert.Contains("- my-app: Cache move", File.ReadAllText(Path.Combine(_home.PathFor("box-a"), "CLAUDE.md")), StringComparison.Ordinal);
        Assert.Equal(0, service.Context.Status.Ahead);

        var updated = await service.UpdateWorkstreamStatusAsync("my-app", "paused", CancellationToken.None);
        await service.IdleAsync();

        Assert.Equal("paused", updated.Status);
        Assert.Equal("workstream: my-app status -> paused", Remote("context", "log", "-1", "--format=%s").Trim());
        Assert.DoesNotContain("my-app", File.ReadAllText(Path.Combine(_home.PathFor("box-a"), "CLAUDE.md")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_hand_edit_is_committed_once_after_the_quiet_period_and_page_edits_skip_blocks_and_embedding()
    {
        var embedCalls = 0;
        var settings = Settings("box-a");
        var service = new TacitService(settings, _home.Clock, NullLogger.Instance,
            (texts, _) =>
            {
                Interlocked.Increment(ref embedCalls);
                return Task.FromResult<float[][]?>(texts.Select(_ => new float[] { 1, 0, 0 }).ToArray());
            },
            (_, _, _, _) => Task.FromResult<IReadOnlyDictionary<string, double>?>(null));
        _services.Add(service);
        service.Start(watch: false);
        await service.IdleAsync();

        var persona = Path.Combine(settings.ContextPath, "persona.md");
        File.WriteAllText(persona, "## Must\n- Answer in French.\n");

        service.OnFileChanged(persona);
        _home.Clock.Elapse(TimeSpan.FromSeconds(3));
        service.OnFileChanged(persona);
        _home.Clock.Elapse(TimeSpan.FromSeconds(3));
        await service.IdleAsync();
        Assert.Equal("init", Remote("context", "log", "-1", "--format=%s").Trim());

        _home.Clock.Elapse(TimeSpan.FromSeconds(2));
        await service.IdleAsync();

        Assert.Equal("manual: persona.md", Remote("context", "log", "-1", "--format=%s").Trim());
        var blockPath = Path.Combine(_home.PathFor("box-a"), "CLAUDE.md");
        Assert.Contains("Answer in French.", File.ReadAllText(blockPath), StringComparison.Ordinal);
        var blockStampBefore = File.GetLastWriteTimeUtc(blockPath);
        var embedBefore = Volatile.Read(ref embedCalls);

        // Editing a page commits and pushes, but neither rewrites managed blocks nor calls the embedding model.
        var pagePath = Path.Combine(settings.ContextPath, "pages", "cache.md");
        Directory.CreateDirectory(Path.GetDirectoryName(pagePath)!);
        File.WriteAllText(pagePath, "---\ntitle: Cache\nsummary: Valkey cache\nupdated: 2026-11-01\n---\n\nUse Valkey.\n");
        service.OnFileChanged(pagePath);
        _home.Clock.Elapse(TacitService.HandEditDelay);
        await service.IdleAsync();

        Assert.Equal("manual: pages/cache.md", Remote("context", "log", "-1", "--format=%s").Trim());
        Assert.Equal(blockStampBefore, File.GetLastWriteTimeUtc(blockPath));
        Assert.Equal(embedBefore, Volatile.Read(ref embedCalls));
        Assert.Equal(1, service.Status().Context.Pages);
    }

    [Fact]
    public async Task The_pull_timer_brings_in_pages_of_another_machine()
    {
        var a = Start("box-a");
        var b = Start("box-b");
        await a.IdleAsync();
        await b.IdleAsync();
        var pagePath = Path.Combine(_home.PathFor("box-a"), "context", "pages", "cache.md");
        Directory.CreateDirectory(Path.GetDirectoryName(pagePath)!);
        File.WriteAllText(pagePath, "---\ntitle: Cache\nsummary: Valkey cache\nupdated: 2026-11-01\n---\n\nUse Valkey for the cache.\n");
        a.OnFileChanged(pagePath);
        _home.Clock.Elapse(TacitService.HandEditDelay);
        await a.IdleAsync();
        Assert.Empty(b.Reads.Pages());

        _home.Clock.Elapse(TimeSpan.FromMinutes(30));
        await b.IdleAsync();

        Assert.Single(b.Reads.Pages());
    }

    [Fact]
    public async Task Scans_capture_sessions_into_raw_and_push_them()
    {
        var service = Start("box-a");
        var session = Path.Combine(Sessions, "my-app", "s1.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(session)!);
        File.WriteAllText(session,
            """{"type":"user","timestamp":"2026-10-30T09:00:00Z","message":{"role":"user","content":"Why does the cache miss on warm requests?"}}""" + "\n"
            + """{"type":"assistant","timestamp":"2026-10-30T09:00:05Z","message":{"role":"assistant","content":"The cache key includes a volatile header."}}""" + "\n");
        File.SetLastWriteTimeUtc(session, DateTime.UtcNow.AddMinutes(-10));

        _home.Clock.Elapse(TimeSpan.FromMinutes(60));
        await service.IdleAsync();

        Assert.StartsWith("raw: capture sessions on box-a", Remote("raw", "log", "-1", "--format=%s"), StringComparison.Ordinal);
        var hits = service.Index.SearchRaw("cache miss", null, new RawFilter());
        Assert.NotEmpty(hits);
        Assert.Equal(RepoState.Synced, service.Raw.Status.State);
    }

    [Fact]
    public async Task Sync_now_covers_the_repositories_asked_for()
    {
        var service = Start("box-a");
        await service.IdleAsync();

        var context = await service.SyncAsync(SyncTarget.Context, CancellationToken.None);
        var all = await service.SyncAsync(SyncTarget.All, CancellationToken.None);

        Assert.Equal(["context"], context.Select(status => status.Repo));
        Assert.Equal(["context", "raw"], all.Select(status => status.Repo));
        Assert.All(all, status => Assert.Equal(RepoState.Synced, status.State));
    }

    [Fact]
    public async Task The_watcher_sees_hand_edits()
    {
        var service = Start("box-a", watch: true);
        File.WriteAllText(Path.Combine(_home.PathFor("box-a"), "context", "persona.md"), "## Must\n- Answer in French.\n");

        // The watcher's events arrive on their own thread; move the clock past the quiet period until they did.
        for (var tries = 0; tries < 50 && Remote("context", "log", "-1", "--format=%s").Trim() != "manual: persona.md"; tries++)
        {
            await Task.Delay(100);
            _home.Clock.Elapse(TacitService.HandEditDelay);
            await service.IdleAsync();
        }

        Assert.Equal("manual: persona.md", Remote("context", "log", "-1", "--format=%s").Trim());
    }

    private void WriteSession(string name, string text)
    {
        var session = Path.Combine(Sessions, "my-app", name + ".jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(session)!);
        File.WriteAllText(session,
            $$$"""{"type":"user","timestamp":"2026-10-30T09:00:00Z","message":{"role":"user","content":"{{{text}}}"}}""" + "\n"
            + """{"type":"assistant","timestamp":"2026-10-30T09:00:05Z","message":{"role":"assistant","content":"Checked the cache configuration and found the mismatch."}}""" + "\n");
        File.SetLastWriteTimeUtc(session, DateTime.UtcNow.AddMinutes(-10));
    }

    [Fact]
    public async Task Start_captures_sessions_already_on_disk()
    {
        WriteSession("s1", "Why does the cache miss?");

        var service = Start("box-a");
        await service.IdleAsync();

        Assert.NotEmpty(service.Index.SearchRaw("cache miss", null, new RawFilter()));
    }

    [Fact]
    public async Task Transcripts_pulled_before_a_scan_are_indexed()
    {
        WriteSession("s1", "Why does the cache miss?");
        var b = Start("box-b");
        await b.IdleAsync();
        File.Delete(Path.Combine(Sessions, "my-app", "s1.jsonl"));
        var a = Start("box-a");
        await a.IdleAsync();
        // B pushed first, so A's start pulled it already.
        Assert.NotEmpty(a.Index.SearchRaw("cache miss", null, new RawFilter()));

        WriteSession("s2", "Where is the queue config?");
        await b.ScanAsync(dryRun: false, CancellationToken.None);
        await b.IdleAsync();
        File.Delete(Path.Combine(Sessions, "my-app", "s2.jsonl"));

        await a.ScanAsync(dryRun: false, CancellationToken.None);
        await a.IdleAsync();

        Assert.NotEmpty(a.Index.SearchRaw("queue config", null, new RawFilter()));
    }

    [Fact]
    public async Task Editor_leftovers_are_not_committed()
    {
        var service = Start("box-a");
        await service.IdleAsync();
        var context = Path.Combine(_home.PathFor("box-a"), "context");
        File.WriteAllText(Path.Combine(context, ".persona.md.swp"), "unsaved");
        File.WriteAllText(Path.Combine(context, "persona.md~"), "backup");

        service.OnFileChanged(Path.Combine(context, ".persona.md.swp"));
        _home.Clock.Elapse(TacitService.HandEditDelay);
        await service.IdleAsync();

        Assert.Equal("init", Remote("context", "log", "-1", "--format=%s").Trim());
    }

    [Theory]
    [InlineData(false, false, true, true)]
    [InlineData(true, false, false, true)]
    [InlineData(false, true, true, false)]
    public async Task Search_falls_back_gracefully_according_to_configured_models(
        bool hasEmbedding, bool hasDecision, bool expectEmbedNote, bool expectDecisionNote)
    {
        var baseSettings = Settings("box-a");
        var settings = baseSettings with
        {
            Embedding = hasEmbedding ? baseSettings.Embedding : null,
            Decision = hasDecision ? baseSettings.Decision : null,
        };
        var rawPath = Path.Combine(settings.RawPath, "box-a", "claude", "2026-11", "s1.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(rawPath)!);
        File.WriteAllText(rawPath, """{"ts":"2026-11-01T09:00:00Z","role":"user","text":"Use Valkey for cache."}""" + "\n");

        var embedCalls = 0;
        var decideCalls = 0;
        Task<float[][]?> EmbedStub(IReadOnlyList<string> texts, CancellationToken _) =>
            Task.FromResult<float[][]?>(texts.Select(_ => new float[] { 1, 0, 0 }).ToArray());
        await using var service = new TacitService(
            settings,
            _home.Clock,
            NullLogger.Instance,
            (texts, ct) =>
            {
                embedCalls++;
                return EmbedStub(texts, ct);
            },
            (_, _, options, _) =>
            {
                decideCalls++;
                var probs = options.Keys.ToDictionary(k => k, _ => 0.0);
                probs["none"] = 0.05;
                probs["o1"] = 0.95;
                return Task.FromResult<IReadOnlyDictionary<string, double>?>(probs);
            });
        service.Index.Sync();
        if (hasEmbedding)
            await service.Index.FillVectorsAsync(EmbedStub, CancellationToken.None);

        var rawAnswer = await service.Search.SearchRawAsync("Valkey", 5, CancellationToken.None);

        Assert.Single(rawAnswer.Items);
        Assert.Equal(hasEmbedding ? 1 : 0, embedCalls);
        Assert.Equal(hasDecision ? 1 : 0, decideCalls);

        Assert.Equal(expectEmbedNote, rawAnswer.Notes.Contains(RawSearch.FullTextOnlyNotConfigured));
        Assert.Equal(expectDecisionNote, rawAnswer.Notes.Contains(RawSearch.UnrankedNotConfigured));
        Assert.DoesNotContain(RawSearch.FullTextOnly, rawAnswer.Notes);
        Assert.DoesNotContain(RawSearch.Unranked, rawAnswer.Notes);
        Assert.Equal(hasDecision, rawAnswer.Items[0].Probability.HasValue);

        if (hasEmbedding)
        {
            var vectorRaw = await service.Search.SearchRawAsync("semanticprobe", 5, CancellationToken.None);

            Assert.Single(vectorRaw.Items);
            Assert.Equal(2, embedCalls);
            Assert.Equal(expectDecisionNote, vectorRaw.Notes.Contains(RawSearch.UnrankedNotConfigured));
            Assert.DoesNotContain(RawSearch.FullTextOnlyNotConfigured, vectorRaw.Notes);
            Assert.DoesNotContain(RawSearch.FullTextOnly, vectorRaw.Notes);
            Assert.Equal(hasDecision, vectorRaw.Items[0].Probability.HasValue);
        }
    }

    [Fact]
    public async Task Reindex_rebuilds_cache_db_without_touching_capture_db()
    {
        WriteSession("s1", "Verify reindex leaves capture.db intact.");
        var service = Start("box-a");
        await service.IdleAsync();

        var captureDb = Path.Combine(_home.PathFor("box-a"), "state", "capture.db");
        Assert.True(File.Exists(captureDb));

        var transcripts = service.Reindex();
        Assert.Equal(1, transcripts);
        Assert.True(File.Exists(captureDb));

        // Subsequent normal scan does not re-add the already-marked session.
        var rescan = await service.ScanAsync(dryRun: false, CancellationToken.None);
        Assert.Equal((0, 0), (rescan.Added, rescan.Updated));
    }

    [Fact]
    public async Task Scan_and_clear_maintain_sync_index_and_machine_boundaries()
    {
        WriteSession("s1", "Cache invalidation bug on box-a.");
        var service = Start("box-a");
        await service.IdleAsync();

        // Seed an archive from another machine and sync index.
        var otherFile = Path.Combine(_home.PathFor("box-a"), "raw", "other-box", "claude", "2026-10", "foreign.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(otherFile)!);
        File.WriteAllText(otherFile, """{"ts":"2026-10-30T09:00:00.000Z","role":"user","text":"Foreign session"}""" + "\n");
        service.Index.Sync();

        // Scan --client rejects unknown client; dry-run --rescan leaves disk untouched.
        Assert.Equal(TacitError.RequestInvalid, (await Assert.ThrowsAsync<TacitException>(() =>
            service.ScanAsync(dryRun: true, CancellationToken.None, client: "missing"))).Error);

        // Remove source s1 and write s2; --rescan must NOT delete archived s1.
        File.Delete(Path.Combine(Sessions, "my-app", "s1.jsonl"));
        WriteSession("s2", "Fresh session s2 immediately visible in raw list.");
        var scan = await service.ScanAsync(dryRun: false, CancellationToken.None, rescan: true, client: "claude");
        Assert.Equal(1, scan.Added);
        // Synchronous index refresh: immediately visible without IdleAsync().
        Assert.Contains(service.Reads.RawSessions("box-a", "claude").Sessions, item => item.Id == "box-a/claude/2026-10/s2");
        Assert.Contains(service.Reads.RawSessions("box-a", "claude").Sessions, item => item.Id == "box-a/claude/2026-10/s1");

        // Clear rejects other machine, invalid client, blank id/client, and conflicting id+client.
        Assert.Equal(TacitError.RequestInvalid, (await Assert.ThrowsAsync<TacitException>(() =>
            service.ClearRawAsync("other-box/claude/2026-10/foreign", null, CancellationToken.None))).Error);
        Assert.Equal(TacitError.RequestInvalid, (await Assert.ThrowsAsync<TacitException>(() =>
            service.ClearRawAsync(null, "../other-box", CancellationToken.None))).Error);
        Assert.Equal(TacitError.RequestInvalid, (await Assert.ThrowsAsync<TacitException>(() =>
            service.ClearRawAsync("", null, CancellationToken.None))).Error);
        Assert.Equal(TacitError.RequestInvalid, (await Assert.ThrowsAsync<TacitException>(() =>
            service.ClearRawAsync("   ", null, CancellationToken.None))).Error);
        Assert.Equal(TacitError.RequestInvalid, (await Assert.ThrowsAsync<TacitException>(() =>
            service.ClearRawAsync(null, "", CancellationToken.None))).Error);
        Assert.Equal(TacitError.RequestInvalid, (await Assert.ThrowsAsync<TacitException>(() =>
            service.ClearRawAsync(null, "   ", CancellationToken.None))).Error);
        Assert.Equal(TacitError.RequestInvalid, (await Assert.ThrowsAsync<TacitException>(() =>
            service.ScanAsync(dryRun: true, CancellationToken.None, client: "   "))).Error);
        Assert.Equal(TacitError.RequestInvalid, (await Assert.ThrowsAsync<TacitException>(() =>
            service.ClearRawAsync("box-a/claude/2026-10/s2", "claude", CancellationToken.None))).Error);
        // Rejected blank clear calls must leave existing transcripts intact.
        Assert.Equal(2, service.Reads.RawSessions("box-a", "claude").Sessions.Count);

        // Clear single session s2 keeps cursor in capture.db so normal scan does NOT resurrect it.
        var clearedOne = await service.ClearRawAsync("raw:box-a/claude/2026-10/s2", null, CancellationToken.None);
        Assert.Equal(new RawClearResult(1, "session"), clearedOne);
        Assert.DoesNotContain(service.Reads.RawSessions("box-a", "claude").Sessions, item => item.Id == "box-a/claude/2026-10/s2");

        var afterClearScan = await service.ScanAsync(dryRun: false, CancellationToken.None);
        Assert.Equal(0, afterClearScan.Added);
        // Explicit --rescan DOES re-capture s2.
        var explicitRescan = await service.ScanAsync(dryRun: false, CancellationToken.None, rescan: true);
        Assert.Equal(1, explicitRescan.Added);

        // Clear by client removes all claude sessions on box-a, commits deletion cleanly even when folder becomes empty,
        // and leaves other-box completely untouched.
        var clearedClient = await service.ClearRawAsync(null, "claude", CancellationToken.None);
        Assert.Equal(2, clearedClient.Removed);
        Assert.Equal("client", clearedClient.Scope);
        Assert.Empty(service.Reads.RawSessions("box-a", null).Sessions);
        Assert.True(File.Exists(otherFile));

        // Clearing an already-empty machine succeeds with 0 removed and no git error.
        var clearedEmpty = await service.ClearRawAsync(null, null, CancellationToken.None);
        Assert.Equal(new RawClearResult(0, "machine"), clearedEmpty);
        Assert.True(File.Exists(otherFile));
    }

    [Fact]
    public async Task Concurrent_scan_clear_sync_reindex_and_file_edits_leave_index_and_repos_consistent()
    {
        WriteSession("s1", "Initial session for concurrent test.");
        var settings = Settings("box-a");
        var pagePath = Path.Combine(settings.ContextPath, "pages", "concurrent.md");
        Directory.CreateDirectory(Path.GetDirectoryName(pagePath)!);
        File.WriteAllText(pagePath, "---\ntitle: Concurrent\nsummary: Initial page\nupdated: 2026-11-01\n---\n\nInitial body.\n");

        var embedStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseEmbed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new TacitService(
            settings,
            _home.Clock,
            NullLogger.Instance,
            async (texts, ct) =>
            {
                embedStarted.TrySetResult();
                await releaseEmbed.Task.WaitAsync(ct);
                return texts.Select(_ => new float[] { 1f, 0f, 0f, 0f }).ToArray();
            },
            (_, _, _, _) => Task.FromResult<IReadOnlyDictionary<string, double>?>(null));
        _services.Add(service);

        try
        {
            service.Start();
            await embedStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            // Ensure s1 is captured before launching ClearRawAsync(".../s1") concurrently with ScanAsync for s2.
            await service.ScanAsync(dryRun: false, CancellationToken.None);

            WriteSession("s2", "Second session captured concurrently.");
            var editedPage = Path.Combine(settings.ContextPath, "pages", "concurrent.md");

            var scanTask = Task.Run(() => service.ScanAsync(dryRun: false, CancellationToken.None));
            var clearTask = Task.Run(() => service.ClearRawAsync("box-a/claude/2026-10/s1", null, CancellationToken.None));
            var syncTask = Task.Run(() => service.SyncAsync(SyncTarget.All, CancellationToken.None));
            var reindexTask = Task.Run(() => service.Reindex());
            var editTask = Task.Run(() =>
            {
                File.WriteAllText(editedPage, "---\ntitle: Concurrent\nsummary: Updated page\nupdated: 2026-11-02\n---\n\nUpdated body.\n");
                service.OnFileChanged(editedPage);
                _home.Clock.Elapse(TacitService.HandEditDelay);
            });

            await Task.WhenAll(scanTask, clearTask, syncTask, reindexTask, editTask).WaitAsync(TimeSpan.FromSeconds(30));
        }
        finally
        {
            releaseEmbed.TrySetResult();
        }

        _home.Clock.Elapse(TacitService.HandEditDelay);
        await service.IdleAsync().WaitAsync(TimeSpan.FromSeconds(30));

        var (embedded, total) = service.Index.ChunkStats();
        Assert.True(embedded <= total, $"Expected embedded ({embedded}) <= total ({total}).");

        var diskIds = Directory.Exists(settings.RawPath)
            ? Directory.EnumerateFiles(settings.RawPath, "*.jsonl", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(settings.RawPath, file).Replace('\\', '/')[..^".jsonl".Length])
                .Order()
                .ToArray()
            : [];
        var indexedIds = service.Reads.RawSessions(null, null).Sessions
            .Select(item => item.Id)
            .Order()
            .ToArray();
        Assert.Equal(diskIds, indexedIds);

        Assert.Equal("", TestHome.Git(settings.ContextPath, "status", "--porcelain").Trim());
        Assert.Equal("", TestHome.Git(settings.RawPath, "status", "--porcelain").Trim());
    }

    [Fact]
    public async Task Status_exposes_capture_runs_preserves_across_clear_and_hides_removed_plugins()
    {
        var claudeBlock = _home.PathFor("box-obs-claude.md");
        var plainBlock = _home.PathFor("box-obs-plain.md");
        var scriptPath = _home.PathFor("box-obs-plugin.py");
        File.WriteAllText(scriptPath, """
            import json, sys
            req = json.loads(sys.stdin.read())
            if req["known"].get("k1") != "c1":
                print(json.dumps({
                    "type": "session", "key": "k1", "id": "s1", "cursor": "c1",
                    "entries": [{"ts": "2026-11-01T10:00:00Z", "role": "user", "text": "Service status capture test."}]
                }))
            """);

        var settings = Settings("box-obs") with
        {
            ScanMinutes = 0,
            PullMinutes = 0,
            Embedding = null,
            Decision = null,
            Clients =
            [
                new ClientSettings("claude", claudeBlock, [TestHome.PythonExecutable, scriptPath]),
                new ClientSettings("notes", plainBlock, null),
            ],
        };

        await using (var service = new TacitService(settings, _home.Clock, NullLogger.Instance,
            (_, _) => Task.FromResult<float[][]?>(null),
            (_, _, _, _) => Task.FromResult<IReadOnlyDictionary<string, double>?>(null)))
        {
            service.Start(watch: false);
            await service.IdleAsync();

            // Fresh service with scanMinutes: 0 has not created capture.db yet; Status() is side-effect-free.
            var initial = service.Status();
            Assert.Equal(0, initial.ScanMinutes);
            Assert.False(File.Exists(Path.Combine(settings.TacitHome, "state", "capture.db")));

            var claudeInit = Assert.Single(initial.Clients, c => c.Name == "claude");
            Assert.True(claudeInit.Captured);
            Assert.Equal(CaptureRunStatus.Empty, claudeInit.Capture);
            var notesInit = Assert.Single(initial.Clients, c => c.Name == "notes");
            Assert.False(notesInit.Captured);
            Assert.Null(notesInit.Capture);

            // Real scan populates run status; ClearRawAsync (by client and machine) and Reindex preserve it.
            var scan = await service.ScanAsync(dryRun: false, CancellationToken.None);
            Assert.Equal(1, scan.Added);
            var afterScan = Assert.Single(service.Status().Clients, c => c.Name == "claude").Capture!;
            Assert.NotNull(afterScan.LastRunAt);
            Assert.Equal(afterScan.LastRunAt, afterScan.LastOkAt);
            Assert.Equal(afterScan.LastRunAt, afterScan.LastCapturedAt);
            Assert.Null(afterScan.LastError);

            await service.ClearRawAsync(null, "claude", CancellationToken.None);
            Assert.Equal(afterScan, Assert.Single(service.Status().Clients, c => c.Name == "claude").Capture);

            await service.ClearRawAsync(null, null, CancellationToken.None);
            Assert.Equal(afterScan, Assert.Single(service.Status().Clients, c => c.Name == "claude").Capture);

            service.Reindex();
            Assert.Equal(afterScan, Assert.Single(service.Status().Clients, c => c.Name == "claude").Capture);
        }

        // Removing capture config on restart hides stale DB rows instead of surfacing ghost status.
        var withoutCapture = settings with
        {
            Clients = [new ClientSettings("claude", claudeBlock, null)],
        };
        await using (var restarted = new TacitService(withoutCapture, _home.Clock, NullLogger.Instance,
            (_, _) => Task.FromResult<float[][]?>(null),
            (_, _, _, _) => Task.FromResult<IReadOnlyDictionary<string, double>?>(null)))
        {
            restarted.Start(watch: false);
            await restarted.IdleAsync();
            var claudeRemoved = Assert.Single(restarted.Status().Clients, c => c.Name == "claude");
            Assert.False(claudeRemoved.Captured);
            Assert.Null(claudeRemoved.Capture);
        }
    }

    [Fact]
    public async Task UpdateWorkstreamStatusAsync_handles_yaml_variants_preserves_crlf_and_rolls_back_on_git_failure()
    {
        var service = Start("box-a");
        await service.IdleAsync();
        var contextPath = Path.Combine(_home.PathFor("box-a"), "context");
        var wsDir = Path.Combine(contextPath, "workstreams");
        Directory.CreateDirectory(wsDir);

        // 1. Zero-indent YAML sequence under status
        var seqPath = Path.Combine(wsDir, "seq-ws.md");
        File.WriteAllText(seqPath, "---\nstatus:\n- active\nsummary: Sequence status\n---\n\n## State\nBody.\n");
        var seqUpdated = await service.UpdateWorkstreamStatusAsync("seq-ws", "paused", CancellationToken.None);
        Assert.Equal("paused", seqUpdated.Status);
        Assert.Equal("---\nstatus: paused\nsummary: Sequence status\n---\n\n## State\nBody.\n", File.ReadAllText(seqPath));

        // 2. Block scalar with blank lines
        var blockPath = Path.Combine(wsDir, "block-ws.md");
        File.WriteAllText(blockPath, "---\nstatus: |\n  active\n\n  note\nsummary: Block status\n---\n\n## State\nBody.\n");
        var blockUpdated = await service.UpdateWorkstreamStatusAsync("block-ws", "done", CancellationToken.None);
        Assert.Equal("done", blockUpdated.Status);
        Assert.Equal("---\nstatus: done\nsummary: Block status\n---\n\n## State\nBody.\n", File.ReadAllText(blockPath));

        // 3. Quoted status key and indented top-level mapping
        var quotedPath = Path.Combine(wsDir, "quoted-ws.md");
        File.WriteAllText(quotedPath, "---\n  \"status\": bogus\n  summary: Quoted key\n---\n\n## State\nBody.\n");
        var quotedUpdated = await service.UpdateWorkstreamStatusAsync("quoted-ws", "active", CancellationToken.None);
        Assert.Equal("active", quotedUpdated.Status);
        Assert.Equal("---\n  status: active\n  summary: Quoted key\n---\n\n## State\nBody.\n", File.ReadAllText(quotedPath));

        // 4. CRLF preserved verbatim + missing status inserted
        var crlfPath = Path.Combine(wsDir, "crlf-ws.md");
        File.WriteAllText(crlfPath, "---\r\nsummary: Windows newlines\r\n---\r\n\r\n## State\r\nLine.\r\n");
        var crlfUpdated = await service.UpdateWorkstreamStatusAsync("crlf-ws", "active", CancellationToken.None);
        Assert.Equal("active", crlfUpdated.Status);
        Assert.Equal("---\r\nstatus: active\r\nsummary: Windows newlines\r\n---\r\n\r\n## State\r\nLine.\r\n", File.ReadAllText(crlfPath));

        // 5. Flow-style YAML mapping rejected with ContextInvalid without modifying file
        var flowPath = Path.Combine(wsDir, "flow-ws.md");
        const string flowOriginal = "---\n{status: bogus, summary: Flow map}\n---\n\n## State\nBody.\n";
        File.WriteAllText(flowPath, flowOriginal);
        var flowError = await Assert.ThrowsAsync<TacitException>(() => service.UpdateWorkstreamStatusAsync("flow-ws", "active", CancellationToken.None));
        Assert.Equal(TacitError.ContextInvalid, flowError.Error);
        Assert.Equal(flowOriginal, File.ReadAllText(flowPath));

        // 6. Active .git/index.lock refuses the write before touching disk
        var beforeLock = File.ReadAllText(seqPath);
        var lockPath = Path.Combine(contextPath, ".git", "index.lock");
        File.WriteAllText(lockPath, "");
        try
        {
            var lockError = await Assert.ThrowsAsync<TacitException>(() => service.UpdateWorkstreamStatusAsync("seq-ws", "active", CancellationToken.None));
            Assert.Equal(TacitError.GitFailed, lockError.Error);
            Assert.Equal(beforeLock, File.ReadAllText(seqPath));
        }
        finally
        {
            File.Delete(lockPath);
        }

        // 7. A failing git commit rolls back the file on disk and keeps managed blocks consistent
        var hookPath = Path.Combine(contextPath, ".git", "hooks", "pre-commit");
        Directory.CreateDirectory(Path.GetDirectoryName(hookPath)!);
        File.WriteAllText(hookPath, "#!/bin/sh\nexit 1\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(hookPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            var commitError = await Assert.ThrowsAsync<TacitException>(() => service.UpdateWorkstreamStatusAsync("seq-ws", "active", CancellationToken.None));
            Assert.Equal(TacitError.GitFailed, commitError.Error);
            Assert.Equal(beforeLock, File.ReadAllText(seqPath));
            Assert.DoesNotContain("- seq-ws:", File.ReadAllText(Path.Combine(_home.PathFor("box-a"), "CLAUDE.md")), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(hookPath);
        }
    }

    [Fact]
    public async Task Start_upgrades_legacy_v2_index_without_touching_capture_database()
    {
        var settings = Settings("box-a");
        Directory.CreateDirectory(Path.Combine(settings.TacitHome, "cache"));
        Directory.CreateDirectory(Path.Combine(settings.TacitHome, "state"));

        // Seed a legacy schema v2 cache/index.db and a populated state/capture.db before starting TacitService.
        var indexDb = Path.Combine(settings.TacitHome, "cache", "index.db");
        using (var legacy = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = indexDb, Pooling = false }.ToString()))
        {
            legacy.Open();
            using var cmd = legacy.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                CREATE VIRTUAL TABLE pages_fts USING fts5 (header, body);
                CREATE TABLE links (source TEXT NOT NULL, target TEXT NOT NULL);
                CREATE TABLE sources (source TEXT PRIMARY KEY, hash TEXT NOT NULL);
                INSERT INTO meta (key, value) VALUES ('schema', '2');
                """;
            cmd.ExecuteNonQuery();
        }

        var captureDb = Path.Combine(settings.TacitHome, "state", "capture.db");
        using (var capture = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = captureDb, Pooling = false }.ToString()))
        {
            capture.Open();
            using var cmd = capture.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE marks (client TEXT NOT NULL, source TEXT NOT NULL, output TEXT NOT NULL, cursor TEXT NOT NULL, PRIMARY KEY (client, source));
                INSERT INTO marks (client, source, output, cursor) VALUES ('claude', '/tmp/s1.jsonl', 'box-a/claude/2026-10/s1.jsonl', 'cursor-42');
                """;
            cmd.ExecuteNonQuery();
        }

        var service = Create(settings);
        service.Start(watch: false);
        await service.IdleAsync();

        // cache/index.db is now v5 without legacy page/link/vocab tables; state/capture.db retains its watermark row untouched.
        using (var checkIndex = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = indexDb, Pooling = false }.ToString()))
        {
            checkIndex.Open();
            using var schemaCmd = checkIndex.CreateCommand();
            schemaCmd.CommandText = "SELECT value FROM meta WHERE key = 'schema'";
            Assert.Equal(RawIndex.SchemaVersion, (string?)schemaCmd.ExecuteScalar());
            using var legacyTablesCmd = checkIndex.CreateCommand();
            legacyTablesCmd.CommandText = "SELECT count(*) FROM sqlite_master WHERE name IN ('pages_fts', 'links', 'sources', 'vectors', 'raw_fts_vocab')";
            Assert.Equal(0L, (long)legacyTablesCmd.ExecuteScalar()!);
        }
        Assert.True(File.Exists(settings.VectorsPath));

        using (var checkCapture = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = captureDb, Pooling = false }.ToString()))
        {
            checkCapture.Open();
            using var markCmd = checkCapture.CreateCommand();
            markCmd.CommandText = "SELECT cursor FROM marks WHERE client = 'claude' AND source = '/tmp/s1.jsonl'";
            Assert.Equal("cursor-42", (string?)markCmd.ExecuteScalar());
        }
    }

    [Fact]
    public async Task Moving_workstream_to_pages_refreshes_managed_blocks()
    {
        var service = Start("box-a");
        await service.IdleAsync();
        var contextPath = Path.Combine(_home.PathFor("box-a"), "context");
        var wsPath = Path.Combine(contextPath, "workstreams", "moving-ws.md");
        var pagePath = Path.Combine(contextPath, "pages", "moving-ws.md");
        Directory.CreateDirectory(Path.GetDirectoryName(wsPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(pagePath)!);
        File.WriteAllText(wsPath, "---\nstatus: active\nsummary: Moving workstream\n---\n\n## State\nMoving.\n");
        service.OnFileChanged(wsPath);
        _home.Clock.Elapse(TacitService.HandEditDelay);
        await service.IdleAsync();

        var blockPath = Path.Combine(_home.PathFor("box-a"), "CLAUDE.md");
        Assert.Contains("- moving-ws: Moving workstream", File.ReadAllText(blockPath), StringComparison.Ordinal);

        // Simulate FileSystemWatcher.Renamed delivering OldFullPath (workstreams/) + FullPath (pages/).
        File.Move(wsPath, pagePath);
        service.OnFileChanged(wsPath);
        service.OnFileChanged(pagePath);
        _home.Clock.Elapse(TacitService.HandEditDelay);
        await service.IdleAsync();

        Assert.DoesNotContain("moving-ws", File.ReadAllText(blockPath), StringComparison.Ordinal);
    }
}
