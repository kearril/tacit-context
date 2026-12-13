using Microsoft.Extensions.Logging.Abstractions;
using TacitContext.Core.Search;
using TacitContext.Core.Sync;
using TacitContext.Core.Writing;

namespace TacitContext.Core.Tests;

public sealed class RepoSyncTests : IDisposable
{
    private readonly TestHome _home = new();
    private readonly List<IDisposable> _owned = [];

    public RepoSyncTests()
    {
        Directory.CreateDirectory(Remote);
        TestHome.Git(Remote, "init", "-q", "--bare", "-b", "main");
        var seed = _home.PathFor("seed");
        Directory.CreateDirectory(seed);
        TestHome.Git(seed, "init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(seed, ".gitattributes"), "* text=auto eol=lf\n");
        TestHome.Git(seed, "add", ".");
        TestHome.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "init");
        TestHome.Git(seed, "remote", "add", "origin", Remote);
        TestHome.Git(seed, "push", "-q", "origin", "main");
    }

    public void Dispose()
    {
        foreach (var owned in _owned)
            owned.Dispose();
        _home.Dispose();
    }

    private string Remote => _home.PathFor("remote.git");

    private sealed class Machine(string name, string context, ContextWrites writes, RepoSync sync, WriteJournal journal)
    {
        public string Name => name;
        public string Context => context;
        public ContextWrites Writes => writes;
        public RepoSync Sync => sync;
        public WriteJournal Journal => journal;

        public Task<RepoStatus> SyncAsync(bool manual = false) => sync.SyncAsync(manual, CancellationToken.None);

        public string Read(string relative) => File.ReadAllText(Path.Combine(context, relative));
    }

    private Machine Clone(string name, Func<WriteOp, Task>? beforeReplay = null)
    {
        var context = _home.PathFor(name + "/context");
        TestHome.Git(_home.PathFor("."), "clone", "-q", Remote, context);
        var index = new SearchIndex(_home.PathFor(name + "/cache/index.db"), context, _home.PathFor(name + "/raw"), "stub");
        _owned.Add(index);
        var journal = new WriteJournal(_home.PathFor(name + "/state/journal-context.json"));
        ContextWrites? writes = null;
        var sync = new RepoSync("context", context, _home.PathFor(name + "/state"), NullLogger.Instance, journal, async (op, ct) =>
        {
            if (beforeReplay is not null)
                await beforeReplay(op);
            return await writes!.ReplayAsync(op, ct);
        });
        writes = new ContextWrites(context, name, _home.Clock,
            new WriteHooks((write, ct) => sync.WriteAsync(write, ct), op => journal.Add(op)));
        return new Machine(name, context, writes, sync, journal);
    }

    private static string[] LogLines(Machine machine) =>
        Documents.WorkstreamText.Parse(machine.Read("workstreams/same-ws.md")).Section("Log")!.Body.Split('\n');

    private static async Task SeedWorkstreamAsync(Machine a, Machine b, string name = "same-ws")
    {
        await a.Writes.NewWorkstreamAsync(new WorkstreamInput(name, Summary: "Shared workstream"), CancellationToken.None);
        await a.SyncAsync();
        await b.SyncAsync();
    }

    [Fact]
    public async Task Writes_on_two_machines_meet_through_the_remote()
    {
        var a = Clone("box-a");
        var b = Clone("box-b");

        await a.Writes.NewWorkstreamAsync(new WorkstreamInput("app-a", Summary: "Started a"), CancellationToken.None);
        await b.Writes.NewWorkstreamAsync(new WorkstreamInput("app-b", Summary: "Started b"), CancellationToken.None);
        Assert.Equal(RepoState.Synced, (await a.SyncAsync()).State);
        var synced = await b.SyncAsync();
        await a.SyncAsync();

        Assert.Equal((RepoState.Synced, 0), (synced.State, synced.Ahead));
        Assert.True(File.Exists(Path.Combine(a.Context, "workstreams/app-b.md")));
        Assert.True(File.Exists(Path.Combine(b.Context, "workstreams/app-a.md")));
        Assert.Empty(b.Journal.Entries);
    }

