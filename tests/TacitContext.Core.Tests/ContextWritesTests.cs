using TacitContext.Core.Documents;
using TacitContext.Core.Writing;

namespace TacitContext.Core.Tests;

public sealed class ContextWritesTests : IDisposable
{
    private const string Secret = "sk-proj-abcdefghijklmnopqrstuvwxyz0123456789";

    private readonly TestHome _home = new();

    public ContextWritesTests()
    {
        Directory.CreateDirectory(Context);
        TestHome.Git(Context, "init", "-q", "-b", "main");
        TestHome.Git(Context, "config", "user.name", "Test");
        TestHome.Git(Context, "config", "user.email", "test@example.com");
        Writes = new ContextWrites(Context, "workstation", _home.Clock);
    }

    public void Dispose() => _home.Dispose();

    private string Context => _home.PathFor("context");

    private ContextWrites Writes { get; }

    private static string Today => TestHome.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private string File(string relative) => System.IO.File.ReadAllText(Path.Combine(Context, relative));

    private bool Exists(string relative) => System.IO.File.Exists(Path.Combine(Context, relative));

    private int Commits() => Exists(".git/HEAD") && TestHome.Git(Context, "rev-list", "--all", "--count").Trim() is var count && int.TryParse(count, out var n) ? n : 0;

