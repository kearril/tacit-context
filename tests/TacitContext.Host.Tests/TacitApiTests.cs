using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using TacitContext.Core;
using TacitContext.Core.Service;
using TacitContext.Core.Settings;
using TacitContext.Core.Tests;

namespace TacitContext.Host.Tests;

public sealed class SeededRepoTemplate : IDisposable
{
    private readonly TestHome _template = new();

    public string Context => Path.Combine(_template.TacitHome, "context");
    public string Raw => Path.Combine(_template.TacitHome, "raw");

    public SeededRepoTemplate()
    {
        foreach (var repo in new[] { Context, Raw })
        {
            Directory.CreateDirectory(repo);
            TestHome.Git(repo, "init", "-q", "-b", "main");
        }
        File.WriteAllText(
            Path.Combine(Context, "persona.md"),
            "## Must\n- Answer in English.\n\n## Domain: linux\nTrigger: when working on Linux boxes\n\n### Must\n- {workstation} Use apt.\n- {server-box} Use dnf.\n- {omp} Keep output short.\n- {agy} Use the browser.\n");
        var session = Path.Combine(Raw, "workstation", "claude", "2026-10", "s1.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(session)!);
        File.WriteAllText(
            session,
            string.Join('\n', Enumerable.Range(1, 60).Select(n => $$"""{"ts":"2026-10-30T09:{{n % 60:00}}:00Z","role":"user","text":"line {{n}}"}""")) + "\n");
        foreach (var repo in new[] { Context, Raw })
        {
            TestHome.Git(repo, "add", ".");
            TestHome.Git(repo, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "init");
        }
    }

    public void Dispose() => _template.Dispose();
}

public abstract class TacitApiTestBase(SeededRepoTemplate template) : IClassFixture<SeededRepoTemplate>, IAsyncLifetime
{
    private protected virtual string Config => """
        machine:
          name: workstation
        models:
          embedding:
            url: http://localhost:9/v1
            model: stub
            apiKey: embed-secret
          decision:
            url: http://localhost:9/v1
            model: stub
        clients:
          - name: claude
            contextFile: ~/CLAUDE.md
          - name: agy
            contextFile: ~/.gemini/config/AGENTS.md
        """;

    private protected readonly TestHome _home = new();
    private protected readonly ReleaseDouble _releases = new();
    private protected TacitService _service = null!;
    private protected TestHostApp _host = null!;
    private protected HttpClient _local = null!;
    private protected HttpClient _remote = null!;
    private protected HttpClient _public = null!;
    private protected int _restarts;

    private protected TacitOptions Options => new()
    {
        TacitHome = _home.TacitHome,
        UserHome = _home.UserHome,
        HostName = "workstation",
        Time = _home.Clock,
        LatestReleaseAddress = _releases.Address,
        WebRoot = WebRoot,
    };

    /// <summary>The built web interface the host serves; empty until a test writes files into it.</summary>
    private protected string WebRoot => Path.Combine(_home.TacitHome, "web-dist");

    private string Context => Path.Combine(_home.TacitHome, "context");

    private string Raw => Path.Combine(_home.TacitHome, "raw");

    public async Task InitializeAsync()
    {
        TestHome.CopyDirectory(template.Context, Context);
        TestHome.CopyDirectory(template.Raw, Raw);
        File.WriteAllText(Path.Combine(_home.TacitHome, "config.yaml"), Config);

        var settings = SettingsLoader.Load(Options);
        _service = new TacitService(settings, _home.Clock, NullLogger.Instance,
            (_, _) => Task.FromResult<float[][]?>(null), (_, _, _, _) => Task.FromResult<IReadOnlyDictionary<string, double>?>(null));
        _service.Start(watch: false);
        await _service.IdleAsync();
        _host = await TestHostApp.StartAsync(_service, Options, restart: () => Interlocked.Increment(ref _restarts));
        _local = _host.CreateClient(TestHostApp.LocalIp);
        _remote = _host.CreateClient(TestHostApp.RemoteIp);
        _public = _host.CreateClient(TestHostApp.PublicIp);
    }

    public async Task DisposeAsync()
    {
        _local.Dispose();
        _remote.Dispose();
        _public.Dispose();
        await _host.DisposeAsync();
        await _service.DisposeAsync();
        _releases.Dispose();
        _home.Dispose();
    }

    private protected static Uri Url(string path) => new(new Uri("http://127.0.0.1/"), path);

    private protected static StringContent Json(object body) =>
        new(JsonSerializer.Serialize(body, new JsonSerializerOptions(JsonSerializerDefaults.Web)), Encoding.UTF8, "application/json");

    private protected static async Task<JsonNode> Node(HttpResponseMessage response) => JsonNode.Parse(await response.Content.ReadAsStringAsync())!;

    private protected async Task<JsonNode> GetAsync(string path)
    {
        using var response = await _local.GetAsync(Url(path));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await Node(response);
    }