    [Fact]
    public async Task Conflicting_service_writes_are_replayed_on_top_of_the_remote()
    {
        var a = Clone("box-a");
        var b = Clone("box-b");
        await SeedWorkstreamAsync(a, b);

        await a.Writes.UpdateWorkstreamAsync(new WorkstreamInput("same-ws", Log: "done on a"), CancellationToken.None);
        await b.Writes.UpdateWorkstreamAsync(new WorkstreamInput("same-ws", Log: "done on b"), CancellationToken.None);
        // The replay happens days later: the log keeps the day it was written.
        _home.Clock.Advance(TimeSpan.FromDays(3));
        await a.SyncAsync();
        var status = await b.SyncAsync();
        await a.SyncAsync();

        Assert.Equal((RepoState.Synced, 0), (status.State, status.Ahead));
        string[] expected = [$"- 2026-11-02 (box-a): done on a", $"- 2026-11-02 (box-b): done on b"];
        Assert.Equal(expected, LogLines(b));
        Assert.Equal(expected, LogLines(a));
        Assert.Empty(b.Journal.Entries);
    }

    [Fact]
    public async Task Write_pulls_first_so_most_writes_never_conflict()
    {
        var a = Clone("box-a");
        var b = Clone("box-b");
        await SeedWorkstreamAsync(a, b);
        await a.Writes.UpdateWorkstreamAsync(new WorkstreamInput("same-ws", Log: "done on a"), CancellationToken.None);
        await a.SyncAsync();

        await b.Writes.UpdateWorkstreamAsync(new WorkstreamInput("same-ws", Log: "done on b"), CancellationToken.None);

        Assert.Equal(2, LogLines(b).Length);
        Assert.Single(b.Journal.Entries);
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
    public async Task Unreachable_remote_keeps_writes_local_until_it_is_back()
    {
        var a = Clone("box-a");
        TestHome.Git(a.Context, "remote", "set-url", "origin", _home.PathFor("missing.git"));

        var written = await a.Writes.NewWorkstreamAsync(new WorkstreamInput("my-app", Summary: "offline work"), CancellationToken.None);
        var offline = await a.SyncAsync();

        Assert.Equal(WriteStatus.Written, written.Status);
        Assert.Equal((RepoState.Offline, 1), (offline.State, offline.Ahead));

        TestHome.Git(a.Context, "remote", "set-url", "origin", Remote);
        Assert.Equal((RepoState.Synced, 0), ((await a.SyncAsync()).State, a.Sync.Status.Ahead));
    }

    [Fact]
    public async Task Hand_edits_beside_a_conflicting_write_go_on_top_and_the_write_is_replayed()
    {
        var a = Clone("box-a");
        var b = Clone("box-b");
        await SeedWorkstreamAsync(a, b);
        await a.Writes.UpdateWorkstreamAsync(new WorkstreamInput("same-ws", Log: "done on a"), CancellationToken.None);
        await b.Writes.UpdateWorkstreamAsync(new WorkstreamInput("same-ws", Log: "done on b"), CancellationToken.None);
        Directory.CreateDirectory(Path.Combine(b.Context, "pages"));
        File.WriteAllText(Path.Combine(b.Context, "pages/only-b.md"), "by hand\n");
        await a.SyncAsync();

        var status = await b.SyncAsync();

        Assert.Equal((RepoState.Synced, 0, null), (status.State, status.Ahead, status.Message));
        Assert.Equal(2, LogLines(b).Length);
        Assert.Equal("by hand\n", b.Read("pages/only-b.md"));
    }

    [Fact]
    public async Task A_write_that_cannot_be_redone_is_named_and_kept()
    {
        var a = Clone("box-a");
        var b = Clone("box-b");
        await a.Writes.NewWorkstreamAsync(new WorkstreamInput("same", Summary: "From a"), CancellationToken.None);
        await b.Writes.NewWorkstreamAsync(new WorkstreamInput("same", Summary: "From b"), CancellationToken.None);
        await a.SyncAsync();

        var status = await b.SyncAsync();

        Assert.Equal((RepoState.Synced, 0), (status.State, status.Ahead));
        Assert.Contains(RepoSync.ReplayedRef, status.Message, StringComparison.Ordinal);
        Assert.Contains("From b", TestHome.Git(b.Context, "show", RepoSync.ReplayedRef + ":workstreams/same.md"), StringComparison.Ordinal);
        Assert.Empty(b.Journal.Entries);
    }

    [Fact]
    public async Task An_interrupted_replay_finishes_at_the_next_sync()
    {
        var a = Clone("box-a");
        var stop = false;
        var b = Clone("box-b", _ => stop ? throw new IOException("stopped") : Task.CompletedTask);
        await SeedWorkstreamAsync(a, b);
        stop = true;
        await a.Writes.UpdateWorkstreamAsync(new WorkstreamInput("same-ws", Log: "done on a"), CancellationToken.None);
        await b.Writes.UpdateWorkstreamAsync(new WorkstreamInput("same-ws", Log: "done on b"), CancellationToken.None);
        await a.SyncAsync();

        await Assert.ThrowsAsync<IOException>(() => b.SyncAsync());
        stop = false;
        var status = await b.SyncAsync();

        Assert.Equal((RepoState.Synced, 0), (status.State, status.Ahead));
        Assert.Equal(2, LogLines(b).Length);
        Assert.Empty(b.Journal.Entries);
    }

    [Fact]
    public async Task A_commit_the_rebase_drops_does_not_lose_the_journal()
    {
        var a = Clone("box-a");
        var b = Clone("box-b");
        await SeedWorkstreamAsync(a, b);
        foreach (var machine in new[] { a, b })
        {
            Directory.CreateDirectory(Path.Combine(machine.Context, "pages"));
            File.WriteAllText(Path.Combine(machine.Context, "pages/same.md"), "same text\n");
            TestHome.Git(machine.Context, "add", ".");
            TestHome.Git(machine.Context, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "by " + machine.Name);
        }

        await a.SyncAsync();
        await b.Writes.UpdateWorkstreamAsync(new WorkstreamInput("same-ws", Log: "done on b"), CancellationToken.None);
        await a.Writes.UpdateWorkstreamAsync(new WorkstreamInput("same-ws", Log: "done on a"), CancellationToken.None);
        await a.SyncAsync();

        var status = await b.SyncAsync();

        Assert.Equal((RepoState.Synced, 0), (status.State, status.Ahead));
        Assert.Equal(2, LogLines(b).Length);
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
        await a.Writes.NewWorkstreamAsync(new WorkstreamInput("my-app", Summary: "work"), CancellationToken.None);

        var status = await a.SyncAsync();

        Assert.Equal((RepoState.Offline, 1), (status.State, status.Ahead));
        Assert.DoesNotContain("kept moving", status.Message, StringComparison.Ordinal);
        Assert.Single(a.Journal.Entries);
    }

    [Fact]
    public async Task Rebasing_after_a_paused_conflict_does_not_replay_service_writes_twice()
    {
        var a = Clone("box-a");
        var b = Clone("box-b");
        await SeedWorkstreamAsync(a, b);
        Directory.CreateDirectory(Path.Combine(a.Context, "pages"));
        Directory.CreateDirectory(Path.Combine(b.Context, "pages"));
        File.WriteAllText(Path.Combine(a.Context, "pages/same.md"), "edited on a\n");
        File.WriteAllText(Path.Combine(b.Context, "pages/same.md"), "edited on b\n");
        await a.SyncAsync();
        await b.Sync.CommitHandEditsAsync(CancellationToken.None);
        await b.Writes.UpdateWorkstreamAsync(new WorkstreamInput("same-ws", Log: "only on b"), CancellationToken.None);

        var paused = await b.SyncAsync();
        Assert.Equal(RepoState.Paused, paused.State);

        // User follows the pause message: git pull --rebase, rewriting the service commit's hash.
        TestHome.Git(b.Context, "fetch", "-q", "origin");
        TestHome.Git(b.Context, "-c", "user.name=t", "-c", "user.email=t@example.com", "rebase", "-q", "-X", "ours", "origin/main");

        var resumed = await b.SyncAsync(manual: true);

        Assert.Equal((RepoState.Synced, 0, null), (resumed.State, resumed.Ahead, resumed.Message));
        Assert.Equal(["- 2026-11-02 (box-b): only on b"], LogLines(b));
        Assert.Empty(b.Journal.Entries);
    }

    [Fact]
    public async Task Offline_write_commits_pending_hand_edit_first_so_replay_keeps_it()
    {
        var a = Clone("box-a");
        var b = Clone("box-b");
        await SeedWorkstreamAsync(a, b);
        await a.Writes.UpdateWorkstreamAsync(new WorkstreamInput("same-ws", Log: "initial"), CancellationToken.None);
        await a.SyncAsync();
        await b.SyncAsync();

        // Take b offline, edit the workstream by hand, then run a service write before any debounce commits it.
        TestHome.Git(b.Context, "remote", "set-url", "origin", _home.PathFor("missing.git"));
        Assert.Equal(RepoState.Offline, (await b.SyncAsync()).State);
        var path = Path.Combine(b.Context, "workstreams/same-ws.md");
        File.WriteAllText(path, File.ReadAllText(path).Replace("## Background\n", "## Background\nHAND EDIT ON B\n", StringComparison.Ordinal));
        await b.Writes.UpdateWorkstreamAsync(new WorkstreamInput("same-ws", Log: "offline log on b"), CancellationToken.None);

        // Meanwhile a advances the same workstream so b's service commit must replay on top of origin.
        await a.Writes.UpdateWorkstreamAsync(new WorkstreamInput("same-ws", Log: "online log on a"), CancellationToken.None);
        await a.SyncAsync();
        TestHome.Git(b.Context, "remote", "set-url", "origin", Remote);

        var synced = await b.SyncAsync();

        Assert.Equal((RepoState.Synced, 0), (synced.State, synced.Ahead));
        Assert.Contains("HAND EDIT ON B", b.Read("workstreams/same-ws.md"), StringComparison.Ordinal);
        Assert.Contains("offline log on b", b.Read("workstreams/same-ws.md"), StringComparison.Ordinal);
        Assert.Contains("online log on a", b.Read("workstreams/same-ws.md"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stale_index_lock_pauses_instead_of_reporting_offline()
    {
        var a = Clone("box-a");
        File.WriteAllText(Path.Combine(a.Context, ".git", "index.lock"), "");

        var status = await a.SyncAsync();

        Assert.Equal(RepoState.Paused, status.State);
        Assert.Contains("index.lock", status.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Local_repo_without_origin_clears_journal()
    {
        var a = Clone("box-a");
        TestHome.Git(a.Context, "remote", "remove", "origin");

        await a.Writes.NewWorkstreamAsync(new WorkstreamInput("same-ws", Summary: "Local"), CancellationToken.None);
        await a.Writes.UpdateWorkstreamAsync(new WorkstreamInput("same-ws", Log: "local 1"), CancellationToken.None);
        await a.Writes.UpdateWorkstreamAsync(new WorkstreamInput("same-ws", Log: "local 2"), CancellationToken.None);
        var status = await a.SyncAsync();

        Assert.Equal(RepoState.Local, status.State);
        Assert.Empty(a.Journal.Entries);
    }

    [Fact]
    public async Task Replay_skips_retired_and_replays_legacy_workstream_journal_entries()
    {
        var a = Clone("box-a");
        var b = Clone("box-b");
        await SeedWorkstreamAsync(a, b);
        await a.Writes.UpdateWorkstreamAsync(new WorkstreamInput("same-ws", Log: "done on a"), CancellationToken.None);
        await b.Writes.UpdateWorkstreamAsync(new WorkstreamInput("same-ws", Log: "done on b"), CancellationToken.None);
        await a.SyncAsync();

        // Inject retired persona/review ops and a legacy ws-log op into box-b's journal beside the active ws-update op.
        var journalPath = _home.PathFor("box-b/state/journal-context.json");
        var existing = File.ReadAllText(journalPath).Trim();
        var retired = """
            [
              {
                "opId": "legacy-rule-1",
                "op": {
                  "kind": "rule-add",
                  "rule": { "section": "Defaults", "text": "Legacy rule" },
                  "confirmed": false,
                  "force": false,
                  "id": "legacy-rule-1"
                }
              },
              {
                "opId": "legacy-ws-log-1",
                "op": {
                  "kind": "ws-log",
                  "name": "same-ws",
                  "content": "legacy log on b",
                  "date": "2026-11-02",
                  "id": "legacy-ws-log-1"
                }
              },
              {
                "opId": "legacy-approve-1",
                "op": {
                  "kind": "review-approve",
                  "numbers": [1],
                  "candidates": ["- [defaults] Legacy rule"],
                  "expected": ["Legacy rule"],
                  "id": "legacy-approve-1"
                }
              },
              {
                "opId": "legacy-page-new-1",
                "op": {
                  "kind": "page-new",
                  "page": { "slug": "old-page", "title": "Old", "type": "decision", "body": "Legacy." },
                  "id": "legacy-page-new-1"
                }
              },
              {
                "opId": "legacy-reject-1",
                "op": {
                  "kind": "review-reject",
                  "numbers": [2],
                  "id": "legacy-reject-1"
                }
              },
            """ + existing[1..];
        File.WriteAllText(journalPath, retired);

        var status = await b.SyncAsync();

        Assert.Equal((RepoState.Synced, 0, null), (status.State, status.Ahead, status.Message));
        Assert.Equal(["- 2026-11-02 (box-a): done on a", "- 2026-11-02 (box-b): legacy log on b", "- 2026-11-02 (box-b): done on b"], LogLines(b));
        Assert.Empty(b.Journal.Entries);
    }
}
