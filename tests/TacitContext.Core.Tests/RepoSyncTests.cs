using Microsoft.Extensions.Logging.Abstractions;
using TacitContext.Core.Sync;

namespace TacitContext.Core.Tests;

public sealed class RepoSyncFixture : IDisposable
{
    private readonly TestHome _home = new();

    public RepoSyncFixture()
    {
        Directory.CreateDirectory(Remote);
        TestHome.Git(Remote, "init", "-q", "--bare", "-b", "main");
        var seed = _home.PathFor("seed");
        Directory.CreateDirectory(seed);
        TestHome.Git(seed, "init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(seed, ".gitattributes"), "* text=auto eol=lf\n");
        TestHome.Git(seed, "add", ".");
        TestHome.Git(seed, "commit", "-q", "-m", "init");
        TestHome.Git(seed, "remote", "add", "origin", Remote);
        TestHome.Git(seed, "push", "-q", "origin", "main");
        TestHome.Git(_home.PathFor("."), "clone", "-q", Remote, TemplateClone);
    }

    public string Remote => _home.PathFor("remote.git");

    public string TemplateClone => _home.PathFor("template-clone");

    public void Dispose() => _home.Dispose();
}

public sealed class RepoSyncTests : IClassFixture<RepoSyncFixture>, IDisposable
{
    private readonly RepoSyncFixture _fixture;
    private readonly TestHome _home = new();

    public RepoSyncTests(RepoSyncFixture fixture)
    {
        _fixture = fixture;
        TestHome.CopyDirectory(_fixture.Remote, Remote);
    }

    public void Dispose() => _home.Dispose();

    private string Remote => _home.PathFor("remote.git");

    private sealed class Machine(string name, string context, RepoSync sync)
    {
        public string Name => name;
        public string Context => context;
        public RepoSync Sync => sync;

        public Task<RepoStatus> SyncAsync(bool manual = false) => sync.SyncAsync(manual, CancellationToken.None);

        public string Read(string relative) => File.ReadAllText(Path.Combine(context, relative));
    }

    private Machine Clone(string name)
    {
        var context = _home.PathFor(name + "/context");
        TestHome.CopyGitRepo(_fixture.TemplateClone, context, _fixture.Remote, Remote);
        var sync = new RepoSync("context", context, _home.PathFor(name + "/state"), NullLogger.Instance);
        return new Machine(name, context, sync);
    }

    [Fact]
    public async Task Edits_on_two_machines_meet_through_the_remote()
    {
        var a = Clone("box-a");
        var b = Clone("box-b");
        Directory.CreateDirectory(Path.Combine(a.Context, "workstreams"));
        Directory.CreateDirectory(Path.Combine(b.Context, "workstreams"));
        File.WriteAllText(Path.Combine(a.Context, "workstreams/app-a.md"), "---\nstatus: active\nsummary: Started a\n---\n");
        File.WriteAllText(Path.Combine(b.Context, "workstreams/app-b.md"), "---\nstatus: active\nsummary: Started b\n---\n");

        Assert.Equal(RepoState.Synced, (await a.SyncAsync()).State);
        var synced = await b.SyncAsync();
        await a.SyncAsync();

        Assert.Equal((RepoState.Synced, 0), (synced.State, synced.Ahead));
        Assert.True(File.Exists(Path.Combine(a.Context, "workstreams/app-b.md")));
        Assert.True(File.Exists(Path.Combine(b.Context, "workstreams/app-a.md")));
    }

