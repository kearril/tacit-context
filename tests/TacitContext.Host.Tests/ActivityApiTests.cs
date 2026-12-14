using System.Net;

namespace TacitContext.Host.Tests;

public sealed class ActivityApiTests : TacitApiTestBase
{
    [Fact]
    public async Task A_day_lists_its_sessions_and_writes_without_candidate_fields()
    {
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, "/api/workstreams", new { name = "db-upgrade", summary = "Database upgrade" })).Status);

        // Commits carry the real time; the test clock's today is long past, so the day asked is the commit's own.
        var today = DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var day = await GetAsync($"/api/activity/{today}?zone=UTC");
        var past = await GetAsync("/api/activity/2026-10-30?zone=Asia/Shanghai");

        var write = Assert.Single(day["writes"]!.AsArray())!;
        Assert.Equal(("ws-new", "db-upgrade", "Database upgrade"), (write["kind"]!.GetValue<string>(), write["target"]!.GetValue<string>(), write["excerpt"]!.GetValue<string>()));
        Assert.Null(day["candidates"]);
        Assert.Null(day["earlierCandidates"]);
        var session = Assert.Single(past["sessions"]!.AsArray())!;
        Assert.Equal(("workstation", "claude", "line 1"), (session["machine"]!.GetValue<string>(), session["client"]!.GetValue<string>(), session["title"]!.GetValue<string>()));
        Assert.DoesNotContain("line 2", past.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Counts_answer_days_with_sessions_and_each_client_s_latest()
    {
        var counts = await GetAsync("/api/activity/days?from=2026-10-01&to=2026-11-02&zone=UTC");

        var day = Assert.Single(counts["days"]!.AsArray())!;
        Assert.Equal(("2026-10-30", 1), (day["date"]!.GetValue<string>(), day["sessions"]!.GetValue<int>()));
        var client = Assert.Single(counts["clients"]!.AsArray())!;
        Assert.Equal(("claude", "workstation"), (client["client"]!.GetValue<string>(), client["machine"]!.GetValue<string>()));
    }

    [Theory]
    [InlineData("/api/activity/days?from=2026-01-01&to=2026-11-02&zone=UTC")]
    [InlineData("/api/activity/days?from=2026-11-02&to=2026-11-01")]
    [InlineData("/api/activity/2026-11-02?zone=Mars/Olympus")]
    [InlineData("/api/activity/yesterday")]
    [InlineData("/api/activity/9999-12-31")]
    [InlineData("/api/activity/0001-01-01?zone=Asia/Shanghai")]
    [InlineData("/api/activity/days?from=9999-12-30&to=9999-12-31")]
    public async Task Requests_beyond_eighteen_weeks_or_with_a_bad_date_or_zone_are_refused(string path)
    {
        using var response = await _local.GetAsync(Url(path));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("RequestInvalid", (await Node(response))["error"]!.GetValue<string>());
    }
}