    private protected async Task<(HttpStatusCode Status, JsonNode Body)> SendAsync(HttpMethod method, string path, object body, HttpClient? client = null)
    {
        using var request = new HttpRequestMessage(method, Url(path)) { Content = Json(body) };
        using var response = await (client ?? _local).SendAsync(request);
        return (response.StatusCode, await Node(response));
    }
}

public sealed class TacitApiTests(SeededRepoTemplate template) : TacitApiTestBase(template)
{
    [Fact]
    public async Task Status_answers_without_a_login_from_another_device()
    {
        using var response = await _remote.GetAsync(Url("/api/status"));
        var status = await Node(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("workstation", status["machine"]!.GetValue<string>());
        Assert.Equal(["context", "raw"], status["repos"]!.AsArray().Select(repo => repo!["repo"]!.GetValue<string>()));
        Assert.Equal("configFile", status["embedding"]!["key"]!.GetValue<string>());
        Assert.True(status["clients"]![0]!["injected"]!.GetValue<bool>());
        Assert.Equal(_home.TacitHome, status["files"]!["home"]!.GetValue<string>());
        Assert.Equal(Path.Combine(_home.TacitHome, "config.yaml"), status["files"]!["config"]!.GetValue<string>());
        Assert.Null(status["candidates"]);
        Assert.DoesNotContain("embed-secret", status.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Public_source_is_refused_by_the_host_middleware()
    {
        using var response = await _public.GetAsync(Url("/api/status"));
        var body = await Node(response);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("ApiSourceRefused", body["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task Guards_refuse_other_origins_foreign_hosts_and_non_json_writes()
    {
        using var origin = new HttpRequestMessage(HttpMethod.Get, Url("/api/status"));
        origin.Headers.TryAddWithoutValidation("Origin", "https://evil.example");
        using var refusedOrigin = await _local.SendAsync(origin);
        Assert.Equal(HttpStatusCode.Forbidden, refusedOrigin.StatusCode);

        using var host = new HttpRequestMessage(HttpMethod.Get, Url("/api/status"));
        host.Headers.Host = "evil.example";
        using var refusedHost = await _local.SendAsync(host);
        Assert.Equal(HttpStatusCode.Forbidden, refusedHost.StatusCode);

        using var text = await _local.PostAsync(Url("/api/sync"), new StringContent("{}", Encoding.UTF8, "text/plain"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, text.StatusCode);
    }

    [Fact]
    public async Task Pages_list_supports_workstream_filter_and_page_detail_returns_links_and_backlinks()
    {
        var pagesDir = Path.Combine(_home.TacitHome, "context", "pages");
        var wsDir = Path.Combine(_home.TacitHome, "context", "workstreams");
        Directory.CreateDirectory(pagesDir);
        Directory.CreateDirectory(wsDir);

        File.WriteAllText(Path.Combine(pagesDir, "older.md"), "---\ntitle: Older note\nsummary: Older summary\nupdated: 2026-01-01\n---\n\nLine one.\nLine two.\n");
        File.WriteAllText(Path.Combine(pagesDir, "zeta.md"), "---\ntitle: Zeta note\nsummary: Zeta summary\nupdated: 2026-10-15\n---\n\nReferences [[older]].\n");
        File.WriteAllText(Path.Combine(pagesDir, "alpha-ref.md"), "---\ntitle: Alpha ref\nsummary: Same date tie-break\nupdated: 2026-10-15\n---\n\nAlso references [[older]].\n");
        File.WriteAllText(Path.Combine(pagesDir, "code-only.md"), "---\ntitle: Code only\nsummary: Mentioned only in code\nupdated: 2026-01-02\n---\n\nBody.\n");
        File.WriteAllText(Path.Combine(pagesDir, "newer.md"), "---\ntitle: Newer note\nsummary: Newer summary\nupdated: 2026-10-20\n---\n\nSee [[zeta]], [[older]], [[newer]], [[missing]], `[[code-only]]` and [[zeta]].\n```md\n[[code-only]]\n```\n");
        File.WriteAllText(Path.Combine(pagesDir, "undated.md"), "---\ntitle: Undated note\nsummary: No date\n---\n\nStandalone body.\n");
        File.WriteAllBytes(Path.Combine(pagesDir, "broken-utf8.md"), [0xFF, 0xFE, 0x00]);

        File.WriteAllText(Path.Combine(wsDir, "done-ws.md"), "---\nstatus: done\nsummary: Done one\n---\n\n## References\n- [[older]]\n");
        File.WriteAllText(Path.Combine(wsDir, "active-ws.md"), "---\nstatus: active\nsummary: Active one\n---\n\n## State\nUsing [[older]] and [[newer]].\n");
        File.WriteAllText(Path.Combine(wsDir, "empty-ws.md"), "---\nstatus: paused\nsummary: Empty one\n---\n\n## State\nNo links.\n");

        var list = (await GetAsync("/api/pages"))["pages"]!.AsArray();
        Assert.Equal(["newer", "alpha-ref", "zeta", "code-only", "older", "undated"], list.Select(item => item!["slug"]!.GetValue<string>()));
        var olderListItem = Assert.Single(list, item => item!["slug"]!.GetValue<string>() == "older")!;
        Assert.Equal("pages/older.md", olderListItem["path"]!.GetValue<string>());
        Assert.Equal("Older summary", olderListItem["summary"]!.GetValue<string>());
        Assert.Equal(8, olderListItem["lines"]!.GetValue<int>());
        Assert.Equal(["active-ws", "done-ws"], olderListItem["workstreams"]!.AsArray().Select(w => w!["name"]!.GetValue<string>()));
        Assert.Equal(["active", "done"], olderListItem["workstreams"]!.AsArray().Select(w => w!["status"]!.GetValue<string>()));
        Assert.Equal(["Active one", "Done one"], olderListItem["workstreams"]!.AsArray().Select(w => w!["summary"]!.GetValue<string>()));
        var undatedItem = Assert.Single(list, item => item!["slug"]!.GetValue<string>() == "undated")!;
        Assert.Null(undatedItem["updated"]);
        Assert.Empty(undatedItem["workstreams"]!.AsArray());

        var byWs = (await GetAsync("/api/pages?ws=active-ws"))["pages"]!.AsArray();
        Assert.Equal(["newer", "older"], byWs.Select(item => item!["slug"]!.GetValue<string>()));

        var emptyWs = (await GetAsync("/api/pages?ws=empty-ws"))["pages"]!.AsArray();
        Assert.Empty(emptyWs);

        using var missingWs = await _local.GetAsync(Url("/api/pages?ws=no-such-ws"));
        Assert.Equal(HttpStatusCode.NotFound, missingWs.StatusCode);

        var newer = await GetAsync("/api/pages/newer");
        Assert.Equal("Newer note", newer["title"]!.GetValue<string>());
        Assert.Equal("Newer summary", newer["summary"]!.GetValue<string>());
        Assert.Equal("2026-10-20", newer["updated"]!.GetValue<string>());
        // Outgoing links preserve first-appearance order, deduplicate, and exclude self/missing/code-block links.
        Assert.Equal(["zeta", "older"], newer["links"]!.AsArray().Select(link => link!["slug"]!.GetValue<string>()));

        var older = await GetAsync("/api/pages/older");
        Assert.Contains("Line one.", older["text"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Empty(older["links"]!.AsArray());
        Assert.Equal(["active-ws", "done-ws"], older["referencedBy"]!["workstreams"]!.AsArray().Select(w => w!["name"]!.GetValue<string>()));
        // Backlink pages are sorted by updated desc, then slug asc (alpha-ref before zeta on 2026-10-15).
        Assert.Equal(["newer", "alpha-ref", "zeta"], older["referencedBy"]!["pages"]!.AsArray().Select(p => p!["slug"]!.GetValue<string>()));

        using var missing = await _local.GetAsync(Url("/api/pages/missing"));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Workstreams_read_and_status_endpoint_validates_repairs_and_is_idempotent()
    {
        var contextDir = Path.Combine(_home.TacitHome, "context");
        var pagesDir = Path.Combine(contextDir, "pages");
        var wsDir = Path.Combine(contextDir, "workstreams");
        Directory.CreateDirectory(pagesDir);
        Directory.CreateDirectory(wsDir);
        File.WriteAllText(Path.Combine(pagesDir, "cache.md"), "---\ntitle: Cache Guide\nsummary: Valkey setup\nupdated: 2026-10-15\n---\n\nUse Valkey.\n");
        File.WriteAllText(Path.Combine(wsDir, "done-ws.md"), "---\nstatus: done\nsummary: Done one\n---\n\n## Log\n- 2026-10-15 (workstation): Finished.\n");
        File.WriteAllText(Path.Combine(wsDir, "paused-ws.md"), "---\nstatus: paused\nsummary: Paused one\n---\n\n## State\nWaiting.\n");
        File.WriteAllText(Path.Combine(wsDir, "active-ws.md"), "---\nstatus: active\nsummary: Active one\n---\n\n## State\nSee [[cache|Cache]] and [[missing]].\n");
        File.WriteAllText(Path.Combine(wsDir, "broken-status.md"), "---\nstatus: bogus\nsummary: Keep this summary\n---\n\n## State\nExact body line.\n");
        File.WriteAllText(Path.Combine(wsDir, "missing-status.md"), "---\nsummary: Missing status key\n---\n\n## State\nPreserved body.\n");
        File.WriteAllText(Path.Combine(wsDir, "extra-key.md"), "---\nstatus: active\nextra: nope\n---\n\n## State\nMalformed.\n");
        File.WriteAllText(Path.Combine(wsDir, "no-header.md"), "## State\nNo frontmatter.\n");
        File.WriteAllText(Path.Combine(wsDir, "bad-yaml.md"), "---\nstatus: [unclosed\n---\n\n## State\nBroken yaml.\n");
        File.WriteAllText(Path.Combine(wsDir, "multiline-summary.md"), "---\nstatus: active\nsummary: |\n  line one\n  line two\n---\n\n## State\nMultiline summary.\n");
        File.WriteAllBytes(Path.Combine(wsDir, "bad-utf8.md"), [0xFF, 0xFE]);

        var list = (await GetAsync("/api/workstreams"))["workstreams"]!.AsArray();
        Assert.Equal(["active-ws", "bad-yaml", "extra-key", "missing-status", "multiline-summary", "no-header", "paused-ws", "done-ws", "broken-status"],
            list.Select(item => item!["name"]!.GetValue<string>()));

        var active = await GetAsync("/api/workstreams/active-ws");
        Assert.Equal("active", active["status"]!.GetValue<string>());
        Assert.Equal("Active one", active["summary"]!.GetValue<string>());
        var referenced = Assert.Single(active["referencedPages"]!.AsArray())!;
        Assert.Equal(("cache", "pages/cache.md", "Cache Guide", "Valkey setup"),
            (referenced["slug"]!.GetValue<string>(), referenced["path"]!.GetValue<string>(), referenced["title"]!.GetValue<string>(), referenced["summary"]!.GetValue<string>()));

        // An uncommitted hand edit is committed separately before the status commit under the repository lock.
        File.WriteAllText(Path.Combine(pagesDir, "hand-note.md"), "---\ntitle: Hand Note\nsummary: Edited by hand\nupdated: 2026-10-16\n---\n\nHand body.\n");
        var (okStatus, okBody) = await SendAsync(HttpMethod.Put, "/api/workstreams/active-ws/status", new { status = "paused" });
        Assert.Equal(HttpStatusCode.OK, okStatus);
        Assert.Equal("paused", okBody["status"]!.GetValue<string>());
        Assert.Equal("Active one", okBody["summary"]!.GetValue<string>());
        Assert.DoesNotContain("active-ws:", File.ReadAllText(Path.Combine(_home.UserHome, "CLAUDE.md")), StringComparison.Ordinal);
        var recentCommits = TestHome.Git(contextDir, "log", "-2", "--format=%s").Trim().Split('\n');
        Assert.Equal("workstream: active-ws status -> paused", recentCommits[0]);
        Assert.StartsWith("manual:", recentCommits[1], StringComparison.Ordinal);

        var commitsBefore = TestHome.Git(contextDir, "rev-list", "--count", "HEAD").Trim();
        var (idempotentStatus, _) = await SendAsync(HttpMethod.Put, "/api/workstreams/active-ws/status", new { status = "paused" });
        Assert.Equal(HttpStatusCode.OK, idempotentStatus);
        Assert.Equal(commitsBefore, TestHome.Git(contextDir, "rev-list", "--count", "HEAD").Trim());

        var (repairStatus, repairBody) = await SendAsync(HttpMethod.Put, "/api/workstreams/broken-status/status", new { status = "active" });
        Assert.Equal(HttpStatusCode.OK, repairStatus);
        Assert.Equal("active", repairBody["status"]!.GetValue<string>());
        var repairedText = File.ReadAllText(Path.Combine(wsDir, "broken-status.md"));
        Assert.Contains("status: active\nsummary: Keep this summary\n", repairedText, StringComparison.Ordinal);
        Assert.Contains("Exact body line.", repairedText, StringComparison.Ordinal);

        var (missingRepairStatus, missingRepairBody) = await SendAsync(HttpMethod.Put, "/api/workstreams/missing-status/status", new { status = "active" });
        Assert.Equal(HttpStatusCode.OK, missingRepairStatus);
        Assert.Equal("active", missingRepairBody["status"]!.GetValue<string>());
        Assert.Equal("---\nstatus: active\nsummary: Missing status key\n---\n\n## State\nPreserved body.\n", File.ReadAllText(Path.Combine(wsDir, "missing-status.md")));

        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Put, "/api/workstreams/active-ws/status", new { status = "bogus" })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Put, "/api/workstreams/active-ws/status", new { status = "active", extra = true })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Put, "/api/workstreams/missing/status", new { status = "active" })).Status);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SendAsync(HttpMethod.Put, "/api/workstreams/extra-key/status", new { status = "done" })).Status);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SendAsync(HttpMethod.Put, "/api/workstreams/no-header/status", new { status = "done" })).Status);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SendAsync(HttpMethod.Put, "/api/workstreams/bad-yaml/status", new { status = "done" })).Status);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SendAsync(HttpMethod.Put, "/api/workstreams/multiline-summary/status", new { status = "done" })).Status);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SendAsync(HttpMethod.Put, "/api/workstreams/bad-utf8/status", new { status = "done" })).Status);

        using var deletedSearch = await _local.PostAsync(Url("/api/pages/search"), Json(new { query = "cache" }));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, deletedSearch.StatusCode);
        using var deletedGraph = await _local.GetAsync(Url("/api/graph"));
        Assert.Equal(HttpStatusCode.NotFound, deletedGraph.StatusCode);
        using var deletedWsPost = await _local.PostAsync(Url("/api/workstreams"), Json(new { name = "x", summary = "y" }));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, deletedWsPost.StatusCode);
        using var deletedWsPut = await _local.PutAsync(Url("/api/workstreams/active-ws"), Json(new { status = "done" }));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, deletedWsPut.StatusCode);
    }

    [Fact]
    public async Task Persona_text_and_domain_rules_filter_by_machine_and_client()
    {
        Assert.Contains("Answer in English.", (await GetAsync("/api/persona"))["text"]!.GetValue<string>(), StringComparison.Ordinal);

        static string[] Rules(JsonNode view) => view["sections"]![0]!["rules"]!.AsArray().Select(rule => rule!.GetValue<string>()).ToArray();
        Assert.Equal(["Use apt.", "{omp} Keep output short.", "{agy} Use the browser."], Rules(await GetAsync("/api/persona/linux")));
        Assert.Equal(["Use apt.", "Keep output short."], Rules(await GetAsync("/api/persona/linux?client=omp")));
        Assert.Equal(["Use apt."], Rules(await GetAsync("/api/persona/linux?client=claude")));

        using var missing = await _local.GetAsync(Url("/api/persona/nonexistent"));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Transcripts_are_listed_and_read_in_pages()
    {
        var session = (await GetAsync("/api/raw?client=claude"))["sessions"]![0]!;
        Assert.Equal(("workstation/claude/2026-10/s1", 60), (session["id"]!.GetValue<string>(), session["entries"]!.GetValue<int>()));
        Assert.Equal(("workstation", "claude", "line 1"), (session["machine"]!.GetValue<string>(), session["client"]!.GetValue<string>(), session["title"]!.GetValue<string>()));

        var boxDir = Path.Combine(_home.TacitHome, "raw", "box", "omp", "2026-11");
        Directory.CreateDirectory(boxDir);
        File.WriteAllText(Path.Combine(boxDir, "s2.jsonl"), """
            {"ts":"2026-11-02T08:00:00Z","role":"tool","summary":"bash: ls"}
            {"ts":"2026-11-02T08:01:00Z","role":"user","text":"why\n  so   slow?"}
            """ + "\n");
        File.WriteAllText(Path.Combine(boxDir, "s3.jsonl"), """
            {"ts":"2026-11-03T08:00:00Z","role":"user","text":"try again"}
            """ + "\n");
        _service.Reindex();

        var boxSessions = (await GetAsync("/api/raw?machine=box"))["sessions"]!.AsArray();
        Assert.Equal(["box/omp/2026-11/s3", "box/omp/2026-11/s2"], boxSessions.Select(item => item!["id"]!.GetValue<string>()));
        Assert.Equal("why so slow?", boxSessions[1]!["title"]!.GetValue<string>());

        // Limit caps the returned sessions, reports the pre-limit total, and filters by local date range.
        var limitedBox = await GetAsync("/api/raw?machine=box&limit=1");
        Assert.Single(limitedBox["sessions"]!.AsArray());
        Assert.Equal(2, limitedBox["total"]!.GetValue<int>());
        var fullMonth = await GetAsync("/api/raw?machine=box&since=2026-11-01&until=2026-11-30&limit=1");
        Assert.Single(fullMonth["sessions"]!.AsArray());
        Assert.Equal(2, fullMonth["total"]!.GetValue<int>());
        var singleDay = await GetAsync("/api/raw?machine=box&since=2026-11-02&until=2026-11-02");
        Assert.Equal(["box/omp/2026-11/s2"], singleDay["sessions"]!.AsArray().Select(item => item!["id"]!.GetValue<string>()));
        Assert.Equal(1, singleDay["total"]!.GetValue<int>());
        Assert.Equal(HttpStatusCode.BadRequest, (await _local.GetAsync(Url("/api/raw?since=2026-11-10&until=2026-11-09"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _local.GetAsync(Url("/api/raw?limit=0"))).StatusCode);

        var first = await GetAsync("/api/raw/lines?id=workstation/claude/2026-10/s1&limit=10");
        Assert.Equal(10, first["lines"]!.AsArray().Count);
        var range = await GetAsync("/api/raw/lines?id=" + Uri.EscapeDataString("raw:workstation/claude/2026-10/s1#L40-52"));
        Assert.Equal((40, 52), (range["from"]!.GetValue<int>(), range["to"]!.GetValue<int>()));
        Assert.Equal("line 1", range["title"]!.GetValue<string>());
        Assert.Contains("line 40", range["lines"]![0]!.GetValue<string>(), StringComparison.Ordinal);

        // --to without --from reads 1..to without the default 50-line cap; --tail reads the last N lines.
        var toFiftyFive = await GetAsync("/api/raw/lines?id=workstation/claude/2026-10/s1&to=55");
        Assert.Equal((1, 55, 55), (toFiftyFive["from"]!.GetValue<int>(), toFiftyFive["to"]!.GetValue<int>(), toFiftyFive["lines"]!.AsArray().Count));
        var hugeLimitWithTo = await GetAsync($"/api/raw/lines?id=workstation/claude/2026-10/s1&from=2&to=5&limit={int.MaxValue}");
        Assert.Equal((2, 5, 4), (hugeLimitWithTo["from"]!.GetValue<int>(), hugeLimitWithTo["to"]!.GetValue<int>(), hugeLimitWithTo["lines"]!.AsArray().Count));
        var tail = await GetAsync("/api/raw/lines?id=workstation/claude/2026-10/s1&tail=5");
        Assert.Equal((56, 60, 5), (tail["from"]!.GetValue<int>(), tail["to"]!.GetValue<int>(), tail["lines"]!.AsArray().Count));

        // Conflicting or invalid line range parameters return 400.
        Assert.Equal(HttpStatusCode.BadRequest, (await _local.GetAsync(Url("/api/raw/lines?id=workstation/claude/2026-10/s1&from=10&tail=5"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _local.GetAsync(Url("/api/raw/lines?id=" + Uri.EscapeDataString("workstation/claude/2026-10/s1#L0-5")))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _local.GetAsync(Url("/api/raw/lines?id=" + Uri.EscapeDataString("workstation/claude/2026-10/s1#L10-5")))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _local.GetAsync(Url("/api/raw/lines?id=" + Uri.EscapeDataString("workstation/claude/2026-10/s1#L1-5") + "&from=1"))).StatusCode);

        using var missing = await _local.GetAsync(Url("/api/raw/lines?id=workstation/claude/2026-10/none"));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Raw_search_and_find_answer_and_validate_inputs()
    {
        var (rawStatus, rawAnswer) = await SendAsync(HttpMethod.Post, "/api/raw/search", new { query = "line 40" });
        Assert.Equal(HttpStatusCode.OK, rawStatus);
        Assert.False(rawAnswer.AsObject().ContainsKey("session"));
        var rawItem = rawAnswer["items"]![0]!.AsObject();
        Assert.Equal("workstation/claude/2026-10/s1", rawItem["source"]!.GetValue<string>());
        Assert.False(rawItem.ContainsKey("secondaryRange"));

        var (findStatus, findAnswer) = await SendAsync(HttpMethod.Post, "/api/raw/find", new { query = "line 40", sort = "RECENT" });
        Assert.Equal(HttpStatusCode.OK, findStatus);
        Assert.False(findAnswer.AsObject().ContainsKey("session"));
        Assert.Equal("workstation/claude/2026-10/s1", findAnswer["items"]![0]!["source"]!.GetValue<string>());
        Assert.Null(findAnswer["items"]![0]!["probability"]);
        Assert.Empty(findAnswer["notes"]!.AsArray());

        var (nullSortStatus, _) = await SendAsync(HttpMethod.Post, "/api/raw/find", new { query = "line 40", sort = (string?)null });
        Assert.Equal(HttpStatusCode.OK, nullSortStatus);

        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, "/api/raw/search", new { query = " " })).Status);
        var (badFindStatus, badFindBody) = await SendAsync(HttpMethod.Post, "/api/raw/find", new { query = "line", sort = "foo" });
        Assert.Equal(HttpStatusCode.BadRequest, badFindStatus);
        var message = badFindBody["message"]!.GetValue<string>();
        Assert.Contains("recent", message, StringComparison.Ordinal);
        Assert.Contains("relevance", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Raw_search_route_serializes_secondaryRange_from_merged_multi_chunk_decision()
    {
        using var home = new TestHome();
        foreach (var dir in new[] { Path.Combine(home.TacitHome, "context"), Path.Combine(home.TacitHome, "raw") })
        {
            Directory.CreateDirectory(dir);
            TestHome.Git(dir, "init", "-q", "-b", "main");
        }
        File.WriteAllText(Path.Combine(home.TacitHome, "config.yaml"), Config);

        var sessionPath = Path.Combine(home.TacitHome, "raw", "workstation", "claude", "2026-10", "multi.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(sessionPath)!);
        var filler = new string('x', 1300);
        File.WriteAllText(sessionPath, string.Join('\n', [
            """{"ts":"2026-10-30T09:00:00Z","role":"meta","title":"Multi chunk","cwd":"/work/my-app"}""",
            """{"ts":"2026-10-30T09:00:00Z","role":"user","text":"First multi_route_marker turn"}""",
            $$"""{"ts":"2026-10-30T09:01:00Z","role":"assistant","text":"First reply multi_route_marker {{filler}}"}""",
            """{"ts":"2026-10-30T09:02:00Z","role":"user","text":"Second multi_route_marker turn"}""",
            $$"""{"ts":"2026-10-30T09:03:00Z","role":"assistant","text":"Second reply multi_route_marker {{filler}}"}""",
        ]) + "\n");

        var opts = new TacitOptions
        {
            TacitHome = home.TacitHome,
            UserHome = home.UserHome,
            HostName = "workstation",
            Time = home.Clock,
            LatestReleaseAddress = _releases.Address,
            WebRoot = WebRoot,
        };
        var settings = SettingsLoader.Load(opts);
        await using var service = new TacitService(
            settings,
            home.Clock,
            NullLogger.Instance,
            (_, _) => Task.FromResult<float[][]?>(null),
            (_, _, options, _) =>
            {
                var probs = new Dictionary<string, double>(StringComparer.Ordinal) { ["none"] = 0.05 };
                var idx = 0;
                foreach (var key in options.Keys.Where(k => k != "none"))
                    probs[key] = idx++ == 0 ? 0.50 : 0.25;
                return Task.FromResult<IReadOnlyDictionary<string, double>?>(probs);
            });
        service.Start(watch: false);
        await service.IdleAsync();
        await using var host = await TestHostApp.StartAsync(service, opts, restart: () => { });
        using var client = host.CreateClient(TestHostApp.LocalIp);

        var (status, body) = await SendAsync(HttpMethod.Post, "/api/raw/search", new { query = "multi_route_marker" }, client);
        Assert.Equal(HttpStatusCode.OK, status);
        var item = Assert.Single(body["items"]!.AsArray())!.AsObject();
        Assert.Equal("workstation/claude/2026-10/multi", item["source"]!.GetValue<string>());
        Assert.Equal(0.75, item["probability"]!.GetValue<double>(), precision: 6);
        var secondary = item["secondaryRange"]!.AsObject();
        Assert.True(secondary["lineFrom"]!.GetValue<int>() > item["lineTo"]!.GetValue<int>());
        Assert.True(secondary["lineTo"]!.GetValue<int>() >= secondary["lineFrom"]!.GetValue<int>());
        Assert.Contains("   Also: #L", body["text"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Shutdown_accepts_loopback_and_ipv4_mapped_loopback_but_refuses_non_loopback_and_wrong_content_type()
    {
        var shutdownCalls = 0;
        var opts = new TacitOptions
        {
            TacitHome = _home.TacitHome,
            UserHome = _home.UserHome,
            HostName = "workstation",
            Time = _home.Clock,
            LatestReleaseAddress = _releases.Address,
            WebRoot = WebRoot,
            ServiceManaged = true,
        };
        var settings = SettingsLoader.Load(opts);
        await using var managedService = new TacitService(
            settings, _home.Clock, NullLogger.Instance,
            (_, _) => Task.FromResult<float[][]?>(null),
            (_, _, _, _) => Task.FromResult<IReadOnlyDictionary<string, double>?>(null),
            managed: true);
        managedService.Start(watch: false);
        await managedService.IdleAsync();
        await using var host = await TestHostApp.StartAsync(managedService, opts, restart: () => { }, shutdown: () => Interlocked.Increment(ref shutdownCalls));

        using var localClient = host.CreateClient(TestHostApp.LocalIp);
        var statusReply = JsonNode.Parse(await localClient.GetStringAsync("/api/status"))!;
        Assert.Equal(Environment.ProcessId, statusReply["pid"]!.GetValue<int>());
        Assert.True(statusReply["managed"]!.GetValue<bool>());

        // Non-loopback private network peer is refused with 403.
        using var remoteClient = host.CreateClient("192.168.1.50", host: "workstation");
        var (remoteStatus, remoteBody) = await SendAsync(HttpMethod.Post, "/api/shutdown", new { }, remoteClient);
        Assert.Equal(HttpStatusCode.Forbidden, remoteStatus);
        Assert.Equal("ApiSourceRefused", remoteBody["error"]!.GetValue<string>());
        Assert.Equal(0, Volatile.Read(ref shutdownCalls));

        // Missing application/json is refused with 415.
        using var plainRequest = new HttpRequestMessage(HttpMethod.Post, "/api/shutdown")
        {
            Content = new StringContent("{}", Encoding.UTF8, "text/plain"),
        };
        using var plainResponse = await localClient.SendAsync(plainRequest);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, plainResponse.StatusCode);
        Assert.Equal(0, Volatile.Read(ref shutdownCalls));

        // IPv4-mapped IPv6 loopback is accepted with 202.
        using var mappedLoopback = host.CreateClient("::ffff:127.0.0.1");
        var (mappedStatus, mappedBody) = await SendAsync(HttpMethod.Post, "/api/shutdown", new { }, mappedLoopback);
        Assert.Equal(HttpStatusCode.Accepted, mappedStatus);
        Assert.Contains("Shutting down", mappedBody["message"]!.GetValue<string>(), StringComparison.Ordinal);
        for (var i = 0; i < 100 && Volatile.Read(ref shutdownCalls) < 1; i++)
            await Task.Delay(20);
        Assert.Equal(1, Volatile.Read(ref shutdownCalls));

        // Standard IPv4 loopback is accepted with 202.
        var (okStatus, _) = await SendAsync(HttpMethod.Post, "/api/shutdown", new { }, localClient);
        Assert.Equal(HttpStatusCode.Accepted, okStatus);
        for (var i = 0; i < 100 && Volatile.Read(ref shutdownCalls) < 2; i++)
            await Task.Delay(20);
        Assert.Equal(2, Volatile.Read(ref shutdownCalls));

        // Host without shutdown callback returns 400.
        var (noShutdownStatus, _) = await SendAsync(HttpMethod.Post, "/api/shutdown", new { });
        Assert.Equal(HttpStatusCode.BadRequest, noShutdownStatus);
    }

    [Fact]
    public async Task Settings_show_values_defaults_and_sources_without_any_key()
    {
        using var response = await _local.GetAsync(Url("/api/settings"));
        var text = await response.Content.ReadAsStringAsync();
        var settings = JsonNode.Parse(text)!;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("embed-secret", text, StringComparison.Ordinal);
        Assert.Equal("configFile", settings["embedding"]!["apiKey"]!["source"]!.GetValue<string>());
        Assert.Null(settings["decision"]!["apiKey"]!["source"]);
        Assert.Equal(SettingsLoader.EmbeddingKeyVariable, settings["embedding"]!["apiKey"]!["variable"]!.GetValue<string>());
        var topK = settings["topK"]!;
        Assert.Equal((5, 5, "default", true), (topK["value"]!.GetValue<int>(), topK["default"]!.GetValue<int>(), topK["source"]!.GetValue<string>(), topK["editable"]!.GetValue<bool>()));
        var machine = settings["machineName"]!;
        Assert.Equal(("workstation", "file", false), (machine["value"]!.GetValue<string>(), machine["source"]!.GetValue<string>(), machine["editable"]!.GetValue<bool>()));
        Assert.False(settings["port"]!["editable"]!.GetValue<bool>());
        Assert.Equal(2, settings["clients"]!["value"]!.AsArray().Count);
        Assert.Equal("~/CLAUDE.md", settings["clients"]!["value"]![0]!["contextFile"]!.GetValue<string>());

        var presets = settings["presets"]!.AsArray();
        Assert.Equal(["claude", "codex", "opencode", "pi", "omp", "agy", "dsh", "hermes"], presets.Select(preset => preset!["name"]!.GetValue<string>()));
        Assert.Equal(Path.Combine(_home.UserHome, ".claude", "CLAUDE.md"), presets[0]!["contextFile"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_draft_model_is_probed_as_typed_without_touching_config_yaml()
    {
        using var models = new ModelDouble();
        var config = Path.Combine(_home.TacitHome, "config.yaml");
        var before = File.ReadAllText(config);

        var saved = await SendAsync(HttpMethod.Post, "/api/probe", new { role = "embedding", url = models.EmbeddingUrl.ToString(), model = "draft" });
        var typed = await SendAsync(HttpMethod.Post, "/api/probe", new { role = "decision", url = models.DecisionUrl.ToString(), model = "draft", provider = "generic", apiKey = "typed-key" });
        var down = await SendAsync(HttpMethod.Post, "/api/probe", new { role = "decision", url = "http://127.0.0.1:9/v1/systemone", model = "draft" });
        var wrong = await SendAsync(HttpMethod.Post, "/api/probe", new { role = "embedding", url = "ftp://models", model = "draft" });

        Assert.Equal(HttpStatusCode.OK, saved.Status);
        var result = Assert.Single(saved.Body["results"]!.AsArray())!;
        Assert.Equal(("embedding", "succeeded"), (result["role"]!.GetValue<string>(), result["outcome"]!.GetValue<string>()));
        Assert.Equal("succeeded", typed.Body["results"]![0]!["outcome"]!.GetValue<string>());
        Assert.Equal("Bearer typed-key", models.LastAuthorization);
        Assert.Equal(("failed", "network"), (down.Body["results"]![0]!["outcome"]!.GetValue<string>(), down.Body["results"]![0]!["failure"]!.GetValue<string>()));
        Assert.Equal(HttpStatusCode.BadRequest, wrong.Status);
        Assert.Equal(before, File.ReadAllText(config));

        // A key left out is the one config.yaml holds, as the model would use it once saved.
        await SendAsync(HttpMethod.Post, "/api/probe", new { role = "embedding", url = models.EmbeddingUrl.ToString(), model = "draft" });
        Assert.Equal("Bearer embed-secret", models.LastAuthorization);

        // A key marked to be cleared is not sent, as the model would go without it once saved.
        await SendAsync(HttpMethod.Post, "/api/probe", new { role = "embedding", url = models.EmbeddingUrl.ToString(), model = "draft", clearApiKey = true });
        Assert.Null(models.LastAuthorization);
    }

    [Fact]
    public async Task A_probe_without_a_body_tries_the_models_config_yaml_holds()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Url("/api/probe")) { Content = new StringContent("", Encoding.UTF8, "application/json") };
        using var response = await _local.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["embedding", "decision"], (await Node(response))["results"]!.AsArray().Select(result => result!["role"]!.GetValue<string>()));
    }

    [Fact]
    public async Task Settings_are_saved_from_another_device_and_wait_for_a_restart()
    {
        var settings = await GetAsync("/api/settings");
        var hash = settings["hash"]!.GetValue<string>();
        Assert.False((await GetAsync("/api/status"))["restartNeeded"]!.GetValue<bool>());

        var saved = await SendAsync(HttpMethod.Put, "/api/settings", new { hash, changes = new { description = "Main box" } }, _remote);

        Assert.Equal(HttpStatusCode.OK, saved.Status);
        Assert.True(saved.Body["restartNeeded"]!.GetValue<bool>());
        Assert.Contains("description: Main box", File.ReadAllText(Path.Combine(_home.TacitHome, "config.yaml")), StringComparison.Ordinal);
        Assert.True((await GetAsync("/api/status"))["restartNeeded"]!.GetValue<bool>());
    }

    [Fact]
    public async Task A_preset_client_is_saved_and_a_setting_the_page_cannot_change_is_refused()
    {
        var settings = await GetAsync("/api/settings");
        var hash = settings["hash"]!.GetValue<string>();
        var omp = settings["presets"]!.AsArray().Single(preset => preset!["name"]!.GetValue<string>() == "omp")!;
        var before = File.ReadAllText(Path.Combine(_home.TacitHome, "config.yaml"));

        var port = await SendAsync(HttpMethod.Put, "/api/settings", new { hash, changes = new { port = 1 } });
        var contextPath = await SendAsync(HttpMethod.Put, "/api/settings", new { hash, changes = new { contextPath = "/elsewhere" } });
        var retiredSessionsDir = await SendAsync(HttpMethod.Put, "/api/settings", new { hash, changes = new { clients = new[] { new { name = "claude", contextFile = "~/CLAUDE.md", sessionsDir = "~/.claude/projects" } } } });
        Assert.Equal(HttpStatusCode.BadRequest, port.Status);
        Assert.Equal(HttpStatusCode.BadRequest, contextPath.Status);
        Assert.Equal(HttpStatusCode.BadRequest, retiredSessionsDir.Status);
        Assert.Equal(before, File.ReadAllText(Path.Combine(_home.TacitHome, "config.yaml")));

        var clients = settings["clients"]!["value"]!.AsArray().Select(client => client!.DeepClone()).Append(omp.DeepClone()).ToList();
        foreach (var client in clients.Skip(2).OfType<JsonObject>())
            client.Remove("label");
        var added = await SendAsync(HttpMethod.Put, "/api/settings", new { hash, changes = new { clients } });

        Assert.Equal(HttpStatusCode.OK, added.Status);
        Assert.Equal(3, (await GetAsync("/api/settings"))["clients"]!["value"]!.AsArray().Count);
    }

    [Fact]
    public async Task Restart_answers_first_then_asks_the_service_to_restart()
    {
        _service.SetRestartState(appliedGeneration: 0, generation: 1, problem: "The restart kept the running settings: port 1 is in use.");
        using var request = new HttpRequestMessage(HttpMethod.Post, Url("/api/restart")) { Content = Json(new { }) };
        using var response = await _local.SendAsync(request);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.True(response.Headers.ConnectionClose);
        for (var i = 0; i < 100 && Volatile.Read(ref _restarts) == 0; i++)
            await Task.Delay(20);
        Assert.Equal(1, Volatile.Read(ref _restarts));
        var status = await GetAsync("/api/status");
        Assert.Null(status["restartProblem"]);
        // Generation drops back to appliedGeneration while the new restart is in flight so earlier pollers cannot misread null problem as success.
        Assert.Equal(0, status["generation"]!.GetValue<int>());
    }

    [Fact]
    public async Task Real_kestrel_listener_serves_loopback_detects_taken_port_and_closes_on_restart()
    {
        var restarts = 0;
        await using var host = await TacitHost.TryStartAsync(
                _service, Options, 0, IPAddress.Loopback, NullLoggerProvider.Instance, TacitHost.IsLoopback,
                restart: () => Interlocked.Increment(ref restarts))
            ?? throw new InvalidOperationException("Port 0 is never in use.");
        using var client = new HttpClient { BaseAddress = host.Endpoint };

        Assert.True(TacitHost.PortTaken(host.Endpoint.Port));

        using var status = await client.GetAsync("/api/status");
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);

        using var restart = await client.PostAsync("/api/restart", Json(new { }));
        Assert.Equal(HttpStatusCode.Accepted, restart.StatusCode);
        Assert.True(restart.Headers.ConnectionClose);
        for (var i = 0; i < 100 && Volatile.Read(ref restarts) == 0; i++)
            await Task.Delay(20);
        Assert.Equal(1, Volatile.Read(ref restarts));
    }

    [Fact]
    public async Task A_configured_model_that_does_not_answer_notes_degraded_searches()
    {
        var search = await SendAsync(HttpMethod.Post, "/api/raw/search", new { query = "line 40" });

        Assert.Equal(HttpStatusCode.OK, search.Status);
        var notes = search.Body["notes"]!.AsArray().Select(note => note!.GetValue<string>()).ToList();
        Assert.Contains(notes, note => note.Contains("full-text only", StringComparison.Ordinal));
        Assert.Contains(notes, note => note.Contains("unranked", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sync_scan_and_reindex_answer()
    {
        var sync = await SendAsync(HttpMethod.Post, "/api/sync", new { repo = "context" });
        Assert.Equal("local", sync.Body["repos"]![0]!["state"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, "/api/raw/scan", new { dryRun = true })).Status);
        var reindex = await SendAsync(HttpMethod.Post, "/api/reindex", new { });
        Assert.Equal(1, reindex.Body["transcripts"]!.GetValue<int>());
        Assert.False(reindex.Body.AsObject().ContainsKey("pages"));
    }

    [Fact]
    public async Task Forwarded_headers_do_not_make_another_device_count_as_this_machine()
    {
        // Only a local request may name localhost; trusting X-Forwarded-For would let another device claim to be one.
        using var request = new HttpRequestMessage(HttpMethod.Get, Url("/api/status"));
        request.Headers.Host = "localhost";
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", "127.0.0.1");
        request.Headers.TryAddWithoutValidation("X-Forwarded-Host", "127.0.0.1");
        request.Headers.TryAddWithoutValidation("X-Real-IP", "127.0.0.1");
        using var response = await _remote.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("ApiHostRefused", (await Node(response))["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task Allowed_hosts_accept_configured_names_from_another_device_and_still_refuse_others()
    {
        await using var host = await TestHostApp.StartAsync(_service, Options, ["dev-box", "dev-box.tailnet.ts.net"]);
        using var remote = host.CreateClient(TestHostApp.RemoteIp);

        using var allowed = new HttpRequestMessage(HttpMethod.Get, Url("/api/status"));
        allowed.Headers.Host = "DEV-BOX";
        allowed.Headers.TryAddWithoutValidation("Origin", "http://DEV-BOX");
        using var allowedResponse = await remote.SendAsync(allowed);

        using var unknown = new HttpRequestMessage(HttpMethod.Get, Url("/api/status"));
        unknown.Headers.Host = "evil.example";
        unknown.Headers.TryAddWithoutValidation("Origin", "http://evil.example");
        using var unknownResponse = await remote.SendAsync(unknown);

        Assert.Equal(HttpStatusCode.OK, allowedResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, unknownResponse.StatusCode);
    }

    [Fact]
    public async Task A_body_without_a_required_field_is_a_bad_request()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, "/api/raw/search", new { })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Put, "/api/settings", new { })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Put, "/api/workstreams/app/status", new { })).Status);
    }

    [Fact]
    public async Task Update_check_answers_with_the_latest_release()
    {
        _releases.Latest("v9.1.0");

        Assert.Equal("9.1.0", (await GetAsync("/api/update-check"))["latestVersion"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("../../etc/x/y")]
    [InlineData("a/b/c/..")]
    [InlineData("a\\..\\../b/c/d")]
    [InlineData("C:\\Users/u/.claude/s")]
    [InlineData("foo")]
    [InlineData("abc12")]
    public async Task Transcript_ids_cannot_leave_raw_and_return_bad_request_uniformly(string id)
    {
        var escaped = Uri.EscapeDataString(id);
        using var linesRes = await _local.GetAsync(Url("/api/raw/lines?id=" + escaped));
        using var outlineRes = await _local.GetAsync(Url("/api/raw/outline?id=" + escaped));
        var (locateStatus, locateBody) = await SendAsync(HttpMethod.Post, "/api/raw/locate", new { id, query = "line" });
        var (clearStatus, clearBody) = await SendAsync(HttpMethod.Post, "/api/raw/clear", new { id });

        Assert.Equal(HttpStatusCode.BadRequest, linesRes.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, outlineRes.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, locateStatus);
        Assert.Equal(HttpStatusCode.BadRequest, clearStatus);
        Assert.Equal("RequestInvalid", locateBody["error"]!.GetValue<string>());
        Assert.Equal("RequestInvalid", clearBody["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task Raw_endpoints_consistently_handle_whitespace_disallowed_line_ranges_missing_and_unknown_json_fields()
    {
        const string validId = "workstation/claude/2026-10/s1";
        var withSpaces = $"  raw:{validId}  ";

        // Trimmed ids succeed across lines, outline, and locate.
        var trimmedLines = await GetAsync("/api/raw/lines?id=" + Uri.EscapeDataString(withSpaces) + "&limit=2");
        Assert.Equal(validId, trimmedLines["id"]!.GetValue<string>());
        var trimmedOutline = await GetAsync("/api/raw/outline?id=" + Uri.EscapeDataString(withSpaces));
        Assert.Equal(validId, trimmedOutline["id"]!.GetValue<string>());
        var (trimmedLocateStatus, trimmedLocate) = await SendAsync(HttpMethod.Post, "/api/raw/locate", new { id = withSpaces, query = "line 40" });
        Assert.Equal(HttpStatusCode.OK, trimmedLocateStatus);
        Assert.Equal(validId, trimmedLocate["session"]!["source"]!.GetValue<string>());

        // Disallowed #L fragments return 400 with explicit #L rejection across outline, locate, and clear.
        var hashId = $"raw:{validId}#L1-5";
        using var hashOutlineRes = await _local.GetAsync(Url("/api/raw/outline?id=" + Uri.EscapeDataString(hashId)));
        Assert.Equal(HttpStatusCode.BadRequest, hashOutlineRes.StatusCode);
        Assert.Contains("#L", await hashOutlineRes.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var (hashLocateStatus, hashLocateBody) = await SendAsync(HttpMethod.Post, "/api/raw/locate", new { id = hashId, query = "line" });
        Assert.Equal(HttpStatusCode.BadRequest, hashLocateStatus);
        Assert.Contains("#L", hashLocateBody["message"]!.GetValue<string>(), StringComparison.Ordinal);

        var (hashClearStatus, hashClearBody) = await SendAsync(HttpMethod.Post, "/api/raw/clear", new { id = hashId });
        Assert.Equal(HttpStatusCode.BadRequest, hashClearStatus);
        Assert.Contains("#L", hashClearBody["message"]!.GetValue<string>(), StringComparison.Ordinal);

        // Well-formed but nonexistent ids return 404 across all 4 endpoints.
        foreach (var missingId in new[] { "workstation/claude/2026-10/nope", "deadbeef" })
        {
            var esc = Uri.EscapeDataString(missingId);
            Assert.Equal(HttpStatusCode.NotFound, (await _local.GetAsync(Url("/api/raw/lines?id=" + esc))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await _local.GetAsync(Url("/api/raw/outline?id=" + esc))).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, "/api/raw/locate", new { id = missingId, query = "line" })).Status);
            Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, "/api/raw/clear", new { id = missingId })).Status);
        }

        // Unknown JSON fields are rejected with 400 and zero side effects across all top-level JSON request DTOs.
        var (badSearch, _) = await SendAsync(HttpMethod.Post, "/api/raw/search", new { query = "line 40", sinceDate = "7d" });
        Assert.Equal(HttpStatusCode.BadRequest, badSearch);

        var (badScan, _) = await SendAsync(HttpMethod.Post, "/api/raw/scan", new { dry_run = true });
        Assert.Equal(HttpStatusCode.BadRequest, badScan);

        var (badClear, _) = await SendAsync(HttpMethod.Post, "/api/raw/clear", new { session = validId });
        Assert.Equal(HttpStatusCode.BadRequest, badClear);
        // Verify rejected clear did not wipe existing transcripts.
        Assert.Equal(HttpStatusCode.OK, (await _local.GetAsync(Url("/api/raw/lines?id=" + Uri.EscapeDataString(validId) + "&limit=1"))).StatusCode);

        var (badSync, _) = await SendAsync(HttpMethod.Post, "/api/sync", new { target = "context" });
        Assert.Equal(HttpStatusCode.BadRequest, badSync);

        var currentSettings = await GetAsync("/api/settings");
        var (badSettings, _) = await SendAsync(HttpMethod.Put, "/api/settings", new { hash = currentSettings["hash"]!.GetValue<string>(), changes = new { }, extra = true });
        Assert.Equal(HttpStatusCode.BadRequest, badSettings);

        // Probe regression guard: unknown field returns 400 while empty-body probe remains accepted.
        var (badProbe, _) = await SendAsync(HttpMethod.Post, "/api/probe", new { role = "embedding", extra = true });
        Assert.Equal(HttpStatusCode.BadRequest, badProbe);
        using var emptyProbeReq = new HttpRequestMessage(HttpMethod.Post, Url("/api/probe")) { Content = new StringContent("", System.Text.Encoding.UTF8, "application/json") };
        using var emptyProbeRes = await _local.SendAsync(emptyProbeReq);
        Assert.Equal(HttpStatusCode.OK, emptyProbeRes.StatusCode);
    }

    [Fact]
    public async Task Logs_list_the_days_and_read_a_day_from_an_entry_on()
    {
        var logs = Path.Combine(_home.TacitHome, "logs");
        Directory.CreateDirectory(logs);
        File.WriteAllText(Path.Combine(logs, "tacit-20261101.log"), "2026-11-01 09:15:02.031 +08:00 INF started\n2026-11-01 09:16:00.000 +08:00 WRN listener failed\n");

        var days = await GetAsync("/api/logs");
        var tail = await GetAsync("/api/logs/2026-11-01?after=1");
        using var missing = await _local.GetAsync(Url("/api/logs/2026-10-01"));

        Assert.Equal("2026-11-02", days["today"]!.GetValue<string>());
        Assert.Equal(["2026-11-01"], days["dates"]!.AsArray().Select(day => day!.GetValue<string>()));
        Assert.Equal(["listener failed"], tail["entries"]!.AsArray().Select(entry => entry!["message"]!.GetValue<string>()));
        Assert.Equal("warning", tail["entries"]![0]!["level"]!.GetValue<string>());
        Assert.Equal(2, tail["next"]!.GetValue<int>());
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Theory]
    [InlineData("workstation")]
    [InlineData("WORKSTATION.local")]
    [InlineData("workstation.example.ts.net")]
    public async Task This_machine_s_own_names_are_served_to_another_device(string name)
    {
        Assert.Equal(HttpStatusCode.OK, await StatusFromAnotherDevice(name));
    }

    [Theory]
    [InlineData("evil.example")]
    [InlineData("workstation.evil.example")]
    [InlineData("other-box.example.ts.net")]
    public async Task Other_names_are_refused_to_another_device(string name)
    {
        Assert.Equal(HttpStatusCode.Forbidden, await StatusFromAnotherDevice(name));
    }

    private async Task<HttpStatusCode> StatusFromAnotherDevice(string name)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Url("/api/status"));
        request.Headers.Host = name;
        request.Headers.TryAddWithoutValidation("Origin", $"http://{name}");
        using var response = await _remote.SendAsync(request);
        return response.StatusCode;
    }

    [Fact]
    public async Task Raw_lines_stays_lossless_and_outline_around_and_find_session_work_over_http()
    {
        var longBody = new string('x', 4200);
        var sessionId = "workstation/claude/2026-12/api-p1";
        var sessionPath = Path.Combine(_home.TacitHome, "raw", "workstation", "claude", "2026-12", "api-p1.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(sessionPath)!);
        var rawLines = new List<string>
        {
            """{"ts":"2026-12-20T09:00:00Z","role":"meta","title":"API Reading","cwd":"/work/my-app"}""",
            """{"ts":"2026-12-20T09:00:00Z","role":"user","text":"Turn 1 busy_timeout question"}""",
            $$"""{"ts":"2026-12-20T09:00:10Z","role":"assistant","text":"{{longBody}}"}""",
            """{"ts":"2026-12-20T09:00:20Z","role":"tool","summary":"Bash: dotnet test"}""",
            """{"ts":"2026-12-20T09:01:00Z","role":"user","text":"Turn 2 follow-up"}""",
            """{"ts":"2026-12-20T09:01:10Z","role":"assistant","text":"Turn 2 answer"}""",
        };
        File.WriteAllText(sessionPath, string.Join('\n', rawLines) + "\n");
        _service.Index.Sync();

        // GET /api/raw/lines returns lossless raw JSONL lines (zero truncation at HTTP layer).
        var linesReply = await GetAsync($"/api/raw/lines?id={Uri.EscapeDataString(sessionId)}");
        var returned = linesReply["lines"]!.AsArray();
        Assert.Equal(rawLines.Count, returned.Count);
        for (var i = 0; i < returned.Count; i++)
        {
            using var doc = JsonDocument.Parse(returned[i]!.GetValue<string>());
            Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
        }
        Assert.Contains(longBody, returned[2]!.GetValue<string>(), StringComparison.Ordinal);

        // GET /api/raw/lines?around=1 expands across tool line to full surrounding turns.
        var aroundReply = await GetAsync($"/api/raw/lines?id={Uri.EscapeDataString(sessionId + "#L5")}&around=1");
        Assert.Equal(2, aroundReply["from"]!.GetValue<int>());
        Assert.Equal(6, aroundReply["to"]!.GetValue<int>());

        using var badAround = await _local.GetAsync(Url($"/api/raw/lines?id={Uri.EscapeDataString(sessionId + "#L5")}&around=0"));
        Assert.Equal(HttpStatusCode.BadRequest, badAround.StatusCode);

        // GET /api/raw/outline returns deterministic turns and rejects #L fragments.
        var outline = await GetAsync($"/api/raw/outline?id={Uri.EscapeDataString(sessionId)}");
        Assert.Equal(2, outline["totalTurns"]!.GetValue<int>());
        Assert.Equal(6, outline["totalLines"]!.GetValue<int>());
        Assert.Equal(4200, outline["turns"]![0]!["assistantChars"]!.GetValue<int>());
        Assert.Equal(1, outline["turns"]![0]!["toolCount"]!.GetValue<int>());

        using var badOutline = await _local.GetAsync(Url($"/api/raw/outline?id={Uri.EscapeDataString(sessionId + "#L1-2")}"));
        Assert.Equal(HttpStatusCode.BadRequest, badOutline.StatusCode);

        // POST /api/raw/locate supports canonical and short id, sort=lines|relevance, and rejects sort=recent or #L.
        var (okStatus, sessionLocate) = await SendAsync(HttpMethod.Post, "/api/raw/locate", new { id = sessionId, query = "busy_timeout" });
        Assert.Equal(HttpStatusCode.OK, okStatus);
        var foundItems = sessionLocate["items"]!.AsArray();
        Assert.True(foundItems.Count >= 1);
        Assert.All(foundItems, item =>
        {
            Assert.Equal(sessionId, item!["source"]!.GetValue<string>());
            Assert.Null(item["sessionHits"]);
            Assert.Null(item["probability"]);
        });
        var shortId = foundItems[0]!["shortId"]!.GetValue<string>();
        Assert.True(shortId.Length >= 8);
        var (shortLocateStatus, shortLocate) = await SendAsync(HttpMethod.Post, "/api/raw/locate", new { id = shortId, query = "busy_timeout", sort = "RELEVANCE" });
        Assert.Equal(HttpStatusCode.OK, shortLocateStatus);
        Assert.Equal(foundItems.Count, shortLocate["items"]!.AsArray().Count);

        var (badLocateSort, _) = await SendAsync(HttpMethod.Post, "/api/raw/locate", new { id = sessionId, query = "busy_timeout", sort = "recent" });
        Assert.Equal(HttpStatusCode.BadRequest, badLocateSort);

        var (badLocateHash, _) = await SendAsync(HttpMethod.Post, "/api/raw/locate", new { id = sessionId + "#L1-2", query = "busy_timeout" });
        Assert.Equal(HttpStatusCode.BadRequest, badLocateHash);

        var (missingLocate, _) = await SendAsync(HttpMethod.Post, "/api/raw/locate", new { id = "workstation/claude/2026-12/nope", query = "busy_timeout" });
        Assert.Equal(HttpStatusCode.NotFound, missingLocate);

        // POST /api/raw/find rejects removed session field and sort=lines with 400 (not silently ignored).
        var (badFindSession, _) = await SendAsync(HttpMethod.Post, "/api/raw/find", new { query = "busy_timeout", session = sessionId });
        Assert.Equal(HttpStatusCode.BadRequest, badFindSession);

        var (badFindSort, _) = await SendAsync(HttpMethod.Post, "/api/raw/find", new { query = "busy_timeout", sort = "lines" });
        Assert.Equal(HttpStatusCode.BadRequest, badFindSort);
    }

    [Fact]
    public async Task Ambiguous_raw_short_id_returns_409_conflict_with_candidates()
    {
        const string s1 = "workstation/claude/2026-12/ambig-1";
        const string s2 = "workstation/claude/2026-12/ambig-2";
        var rawRoot = Path.Combine(_home.TacitHome, "raw");
        Directory.CreateDirectory(Path.Combine(rawRoot, "workstation", "claude", "2026-12"));
        File.WriteAllText(Path.Combine(rawRoot, s1 + ".jsonl"), """
            {"ts":"2026-12-10T09:00:00Z","role":"meta","title":"First candidate","cwd":"/work/my-app"}
            {"ts":"2026-12-10T09:00:00Z","role":"user","text":"Alpha topic"}
            """);
        File.WriteAllText(Path.Combine(rawRoot, s2 + ".jsonl"), """
            {"ts":"2026-12-12T09:00:00Z","role":"meta","title":"Second candidate","cwd":"/work/my-app"}
            {"ts":"2026-12-12T09:00:00Z","role":"user","text":"Beta topic"}
            """);
        _service.Index.Sync();

        // Force both sessions to share an 8-char hash prefix in cache/index.db to exercise 409 Conflict over HTTP.
        var hash1 = TacitContext.Core.Configuration.ContentHash.Of(s1);
        var colliding = hash1[..8] + (hash1[8] == '0' ? '1' : '0') + hash1[9..];
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(_home.TacitHome, "cache", "index.db"),
            Pooling = false,
        }.ToString()))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE raw_sessions SET id_hash = $h WHERE id = $id";
            cmd.Parameters.AddWithValue("$h", colliding);
            cmd.Parameters.AddWithValue("$id", s2);
            cmd.ExecuteNonQuery();
        }

        var prefix6 = hash1[..6];

        using var linesRes = await _local.GetAsync(Url($"/api/raw/lines?id={prefix6}"));
        Assert.Equal(HttpStatusCode.Conflict, linesRes.StatusCode);
        var linesBody = await linesRes.Content.ReadAsStringAsync();
        Assert.Contains("RawIdAmbiguous", linesBody, StringComparison.Ordinal);
        Assert.Contains("First candidate", linesBody, StringComparison.Ordinal);
        Assert.Contains("Second candidate", linesBody, StringComparison.Ordinal);

        using var outlineRes = await _local.GetAsync(Url($"/api/raw/outline?id={prefix6}"));
        Assert.Equal(HttpStatusCode.Conflict, outlineRes.StatusCode);

        var (locateStatus, locateBody) = await SendAsync(HttpMethod.Post, "/api/raw/locate", new { id = prefix6, query = "topic" });
        Assert.Equal(HttpStatusCode.Conflict, locateStatus);
        Assert.Equal("RawIdAmbiguous", locateBody["error"]!.GetValue<string>());

        var (clearStatus, clearBody) = await SendAsync(HttpMethod.Post, "/api/raw/clear", new { id = prefix6 });
        Assert.Equal(HttpStatusCode.Conflict, clearStatus);
        Assert.Equal("RawIdAmbiguous", clearBody["error"]!.GetValue<string>());
    }
}

public sealed class UnconfiguredModelsTests(SeededRepoTemplate template) : TacitApiTestBase(template)
{
    private protected override string Config => """
        machine:
          name: workstation
        """;

    [Fact]
    public async Task Searches_fall_back_to_full_text_while_reads_and_workstream_status_still_answer()
    {
        var wsPath = Path.Combine(_home.TacitHome, "context", "workstreams", "app.md");
        Directory.CreateDirectory(Path.GetDirectoryName(wsPath)!);
        File.WriteAllText(wsPath, "---\nstatus: active\nsummary: Shipped.\n---\n\n## State\nReady.\n");

        var (status, body) = await SendAsync(HttpMethod.Post, "/api/raw/search", new { query = "line 40" });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(body["items"]!.AsArray().Count >= 1);
        Assert.Null(body["items"]![0]!["probability"]);
        var notes = body["notes"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
        Assert.Contains("Note: full-text only (embedding model not configured).", notes);
        Assert.Contains("Note: unranked (decision model not configured).", notes);

        var (findStatus, findBody) = await SendAsync(HttpMethod.Post, "/api/raw/find", new { query = "line 40" });
        Assert.Equal(HttpStatusCode.OK, findStatus);
        Assert.Equal(1, findBody["totalMatches"]!.GetValue<int>());
        Assert.Empty(findBody["notes"]!.AsArray());
        Assert.Equal("workstation/claude/2026-10/s1", findBody["items"]![0]!["source"]!.GetValue<string>());
        Assert.Null(findBody["items"]![0]!["probability"]);

        var (locateStatus, locateBody) = await SendAsync(HttpMethod.Post, "/api/raw/locate", new { id = "workstation/claude/2026-10/s1", query = "line 40" });
        Assert.Equal(HttpStatusCode.OK, locateStatus);
        Assert.Equal(1, locateBody["totalMatches"]!.GetValue<int>());
        Assert.Empty(locateBody["notes"]!.AsArray());
        Assert.Null(locateBody["items"]![0]!["probability"]);

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Put, "/api/workstreams/app/status", new { status = "paused" })).Status);

        var service = await GetAsync("/api/status");
        Assert.Null(service["embedding"]);
        Assert.Null(service["decision"]);
        Assert.NotNull(service["context"]);
        Assert.Equal(0, service["generation"]!.GetValue<int>());
        await GetAsync("/api/persona");
        await GetAsync("/api/settings");
    }
}

public sealed class PrivateNetworksTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.1.2.3")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.254")]
    [InlineData("192.168.5.23")]
    [InlineData("100.64.0.1")]
    [InlineData("100.127.255.254")]
    [InlineData("::1")]
    [InlineData("fd00::1")]
    [InlineData("fe80::1")]
    [InlineData("::ffff:192.168.1.2")]
    [InlineData("10.255.255.255")]
    [InlineData("192.168.255.255")]
    [InlineData("fdff:ffff::1")]
    [InlineData("febf:ffff::1")]
    [InlineData("::ffff:100.64.0.1")]
    [InlineData("::ffff:127.0.0.1")]
    public void Private_sources_are_served(string address)
    {
        Assert.Null(PrivateNetworks.Refusal(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("172.32.0.1")]
    [InlineData("100.128.0.1")]
    [InlineData("192.169.0.1")]
    [InlineData("2001:db8::1")]
    [InlineData("::ffff:8.8.8.8")]
    [InlineData("9.255.255.255")]
    [InlineData("11.0.0.0")]
    [InlineData("172.15.255.255")]
    [InlineData("100.63.255.255")]
    [InlineData("fbff:ffff::1")]
    [InlineData("fe00::1")]
    [InlineData("fec0::1")]
    [InlineData("::ffff:172.32.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    public void Public_sources_are_refused_with_the_reason(string address)
    {
        var refusal = PrivateNetworks.Refusal(IPAddress.Parse(address));

        Assert.Equal(TacitError.ApiSourceRefused, refusal?.Error);
        Assert.Contains("Only this machine and private networks", refusal!.Message, StringComparison.Ordinal);
    }
}

public sealed class OpenApiTests(SeededRepoTemplate template) : TacitApiTestBase(template)
{
    private const string UpdateVariable = "TACIT_UPDATE_OPENAPI";

    [Fact]
    public async Task The_document_matches_the_snapshot()
    {
        var json = await _local.GetStringAsync(Url("/api/openapi.json"));
        var document = JsonNode.Parse(json)!;

        var canonical = document.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).ReplaceLineEndings("\n");
        var snapshot = Path.Combine(RepositoryRoot(), "web", "openapi.json");
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(UpdateVariable)))
        {
            File.WriteAllText(snapshot, canonical + "\n");
            return;
        }
        Assert.True(
            JsonNode.Parse(File.ReadAllText(snapshot))!.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).ReplaceLineEndings("\n") == canonical,
            $"The API document no longer matches {snapshot}. If the change is intended, run this test with {UpdateVariable}=1.");
    }

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "TacitContext.slnx")))
                return dir.FullName;
        }
        throw new InvalidOperationException("The solution folder was not found above the test assembly.");
    }
}