    [Fact]
    public async Task Conflicting_hand_edits_pause_until_resolved_with_git()
    {
        var a = Clone("box-a");
        var b = Clone("box-b");
        Directory.CreateDirectory(Path.Combine(a.Context, "pages"));
        Directory.CreateDirectory(Path.Combine(b.Context, "pages"));
        File.WriteAllText(Path.Combine(a.Context, "pages/same.md"), "edited on a\n");
        File.WriteAllText(Path.Combine(b.Context, "pages/same.md"), "edited on b\n");

        await a.SyncAsync();
        var paused = await b.SyncAsync();

        Assert.Equal(RepoState.Paused, paused.State);
        Assert.Contains(b.Context, paused.Message, StringComparison.Ordinal);
        Assert.Equal("manual: pages/same.md", TestHome.Git(b.Context, "log", "-1", "--format=%s").Trim());
        Assert.Equal(RepoState.Paused, (await b.SyncAsync()).State);

        // The user resolves it with git, keeping both lines.
        TestHome.Git(b.Context, "fetch", "-q", "origin");
        TestHome.Git(b.Context, "merge", "-q", "-X", "ours", "-m", "merge", "origin/main");
        File.WriteAllText(Path.Combine(b.Context, "pages/same.md"), "edited on a\nedited on b\n");
        TestHome.Git(b.Context, "commit", "-q", "-am", "keep both");

        var resumed = await b.SyncAsync(manual: true);

        Assert.Equal((RepoState.Synced, 0), (resumed.State, resumed.Ahead));
    }

    [Fact]
    public async Task Unreachable_remote_keeps_commits_local_until_it_is_back()
    {
        var a = Clone("box-a");
        TestHome.Git(a.Context, "remote", "set-url", "origin", _home.PathFor("missing.git"));
        Directory.CreateDirectory(Path.Combine(a.Context, "pages"));
        File.WriteAllText(Path.Combine(a.Context, "pages/offline.md"), "offline work\n");

        var offline = await a.SyncAsync();

        Assert.Equal((RepoState.Offline, 1), (offline.State, offline.Ahead));

        TestHome.Git(a.Context, "remote", "set-url", "origin", Remote);
        Assert.Equal((RepoState.Synced, 0), ((await a.SyncAsync()).State, a.Sync.Status.Ahead));
    }

    [Fact]
    public async Task A_renamed_file_is_committed_once()
    {
        var a = Clone("box-a");
        Directory.CreateDirectory(Path.Combine(a.Context, "pages"));
        File.WriteAllText(Path.Combine(a.Context, "pages/old.md"), "text\n");
        await a.Sync.CommitHandEditsAsync(CancellationToken.None);
        TestHome.Git(a.Context, "mv", "pages/old.md", "pages/new name.md");

        await a.Sync.CommitHandEditsAsync(CancellationToken.None);

        Assert.Equal("manual: pages/new name.md", TestHome.Git(a.Context, "log", "-1", "--format=%s").Trim());
        Assert.Equal("", TestHome.Git(a.Context, "status", "--porcelain").Trim());
    }

    [Fact]
    public async Task A_refused_push_says_why()
    {
        var a = Clone("box-a");
        TestHome.Git(a.Context, "remote", "set-url", "--push", "origin", _home.PathFor("missing.git"));
        Directory.CreateDirectory(Path.Combine(a.Context, "pages"));
        File.WriteAllText(Path.Combine(a.Context, "pages/note.md"), "work\n");

        var status = await a.SyncAsync();

        Assert.Equal((RepoState.Offline, 1), (status.State, status.Ahead));
        Assert.DoesNotContain("kept moving", status.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WriteAsync_commits_pending_hand_edits_before_running_service_write()
    {
        var a = Clone("box-a");
        Directory.CreateDirectory(Path.Combine(a.Context, "pages"));
        File.WriteAllText(Path.Combine(a.Context, "pages/hand.md"), "hand edit\n");

        await a.Sync.WriteAsync(async () =>
        {
            Assert.Equal("manual: pages/hand.md", TestHome.Git(a.Context, "log", "-1", "--format=%s").Trim());
            File.WriteAllText(Path.Combine(a.Context, "pages/service.md"), "service write\n");
            TestHome.Git(a.Context, "add", "pages/service.md");
            TestHome.Git(a.Context, "commit", "-q", "-m", "service: write");
            await Task.CompletedTask;
            return 0;
        }, CancellationToken.None);

        Assert.Equal("service: write", TestHome.Git(a.Context, "log", "-1", "--format=%s").Trim());
        Assert.Equal("hand edit\n", a.Read("pages/hand.md"));
    }
}
