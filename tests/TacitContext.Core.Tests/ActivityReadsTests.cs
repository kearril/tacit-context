using System.Diagnostics;
using TacitContext.Core.Service;
using TacitContext.Core.Transcripts;
using TacitContext.Core.Writing;

namespace TacitContext.Core.Tests;

public sealed class ActivityReadsTests : IDisposable
{
    private static readonly TimeZoneInfo Shanghai = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
    private static readonly TimeZoneInfo NewYork = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

    private readonly TestHome _home = new();

    public ActivityReadsTests()
    {
        Directory.CreateDirectory(Context);
        TestHome.Git(Context, "init", "-q", "-b", "main");
        Reads = new ActivityReads(Context, Raw);
    }

    public void Dispose() => _home.Dispose();

    private string Context => _home.PathFor("context");

    private string Raw => _home.PathFor("raw");

    private ActivityReads Reads { get; }

    private static DateTimeOffset Utc(int month, int day, int hour, int minute = 0) => new(2026, month, day, hour, minute, 0, TimeSpan.Zero);

    // A commit made at a given moment, as a write, a hand edit or a sync would make it.
    private void Commit(string file, string text, string message, DateTimeOffset at, string? op = null, DateTimeOffset? committed = null)
    {
        var path = Path.Combine(Context, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        TestHome.Git(Context, "add", "--", file);
        var start = new ProcessStartInfo("git") { WorkingDirectory = Context, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["GIT_AUTHOR_DATE"] = at.ToString("O");
        start.Environment["GIT_COMMITTER_DATE"] = (committed ?? at).ToString("O");
        string[] args = ["-c", "user.name=tacit", "-c", "user.email=tacit@localhost", "commit", "-q", "-m", message];
        foreach (var arg in op is null ? args : [.. args, "-m", $"{WriteOp.Trailer}: {op}"])
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private void SessionLines(string machine, string client, DateTimeOffset started, params string[] lines)
    {
        var folder = Path.Combine(Raw, machine, client, started.UtcDateTime.ToString("yyyy-MM"));
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, Guid.NewGuid().ToString("N") + ".jsonl"), string.Join('\n', lines) + "\n");
    }

    private void Session(string machine, string client, DateTimeOffset started, string first) =>
        SessionLines(machine, client, started, $$"""{"ts":"{{started:O}}","role":"user","text":"{{first}}"}""");

    [Fact]
    public async Task Only_service_writes_are_recorded_with_their_time_kind_and_target()
    {
        Commit("pages/db-upgrade.md", "---\ntitle: Database upgrade\ntype: decision\n---\nBody.\n", "page: new db-upgrade", Utc(11, 2, 1), op: "a1");
        Commit("pages/db-upgrade.md", "---\ntitle: Database upgrade\ntype: decision\n---\nEdited by hand.\n", "manual: pages/db-upgrade.md", Utc(11, 2, 2));
        Commit("workstreams/my-app.md", "---\nstatus: active\n---\n", "Merge remote-tracking branch 'origin/main'", Utc(11, 2, 3));
        Commit("workstreams/my-app.md", "---\nstatus: active\n---\n## Log\n- moved on\n", "ws: log my-app", Utc(11, 2, 4), op: "a2");
        Commit("pages/db-upgrade.md", "---\ntitle: Database upgrade\ntype: decision\nverified: 2026-11-02\n---\nEdited by hand.\n", "page: corroborate db-upgrade", Utc(11, 2, 5), op: "a3");
        Commit("pages/other.md", "---\ntitle: Other\n---\n", "page: new other", Utc(11, 3, 1), op: "a4");

        var day = await Reads.DayAsync(new DateOnly(2026, 11, 2), TimeZoneInfo.Utc, CancellationToken.None);

        Assert.Equal(
            [(Utc(11, 2, 1), WriteOp.PageNew, "db-upgrade", "Database upgrade"), (Utc(11, 2, 4), WriteOp.WorkstreamLog, "my-app", null)],
            day.Writes.Select(write => (write.At.ToUniversalTime(), write.Kind, write.Target, write.Title)));
    }

    [Fact]
    public async Task A_write_made_offline_and_rebased_days_later_stays_on_the_day_it_was_made()
    {
        Commit("pages/trip-notes.md", "---\ntitle: Trip notes\n---\n", "page: new trip-notes", Utc(11, 6, 18), op: "o1", committed: Utc(11, 9, 8));

        var day = await Reads.DayAsync(new DateOnly(2026, 11, 6), TimeZoneInfo.Utc, CancellationToken.None);

        Assert.Equal(["trip-notes"], day.Writes.Select(write => write.Target));
    }

    [Fact]
    public async Task A_session_with_a_broken_opening_is_left_out_without_failing_the_day()
    {
        var at = Utc(11, 2, 10);
        SessionLines("workstation", "claude", at, $$"""{"ts":"{{at:O}}","role":"user","text":"cut \ud83d"}""");
        SessionLines("workstation", "claude", at, "[]");
        Session("workstation", "omp", at, "Still counted.");

        var day = await Reads.DayAsync(new DateOnly(2026, 11, 2), TimeZoneInfo.Utc, CancellationToken.None);

        Assert.Equal(["Still counted."], day.Sessions.Select(session => session.Title));
    }

    [Fact]
    public async Task A_session_whose_first_turn_cannot_be_read_is_named_by_the_next_one()
    {
        var at = Utc(11, 2, 10);
        SessionLines("workstation", "claude", at,
            "not json",
            $$"""{"ts":"{{at:O}}","role":"user","text":"cut \ud83d"}""",
            $$"""{"ts":"{{at:O}}","role":"user","text":"try again"}""");

        var day = await Reads.DayAsync(new DateOnly(2026, 11, 2), TimeZoneInfo.Utc, CancellationToken.None);

        Assert.Equal(["try again"], day.Sessions.Select(session => session.Title));
    }

    [Fact]
    public async Task A_session_near_utc_midnight_falls_on_the_local_day_of_the_zone_asked()
    {
        // 2026-11-01 17:30 UTC is the 2nd in Shanghai (01:30) and still the 1st in New York (12:30).
        Session("workstation", "claude", Utc(11, 1, 17, 30), "Why does the build fail?");

        var shanghai = await Reads.DayAsync(new DateOnly(2026, 11, 2), Shanghai, CancellationToken.None);
        var newYork = await Reads.DayAsync(new DateOnly(2026, 11, 1), NewYork, CancellationToken.None);
        var newYorkNext = await Reads.DayAsync(new DateOnly(2026, 11, 2), NewYork, CancellationToken.None);

        Assert.Single(shanghai.Sessions);
        Assert.Single(newYork.Sessions);
        Assert.Empty(newYorkNext.Sessions);
        Assert.Equal(
            [new DayCount(new DateOnly(2026, 11, 2), 1)],
            Reads.Days(new DateOnly(2026, 10, 1), new DateOnly(2026, 11, 30), Shanghai).Days);
    }

    [Fact]
    public async Task A_session_across_a_month_boundary_is_found_in_its_utc_month()
    {
        // 2026-11-30 20:00 New York is 2026-12-01 01:00 UTC: filed under 2026-12.
        Session("workstation", "omp", Utc(12, 1, 1), "Plan the release.");

        var day = await Reads.DayAsync(new DateOnly(2026, 11, 30), NewYork, CancellationToken.None);

        Assert.Equal("omp", Assert.Single(day.Sessions).Client);
    }

    [Fact]
    public async Task The_first_user_turn_is_shown_cut_and_sessions_without_one_are_left_out()
    {
        var filler = new string('x', 300);
        SessionLines("workstation", "claude", Utc(11, 2, 8),
            $$"""{"ts":"{{Utc(11, 2, 8):O}}","role":"assistant","text":"Hello."}""",
            $$"""{"ts":"{{Utc(11, 2, 8, 1):O}}","role":"tool","summary":"bash: ls"}""",
            $$"""{"ts":"{{Utc(11, 2, 8, 2):O}}","role":"user","text":"Fix the\nflaky test {{filler}}"}""");
        SessionLines("dev-box", "agy", Utc(11, 2, 9), $$"""{"ts":"{{Utc(11, 2, 9):O}}","role":"assistant","text":"Only me."}""");

        var day = await Reads.DayAsync(new DateOnly(2026, 11, 2), TimeZoneInfo.Utc, CancellationToken.None);

        var session = Assert.Single(day.Sessions);
        Assert.Equal(("workstation", "claude", Utc(11, 2, 8), Utc(11, 2, 8, 2)), (session.Machine, session.Client, session.Started.ToUniversalTime(), session.Ended.ToUniversalTime()));
        Assert.StartsWith("Fix the flaky test xxx", session.Title, StringComparison.Ordinal);
        Assert.Equal(ActivityReads.FirstLength, session.Title.Length);
        Assert.Equal([new DayCount(new DateOnly(2026, 11, 2), 1)], Reads.Days(new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 2), TimeZoneInfo.Utc).Days);
    }

