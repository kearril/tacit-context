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
    public async Task Start_renders_the_blocks_and_a_write_is_pushed_and_rendered()
    {
        var service = Start("box-a");
        Assert.Contains("Answer in English.", File.ReadAllText(Path.Combine(_home.PathFor("box-a"), "CLAUDE.md")), StringComparison.Ordinal);

        await service.Writes.NewWorkstreamAsync(new Writing.WorkstreamInput("my-app", Summary: "Cache move", State: "Moving the cache."), CancellationToken.None);
        await service.IdleAsync();

        Assert.Equal("ws: new my-app", Remote("context", "log", "-1", "--format=%s").Trim());
        Assert.Contains("- my-app: Cache move", File.ReadAllText(Path.Combine(_home.PathFor("box-a"), "CLAUDE.md")), StringComparison.Ordinal);
        Assert.Equal(0, service.Context.Status.Ahead);

        await service.Writes.UpdateWorkstreamAsync(new Writing.WorkstreamInput("my-app", Status: "paused", Summary: "Paused move"), CancellationToken.None);
        await service.IdleAsync();

        Assert.Equal("ws: update my-app", Remote("context", "log", "-1", "--format=%s").Trim());
        Assert.DoesNotContain("my-app", File.ReadAllText(Path.Combine(_home.PathFor("box-a"), "CLAUDE.md")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_hand_edit_is_committed_once_after_the_quiet_period_and_rendered()
    {
        var service = Start("box-a");
        await service.IdleAsync();
        var persona = Path.Combine(_home.PathFor("box-a"), "context", "persona.md");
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
        Assert.Contains("Answer in French.", File.ReadAllText(Path.Combine(_home.PathFor("box-a"), "CLAUDE.md")), StringComparison.Ordinal);

        // A service write seen by the watcher adds no manual commit.
        await service.Writes.NewWorkstreamAsync(new Writing.WorkstreamInput("my-app", Summary: "App"), CancellationToken.None);
        await service.Writes.UpdateWorkstreamAsync(new Writing.WorkstreamInput("my-app", Log: "done"), CancellationToken.None);
        service.OnFileChanged(Path.Combine(_home.PathFor("box-a"), "context", "workstreams", "my-app.md"));
        _home.Clock.Elapse(TimeSpan.FromSeconds(5));
        await service.IdleAsync();
        Assert.Equal("ws: update my-app", Remote("context", "log", "-1", "--format=%s").Trim());
    }

    [Fact]
    public async Task The_pull_timer_brings_in_and_indexes_pages_of_another_machine()
    {
        var a = Start("box-a");
        var b = Start("box-b");
        // Both services pull once on start; let those pulls finish so box-b cannot see the page before it is published.
        await a.IdleAsync();
        await b.IdleAsync();
        var pagePath = Path.Combine(_home.PathFor("box-a"), "context", "pages", "cache.md");
        Directory.CreateDirectory(Path.GetDirectoryName(pagePath)!);
        File.WriteAllText(pagePath, "---\ntitle: Cache\nsummary: Valkey cache\nupdated: 2026-11-01\n---\n\nUse Valkey for the cache.\n");
        a.OnFileChanged(pagePath);
        _home.Clock.Elapse(TacitService.HandEditDelay);
        await a.IdleAsync();
        Assert.Empty(b.Index.Pages(["cache"]));

        _home.Clock.Elapse(TimeSpan.FromMinutes(30));
        await b.IdleAsync();

        Assert.Single(b.Index.Pages(["cache"]));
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
    public async Task Pages_pulled_before_a_refused_write_are_indexed()
    {
        var a = Start("box-a");
        var b = Start("box-b");
        var pagePath = Path.Combine(_home.PathFor("box-a"), "context", "pages", "cache.md");
        Directory.CreateDirectory(Path.GetDirectoryName(pagePath)!);
        File.WriteAllText(pagePath, "---\ntitle: Cache\nsummary: Valkey cache\nupdated: 2026-11-01\n---\n\nUse Valkey.\n");
        a.OnFileChanged(pagePath);
        _home.Clock.Elapse(TacitService.HandEditDelay);
        await a.IdleAsync();
        await b.IdleAsync();

        var refused = await b.Writes.UpdateWorkstreamAsync(new Writing.WorkstreamInput("missing", Log: "hi"), CancellationToken.None);
        await b.IdleAsync();

        Assert.Equal(Writing.WriteStatus.Refused, refused.Status);
        Assert.Single(b.Index.Pages(["cache"]));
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
        var pagePath = Path.Combine(settings.ContextPath, "pages", "cache.md");
        Directory.CreateDirectory(Path.GetDirectoryName(pagePath)!);
        File.WriteAllText(pagePath, "---\ntitle: Cache\nsummary: Valkey cache\nupdated: 2026-11-01\n---\n\nUse Valkey for cache.\n");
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
        service.Index.SyncAll();
        if (hasEmbedding)
            await service.Index.FillVectorsAsync(EmbedStub, CancellationToken.None);

        var pageAnswer = await service.Search.SearchPagesAsync("Valkey", 5, CancellationToken.None);
        var rawAnswer = await service.Search.SearchRawAsync("Valkey", 5, CancellationToken.None);

        Assert.Single(pageAnswer.Items);
        Assert.Single(rawAnswer.Items);
        Assert.Equal(hasEmbedding ? 2 : 0, embedCalls);
        Assert.Equal(hasDecision ? 2 : 0, decideCalls);

        foreach (var notes in new[] { pageAnswer.Notes, rawAnswer.Notes })
        {
            Assert.Equal(expectEmbedNote, notes.Contains(ContextSearch.FullTextOnlyNotConfigured));
            Assert.Equal(expectDecisionNote, notes.Contains(ContextSearch.UnrankedNotConfigured));
            Assert.DoesNotContain(ContextSearch.FullTextOnly, notes);
            Assert.DoesNotContain(ContextSearch.Unranked, notes);
        }

        Assert.Equal(hasDecision, pageAnswer.Items[0].Probability.HasValue);
        Assert.Equal(hasDecision, rawAnswer.Items[0].Probability.HasValue);

        if (hasEmbedding)
        {
            // FTS5 returns zero hits for "semanticprobe"; hits must come from vector recall.
            var vectorPages = await service.Search.SearchPagesAsync("semanticprobe", 5, CancellationToken.None);
            var vectorRaw = await service.Search.SearchRawAsync("semanticprobe", 5, CancellationToken.None);

            Assert.Equal("cache", Assert.Single(vectorPages.Items).Slug);
            Assert.Single(vectorRaw.Items);
            Assert.Equal(4, embedCalls);
            Assert.Equal(expectDecisionNote, vectorPages.Notes.Contains(ContextSearch.UnrankedNotConfigured));
            Assert.Equal(expectDecisionNote, vectorRaw.Notes.Contains(ContextSearch.UnrankedNotConfigured));
            Assert.DoesNotContain(ContextSearch.FullTextOnlyNotConfigured, vectorPages.Notes);
            Assert.DoesNotContain(ContextSearch.FullTextOnlyNotConfigured, vectorRaw.Notes);
            Assert.DoesNotContain(ContextSearch.FullTextOnly, vectorPages.Notes);
            Assert.DoesNotContain(ContextSearch.FullTextOnly, vectorRaw.Notes);
            Assert.Equal(hasDecision, vectorPages.Items[0].Probability.HasValue);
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

        var (_, transcripts) = service.Reindex();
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
        service.Index.SyncLayer(Layers.Raw);

        // Scan --client rejects unknown client; dry-run --rescan leaves disk untouched.
        Assert.Equal(TacitError.RequestInvalid, (await Assert.ThrowsAsync<TacitException>(() =>
            service.ScanAsync(dryRun: true, CancellationToken.None, client: "missing"))).Error);

        // Remove source s1 and write s2; --rescan must NOT delete archived s1.
        File.Delete(Path.Combine(Sessions, "my-app", "s1.jsonl"));
        WriteSession("s2", "Fresh session s2 immediately visible in raw list.");
        var scan = await service.ScanAsync(dryRun: false, CancellationToken.None, rescan: true, client: "claude");
        Assert.Equal(1, scan.Added);
        // Synchronous index refresh: immediately visible without IdleAsync().
        Assert.Contains(service.Reads.RawSessions("box-a", "claude", null).Sessions, item => item.Id == "box-a/claude/2026-10/s2");
        Assert.Contains(service.Reads.RawSessions("box-a", "claude", null).Sessions, item => item.Id == "box-a/claude/2026-10/s1");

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
        Assert.Equal(2, service.Reads.RawSessions("box-a", "claude", null).Sessions.Count);

        // Clear single session s2 keeps cursor in capture.db so normal scan does NOT resurrect it.
        var clearedOne = await service.ClearRawAsync("raw:box-a/claude/2026-10/s2", null, CancellationToken.None);
        Assert.Equal(new RawClearResult(1, "session"), clearedOne);
        Assert.DoesNotContain(service.Reads.RawSessions("box-a", "claude", null).Sessions, item => item.Id == "box-a/claude/2026-10/s2");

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
        Assert.Empty(service.Reads.RawSessions("box-a", null, null).Sessions);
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
        var indexedIds = service.Reads.RawSessions(null, null, null).Sessions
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
}