    [Fact]
    public async Task Secrets_are_refused_and_pass_with_confirm_no_secret()
    {
        var commits = Commits();

        var wsNew = await Writes.NewWorkstreamAsync(new WorkstreamInput("my-app", Summary: "token " + Secret), CancellationToken.None);

        Assert.Equal(WriteStatus.Refused, wsNew.Status);
        Assert.Contains("--confirm-no-secret", wsNew.Message, StringComparison.Ordinal);
        Assert.False(Exists("workstreams/my-app.md"));
        Assert.Equal(commits, Commits());

        var confirmed = await Writes.NewWorkstreamAsync(new WorkstreamInput("my-app", Summary: "example " + Secret, ConfirmNoSecret: true), CancellationToken.None);
        Assert.Equal(WriteStatus.Written, confirmed.Status);
        Assert.Contains(Secret, File("workstreams/my-app.md"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Workstream_new_and_update_modify_fields_in_single_commits()
    {
        var created = await Writes.NewWorkstreamAsync(
            new WorkstreamInput("my-app", Summary: "Cache migration", Background: "Moving off Redis.", Conventions: "- Keep idempotent.", State: "Migrating."),
            CancellationToken.None);
        Assert.Equal(WriteStatus.Written, created.Status);
        Assert.Equal("ws: new my-app", TestHome.Git(Context, "log", "-1", "--format=%s").Trim());

        var initial = WorkstreamText.Parse(File("workstreams/my-app.md"));
        Assert.Empty(initial.Problems);
        Assert.Equal(("active", "Cache migration"), (initial.Status, initial.Summary));
        Assert.Equal(["Background", "Conventions", "State", "Log"], initial.Sections.Select(section => section.Name));
        Assert.Equal("Moving off Redis.", initial.Section("Background")!.Body);
        Assert.Equal("- Keep idempotent.", initial.Section("Conventions")!.Body);
        Assert.Equal("Migrating.", initial.Section("State")!.Body);

        var commitsBefore = Commits();
        var updated = await Writes.UpdateWorkstreamAsync(
            new WorkstreamInput("my-app", Status: "paused", Summary: "Waiting on infra", Background: "New bg.", Conventions: "- Rule 2.", State: "Paused.", Log: "Handed off"),
            CancellationToken.None);
        Assert.Equal(WriteStatus.Written, updated.Status);
        Assert.Equal(commitsBefore + 1, Commits());
        Assert.Equal("ws: update my-app", TestHome.Git(Context, "log", "-1", "--format=%s").Trim());

        var workstream = WorkstreamText.Parse(File("workstreams/my-app.md"));
        Assert.Equal(("paused", "Waiting on infra"), (workstream.Status, workstream.Summary));
        Assert.Equal("New bg.", workstream.Section("Background")!.Body);
        Assert.Equal("- Rule 2.", workstream.Section("Conventions")!.Body);
        Assert.Equal("Paused.", workstream.Section("State")!.Body);
        Assert.Equal($"- {Today} (workstation): Handed off", workstream.Section("Log")!.Body);
    }

    [Fact]
    public async Task Workstream_log_keeps_the_latest_four_lines_and_every_commit()
    {
        Assert.Equal(WriteStatus.Written, (await Writes.NewWorkstreamAsync(new WorkstreamInput("my-app", Summary: "App work"), CancellationToken.None)).Status);
        for (var n = 1; n <= 6; n++)
            Assert.Equal(WriteStatus.Written, (await Writes.UpdateWorkstreamAsync(new WorkstreamInput("my-app", Log: $"step {n}"), CancellationToken.None)).Status);

        var log = WorkstreamText.Parse(File("workstreams/my-app.md")).Section("Log")!.Body.Split('\n');
        Assert.Equal(Enumerable.Range(3, 4).Select(n => $"- {Today} (workstation): step {n}"), log);
        Assert.Equal(7, Commits());

        await Writes.UpdateWorkstreamAsync(new WorkstreamInput("my-app", Status: "done"), CancellationToken.None);

        Assert.Equal("done", WorkstreamText.Parse(File("workstreams/my-app.md")).Status);
        Assert.Equal(log, WorkstreamText.Parse(File("workstreams/my-app.md")).Section("Log")!.Body.Split('\n'));
        Assert.Equal("ws: update my-app", TestHome.Git(Context, "log", "-1", "--format=%s").Trim());
    }

    [Fact]
    public async Task Workstream_new_and_update_enforce_existence_and_input_rules()
    {
        Assert.Equal(WriteStatus.Refused, (await Writes.NewWorkstreamAsync(new WorkstreamInput("my-app", Summary: " "), CancellationToken.None)).Status);
        Assert.Equal(WriteStatus.Refused, (await Writes.NewWorkstreamAsync(new WorkstreamInput("my-app", Summary: "line1\nline2"), CancellationToken.None)).Status);
        Assert.Equal(WriteStatus.Refused, (await Writes.UpdateWorkstreamAsync(new WorkstreamInput("ghost", Log: "hi"), CancellationToken.None)).Status);
        Assert.False(Exists("workstreams/ghost.md"));

        Assert.Equal(WriteStatus.Written, (await Writes.NewWorkstreamAsync(new WorkstreamInput("my-app", Summary: "Initial"), CancellationToken.None)).Status);
        Assert.Equal(WriteStatus.Refused, (await Writes.NewWorkstreamAsync(new WorkstreamInput("my-app", Summary: "Duplicate"), CancellationToken.None)).Status);
        Assert.Equal(WriteStatus.Refused, (await Writes.UpdateWorkstreamAsync(new WorkstreamInput("my-app"), CancellationToken.None)).Status);
        Assert.Equal(WriteStatus.Refused, (await Writes.UpdateWorkstreamAsync(new WorkstreamInput("my-app", Status: "bogus"), CancellationToken.None)).Status);
        Assert.Equal(WriteStatus.Refused, (await Writes.UpdateWorkstreamAsync(new WorkstreamInput("my-app", Summary: "a\nb"), CancellationToken.None)).Status);
        Assert.Equal(WriteStatus.Refused, (await Writes.UpdateWorkstreamAsync(new WorkstreamInput("my-app", Summary: "   "), CancellationToken.None)).Status);
        Assert.Equal(WriteStatus.Refused, (await Writes.UpdateWorkstreamAsync(new WorkstreamInput("my-app", Log: "   "), CancellationToken.None)).Status);

        var secret = await Writes.UpdateWorkstreamAsync(new WorkstreamInput("my-app", State: "token " + Secret), CancellationToken.None);
        Assert.Equal(WriteStatus.Refused, secret.Status);
        var confirmed = await Writes.UpdateWorkstreamAsync(new WorkstreamInput("my-app", State: "token " + Secret, ConfirmNoSecret: true), CancellationToken.None);
        Assert.Equal(WriteStatus.Written, confirmed.Status);
    }

    [Fact]
    public async Task Workstream_blank_section_clears_idempotently_without_extra_blank_lines()
    {
        await Writes.NewWorkstreamAsync(new WorkstreamInput("my-app", Summary: "Demo", Background: "", State: "Running."), CancellationToken.None);
        Assert.DoesNotContain("## Background\n\n\n## Conventions", File("workstreams/my-app.md"), StringComparison.Ordinal);

        await Writes.UpdateWorkstreamAsync(new WorkstreamInput("my-app", State: ""), CancellationToken.None);
        var afterFirstClear = File("workstreams/my-app.md");
        Assert.DoesNotContain("## State\n\n\n## Log", afterFirstClear, StringComparison.Ordinal);
        var commits = Commits();

        var secondClear = await Writes.UpdateWorkstreamAsync(new WorkstreamInput("my-app", State: "   "), CancellationToken.None);
        Assert.Equal(WriteStatus.Written, secondClear.Status);
        Assert.Equal(afterFirstClear, File("workstreams/my-app.md"));
        Assert.Equal(commits, Commits());
    }

    [Fact]
    public async Task Write_that_changes_nothing_succeeds_without_a_commit()
    {
        await Writes.NewWorkstreamAsync(new WorkstreamInput("my-app", Summary: "App"), CancellationToken.None);
        var commits = Commits();

        var outcome = await Writes.UpdateWorkstreamAsync(new WorkstreamInput("my-app", Status: "active"), CancellationToken.None);

        Assert.Equal(WriteStatus.Written, outcome.Status);
        Assert.Equal(commits, Commits());
    }

    [Fact]
    public async Task Failed_commit_keeps_the_file_saved_and_says_so()
    {
        System.IO.File.WriteAllText(Path.Combine(Context, ".git", "index.lock"), "");

        var outcome = await Writes.NewWorkstreamAsync(new WorkstreamInput("my-app", Summary: "App work"), CancellationToken.None);

        Assert.Equal(WriteStatus.Written, outcome.Status);
        Assert.Contains("Not committed", outcome.Message, StringComparison.Ordinal);
        Assert.True(Exists("workstreams/my-app.md"));
    }

    [Fact]
    public async Task Replay_handles_legacy_workstream_operations()
    {
        var set = await Writes.ReplayAsync(new WriteOp(WriteOp.WorkstreamSet, Name: "legacy", Section: "State", Content: "Migrating.", Summary: "Legacy ws", Id: "leg-1"), CancellationToken.None);
        var log = await Writes.ReplayAsync(new WriteOp(WriteOp.WorkstreamLog, Name: "legacy", Content: "done 1", Id: "leg-2", Date: new DateOnly(2026, 11, 1)), CancellationToken.None);
        var status = await Writes.ReplayAsync(new WriteOp(WriteOp.WorkstreamStatus, Name: "legacy", Status: "paused", Summary: "Paused legacy", Id: "leg-3"), CancellationToken.None);

        Assert.All([set, log, status], entry =>
        {
            Assert.Equal(WriteStatus.Written, entry.Result.Status);
            Assert.NotNull(entry.Commit);
        });
        var parsed = WorkstreamText.Parse(File("workstreams/legacy.md"));
        Assert.Equal(("paused", "Paused legacy"), (parsed.Status, parsed.Summary));
        Assert.Equal("Migrating.", parsed.Section("State")!.Body);
        Assert.Equal("- 2026-11-01 (workstation): done 1", parsed.Section("Log")!.Body);
    }

    [Theory]
    [InlineData(WriteOp.RuleAdd)]
    [InlineData(WriteOp.ReviewApprove)]
    [InlineData(WriteOp.ReviewReject)]
    [InlineData(WriteOp.PageNew)]
    [InlineData(WriteOp.PageUpdate)]
    [InlineData(WriteOp.PageCorroborate)]
    [InlineData(WriteOp.PageSupersede)]
    public async Task Replay_skips_retired_operations(string kind)
    {
        var commits = Commits();

        var (result, commit) = await Writes.ReplayAsync(new WriteOp(kind, Id: "legacy-" + kind), CancellationToken.None);

        Assert.Equal(WriteStatus.Written, result.Status);
        Assert.Null(commit);
        Assert.Equal(commits, Commits());
    }
}