    [Fact]
    public async Task A_first_turn_is_never_cut_through_an_emoji()
    {
        Session("workstation", "claude", Utc(11, 2, 10), new string('a', ActivityReads.FirstLength - 2) + "\ud83d\ude00 and more");

        var title = (await Reads.DayAsync(new DateOnly(2026, 11, 2), TimeZoneInfo.Utc, CancellationToken.None)).Sessions.Single().Title;

        Assert.Equal(new string('a', ActivityReads.FirstLength - 2) + "…", title);
    }

    [Fact]
    public void Counts_cover_at_most_eighteen_weeks()
    {
        var to = new DateOnly(2026, 11, 2);

        var allowed = Reads.Days(to.AddDays(1 - ActivityReads.MaxDays), to, TimeZoneInfo.Utc);
        var refused = Assert.Throws<TacitException>(() => Reads.Days(to.AddDays(-ActivityReads.MaxDays), to, TimeZoneInfo.Utc));

        Assert.Empty(allowed.Days);
        Assert.Equal(TacitError.RequestInvalid, refused.Error);
    }

    [Fact]
    public void The_latest_session_of_each_client_names_its_machine()
    {
        Session("workstation", "claude", Utc(10, 30, 8), "Earlier.");
        Session("dev-box", "claude", Utc(11, 1, 8), "Later, elsewhere.");
        Session("workstation", "omp", Utc(11, 2, 7), "Today.");

        var clients = Reads.Days(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 2), TimeZoneInfo.Utc).Clients;

        Assert.Equal(
            [("claude", "dev-box", Utc(11, 1, 8)), ("omp", "workstation", Utc(11, 2, 7))],
            clients.Select(client => (client.Client, client.Machine, client.Ended.ToUniversalTime())));
    }

    [Fact]
    public async Task Writes_extract_clean_excerpts_for_all_write_kinds()
    {
        Commit("pages/old-pool.md", "---\ntitle: Old pool\ntype: decision\n---\nOld settings.\n", "page: new old-pool", Utc(11, 1, 10), op: "w0");
        Commit("pages/db-pool.md", "---\ntitle: DB pool\ntype: decision\nverified: 2026-11-02\n---\n\nUse `max_conns=20` with **PgBouncer**; see [[old-pool|previous config]].\n", "page: new db-pool", Utc(11, 2, 1), op: "w1");
        Commit("pages/db-pool.md", "---\ntitle: DB pool\ntype: decision\nverified: 2026-11-02\nupdated: 2026-11-02\n---\n\nUse `max_conns=20` with **PgBouncer**; see [[old-pool|previous config]].\n\n## Limits\nCap idle timeout at 30s.\n\n## Sources\n- raw:dev-box/claude/2026-11/abc\n", "page: update db-pool", Utc(11, 2, 2), op: "w2");

        // Supersede changes both old and new files in one commit; excerpt must come from the new page.
        File.WriteAllText(Path.Combine(Context, "pages/old-pool.md"), "---\ntitle: Old pool\ntype: decision\ndeprecated: true\nreplaced_by: new-pool\n---\nOld settings.\n");
        TestHome.Git(Context, "add", "--", "pages/old-pool.md");
        Commit("pages/new-pool.md", "---\ntitle: New pool\ntype: decision\nsupersedes:\n  - old-pool\n---\nSwitch to transaction pooling.\n", "page: supersede old-pool with new-pool", Utc(11, 2, 3), op: "w3");

        Commit("workstreams/my-app.md", "---\nstatus: active\nsummary: \"Migrate billing service\"\n---\n\n## State\nShadow reads enabled in staging.\n", "ws: set my-app State", Utc(11, 2, 4), op: "w4");
        Commit("workstreams/my-app.md", "---\nstatus: active\nsummary: \"Migrate billing service\"\n---\n\n## State\nShadow reads enabled in staging.\n\n## Log\n- 2026-11-02 (dev-box): Verified zero diff across `10k` invoices.\n", "ws: log my-app", Utc(11, 2, 5), op: "w5");
        Commit("workstreams/my-app.md", "---\nstatus: paused\nsummary: \"Waiting on vendor webhook\"\n---\n\n## State\nShadow reads enabled in staging.\n\n## Log\n- 2026-11-02 (dev-box): Verified zero diff across `10k` invoices.\n", "ws: status my-app paused", Utc(11, 2, 6), op: "w6");
        Commit("persona.md", "## Must\n- Keep commit messages concise.\n\n## Domains\n\n### deploy\n> when touching deploy scripts\n\n#### Defaults\n- Dry-run migrations before applying.\n", "persona: add rule", Utc(11, 2, 7), op: "w7");
        Commit("workstreams/next-app.md", "---\nstatus: active\nsummary: \"Launch v2 indexer\"\n---\n\n## Background\nNew index.\n", "ws: new next-app", Utc(11, 2, 8), op: "w8");
        Commit("workstreams/next-app.md", "---\nstatus: active\nsummary: \"Launch v2 indexer\"\n---\n\n## Background\nNew index.\n\n## State\nTesting load.\n\n## Log\n- 2026-11-02 (dev-box): Indexed `5k` docs cleanly.\n", "ws: update next-app", Utc(11, 2, 9), op: "w9");
        Commit("workstreams/next-app.md", "---\nstatus: done\nsummary: \"Launch v2 indexer\"\n---\n\n## Background\nNew index.\n\n## State\nTesting load.\n\n## Log\n- 2026-11-02 (dev-box): Indexed `5k` docs cleanly.\n", "ws: update next-app", Utc(11, 2, 10), op: "w10");

        var day = await Reads.DayAsync(new DateOnly(2026, 11, 2), TimeZoneInfo.Utc, CancellationToken.None);

        Assert.Equal(
            [
                (WriteOp.PageNew, "Use max_conns=20 with PgBouncer; see previous config."),
                (WriteOp.PageUpdate, "Cap idle timeout at 30s."),
                (WriteOp.PageSupersede, "Switch to transaction pooling."),
                (WriteOp.WorkstreamSet, "Shadow reads enabled in staging."),
                (WriteOp.WorkstreamLog, "Verified zero diff across 10k invoices."),
                (WriteOp.WorkstreamStatus, "Waiting on vendor webhook"),
                (WriteOp.RuleAdd, "Keep commit messages concise."),
                (WriteOp.WorkstreamNew, "Launch v2 indexer"),
                (WriteOp.WorkstreamUpdate, "Indexed 5k docs cleanly."),
                (WriteOp.WorkstreamUpdate, "done"),
            ],
            day.Writes.Select(write => (write.Kind, write.Excerpt)));
    }

    [Fact]
    public async Task Write_excerpt_handles_metadata_only_commits_status_only_and_emoji_truncation()
    {
        Commit("pages/notes.md", "---\ntitle: Notes\ntype: reference\n---\nInitial body.\n\n## Sources\n- raw:dev-box/claude/2026-11/s1\n", "page: new notes", Utc(11, 1, 10), op: "m0");
        Commit("pages/notes.md", "---\ntitle: Notes\ntype: reference\ntags:\n  - ops\nupdated: 2026-11-02\n---\nInitial body.\n\n## Sources\n- raw:dev-box/claude/2026-11/s1\n- raw:dev-box/claude/2026-11/s2\n", "page: update notes", Utc(11, 2, 1), op: "m1");
        Commit("pages/prose-fields.md", "---\ntitle: Prose fields\ntype: reference\n---\nStatus: staging healthy.\n", "page: new prose-fields", Utc(11, 2, 2), op: "m2");
        Commit("pages/code-plus.md", "---\ntitle: Plus lines\ntype: reference\n---\n++ counter\n", "page: new code-plus", Utc(11, 2, 3), op: "m3");
        Commit("workstreams/my-app.md", "---\nstatus: active\n---\n", "ws: set my-app State", Utc(11, 1, 11), op: "m4");
        Commit("workstreams/my-app.md", "---\nstatus: done\n---\n", "ws: status my-app done", Utc(11, 2, 4), op: "m5");
        var longNote = new string('a', ActivityReads.FirstLength - 2) + "\ud83d\ude00 trailing";
        Commit("workstreams/my-app.md", $"---\nstatus: done\n---\n\n## Log\n- 2026-11-02 (dev-box): {longNote}\n", "ws: log my-app", Utc(11, 2, 5), op: "m6");

        var day = await Reads.DayAsync(new DateOnly(2026, 11, 2), TimeZoneInfo.Utc, CancellationToken.None);

        Assert.Equal(
            [
                (WriteOp.PageUpdate, (string?)null),
                (WriteOp.PageNew, "Status: staging healthy."),
                (WriteOp.PageNew, "++ counter"),
                (WriteOp.WorkstreamStatus, "done"),
                (WriteOp.WorkstreamLog, new string('a', ActivityReads.FirstLength - 2) + "…"),
            ],
            day.Writes.Select(write => (write.Kind, write.Excerpt)));
    }

    [Fact]
    public async Task Cross_month_large_resumed_session_groups_by_ended_time_and_surfaces_meta_title()
    {
        var started = Utc(10, 29, 9);
        var ended = Utc(11, 5, 14, 30);
        var lines = new List<string>
        {
            $$$"""{"ts":"{{{started:O}}}","role":"meta","title":"Migrate storage engine","cwd":"~/projects/my-app"}""",
            $$$"""{"ts":"{{{started:O}}}","role":"user","text":"Start planning the migration."}""",
        };
        // Exceed the 8 KB small-file shortcut so the O(1) tail seek path is exercised.
        var pad = new string('p', 400);
        for (var i = 0; i < 30; i++)
            lines.Add($$$"""{"ts":"{{{started.AddMinutes(i + 1):O}}}","role":"assistant","text":"Step {{{i}}}: {{{pad}}}"}""");
        lines.Add($$$"""{"ts":"{{{ended:O}}}","role":"assistant","text":"Finished in November."}""");

        SessionLines("workstation", "omp", started, [.. lines]);
        Session("workstation", "claude", Utc(11, 4, 8), "Earlier November chat.");
        var noTimePath = Path.Combine(Raw, "workstation", "claude", "2026-11", "no-time.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(noTimePath)!);
        File.WriteAllText(noTimePath, """{"role":"user","text":"Missing timestamp"}""" + "\n");

        var novDay = await Reads.DayAsync(new DateOnly(2026, 11, 5), TimeZoneInfo.Utc, CancellationToken.None);
        var octDay = await Reads.DayAsync(new DateOnly(2026, 10, 29), TimeZoneInfo.Utc, CancellationToken.None);
        var summary = Reads.Days(new DateOnly(2026, 10, 25), new DateOnly(2026, 11, 6), TimeZoneInfo.Utc);

        Assert.Empty(octDay.Sessions);
        var active = Assert.Single(novDay.Sessions);
        Assert.Equal(("Migrate storage engine", started, ended), (active.Title, active.Started.ToUniversalTime(), active.Ended.ToUniversalTime()));
        Assert.Contains(summary.Days, d => d == new DayCount(new DateOnly(2026, 11, 5), 1));
        Assert.Contains(summary.Clients, c => c.Client == "omp" && c.Ended.ToUniversalTime() == ended);

        using var index = new Search.SearchIndex(_home.PathFor("cache/index-cross.db"), Context, Raw, null);
        index.SyncAll();
        var memReads = new ContextReads(Context, Raw, "workstation", ["omp", "claude"], index);
        var novRaw = memReads.RawSessions(null, null, "2026-11");
        Assert.Equal(3, novRaw.Count);
        Assert.Equal("Migrate storage engine", novRaw[0].Title);
        Assert.Equal("Earlier November chat.", novRaw[1].Title);
        Assert.Null(novRaw[2].Ended);
        Assert.Equal(["Migrate storage engine"], memReads.RawSessions(null, null, "2026-11", limit: 1).Select(item => item.Title));
    }

    [Fact]
    public void Blank_meta_title_falls_back_consistently_and_invalid_timestamps_do_not_corrupt_ordering()
    {
        var at = Utc(11, 2, 10);
        var blankMetaSmall = Path.Combine(Raw, "workstation", "omp", "2026-11", "blank-small.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(blankMetaSmall)!);
        File.WriteAllText(blankMetaSmall,
            $$$"""{"ts":"{{{at:O}}}","role":"meta","title":"   "}""" + "\n"
            + $$$"""{"ts":"{{{at:O}}}","role":"user","text":"Fallback small title"}""" + "\n");

        var blankMetaLarge = Path.Combine(Raw, "workstation", "omp", "2026-11", "blank-large.jsonl");
        var largeLines = new List<string>
        {
            $$$"""{"ts":"{{{at.AddHours(1):O}}}","role":"meta","title":""}""",
            $$$"""{"ts":"{{{at.AddHours(1):O}}}","role":"user","text":"Fallback large title"}""",
        };
        var pad = new string('z', 400);
        for (var i = 0; i < 25; i++)
            largeLines.Add($$$"""{"ts":"{{{at.AddHours(1).AddMinutes(i + 1):O}}}","role":"assistant","text":"{{{pad}}}"}""");
        File.WriteAllText(blankMetaLarge, string.Join('\n', largeLines) + "\n");

        var badTs = Path.Combine(Raw, "workstation", "omp", "2026-11", "bad-ts.jsonl");
        File.WriteAllText(badTs, """{"ts":"invalid","role":"user","text":"Broken clock"}""" + "\n");

        Assert.Equal("Fallback small title", TranscriptFiles.ReadHeadTail(blankMetaSmall)?.Title);
        Assert.Equal("Fallback large title", TranscriptFiles.ReadHeadTail(blankMetaLarge)?.Title);

        using var index = new Search.SearchIndex(_home.PathFor("cache/index-blank.db"), Context, Raw, null);
        index.SyncAll();
        var memReads = new ContextReads(Context, Raw, "workstation", ["omp"], index);
        var sessions = memReads.RawSessions(null, "omp", "2026-11");
        Assert.Equal(["Fallback large title", "Fallback small title", "Broken clock"], sessions.Select(s => s.Title));
        Assert.Null(sessions[2].Ended);
    }
}
