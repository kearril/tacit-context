using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using TacitContext.Core;
using TacitContext.Core.Service;
using TacitContext.Core.Settings;
using TacitContext.Core.Tests;
using TacitContext.Core.Writing;
using TacitContext.Host.Api;

namespace TacitContext.Host.Tests;

public abstract class TacitApiTestBase : IAsyncLifetime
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
    private protected readonly HttpClient _local = PeerClients.Local();
    private protected readonly HttpClient _remote = PeerClients.Remote();
    private protected readonly ReleaseDouble _releases = new();
    private protected TacitService _service = null!;
    private protected TacitHost _host = null!;
    private protected int _restarts;

    private protected TacitOptions Options => new() { TacitHome = _home.TacitHome, UserHome = _home.UserHome, HostName = "workstation", Time = _home.Clock, LatestReleaseAddress = _releases.Address, WebRoot = WebRoot };

    /// <summary>The built web interface the host serves; empty until a test writes files into it.</summary>
    private protected string WebRoot => Path.Combine(_home.TacitHome, "web-dist");

    private string Context => Path.Combine(_home.TacitHome, "context");

    private string Raw => Path.Combine(_home.TacitHome, "raw");

    public async Task InitializeAsync()
    {
        foreach (var repo in new[] { Context, Raw })
        {
            Directory.CreateDirectory(repo);
            TestHome.Git(repo, "init", "-q", "-b", "main");
        }
        File.WriteAllText(Path.Combine(Context, "persona.md"), "## Must\n- Answer in English.\n\n## Domain: linux\nTrigger: when working on Linux boxes\n\n### Must\n- {workstation} Use apt.\n- {server-box} Use dnf.\n- {omp} Keep output short.\n- {agy} Use the browser.\n");
        var session = Path.Combine(Raw, "workstation", "claude", "2026-10", "s1.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(session)!);
        File.WriteAllText(session, string.Join('\n', Enumerable.Range(1, 60).Select(n => $$"""{"ts":"2026-10-30T09:{{n % 60:00}}:00Z","role":"user","text":"line {{n}}"}""")) + "\n");
        foreach (var repo in new[] { Context, Raw })
        {
            TestHome.Git(repo, "add", ".");
            TestHome.Git(repo, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "init");
        }
        File.WriteAllText(Path.Combine(_home.TacitHome, "config.yaml"), Config);

        var settings = SettingsLoader.Load(Options);
        _service = new TacitService(settings, _home.Clock, NullLogger.Instance,
            (_, _) => Task.FromResult<float[][]?>(null), (_, _, _, _) => Task.FromResult<IReadOnlyDictionary<string, double>?>(null));
        _service.Start(watch: false);
        _host = await TacitHost.TryStartAsync(
                _service, Options, 0, IPAddress.Loopback, NullLoggerProvider.Instance, PeerClients.OnlyLoopbackIsLocal, restart: () => Interlocked.Increment(ref _restarts))
            ?? throw new InvalidOperationException("Port 0 is never in use.");
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
        await _service.DisposeAsync();
        _local.Dispose();
        _remote.Dispose();
        _releases.Dispose();
        _home.Dispose();
    }

    private protected Uri Url(string path) => new(_host.Endpoint, path);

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

public sealed class TacitApiTests : TacitApiTestBase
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

        using var text = await _local.PostAsync(Url("/api/workstreams"), new StringContent("{}", Encoding.UTF8, "text/plain"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, text.StatusCode);
    }

    [Fact]
    public async Task Removed_routes_are_not_found()
    {
        foreach (var path in new[] { "/mcp", "/api/session", "/api/backup", "/api/bindings", "/api/rules", "/api/rules/linux", "/api/candidates", "/api/pages/cache/history" })
        {
            using var response = await _local.GetAsync(Url(path));
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        foreach (var path in new[] { "/api/rules", "/api/candidates/approve", "/api/candidates/reject", "/api/workstreams/app/log", "/api/search", "/api/pages/cache/corroborate", "/api/pages/cache/supersede" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Url(path)) { Content = Json(new { }) };
            using var response = await _local.SendAsync(request);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        foreach (var path in new[] { "/api/workstreams/app/section", "/api/workstreams/app/status" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, Url(path)) { Content = Json(new { }) };
            using var response = await _local.SendAsync(request);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        using var postPage = new HttpRequestMessage(HttpMethod.Post, Url("/api/pages")) { Content = Json(new { }) };
        using var postPageResponse = await _local.SendAsync(postPage);
        Assert.Contains(postPageResponse.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });

        using var putPage = new HttpRequestMessage(HttpMethod.Put, Url("/api/pages/cache")) { Content = Json(new { }) };
        using var putPageResponse = await _local.SendAsync(putPage);
        Assert.Contains(putPageResponse.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
    }

    [Fact]
    public async Task Pages_are_listed_and_read_from_disk()
    {
        var pagesDir = Path.Combine(_home.TacitHome, "context", "pages");
        Directory.CreateDirectory(pagesDir);
        File.WriteAllText(Path.Combine(pagesDir, "older.md"), "---\ntitle: Older note\nsummary: Older summary\nupdated: 2026-01-01\n---\n\nLine one.\nLine two.\n");
        File.WriteAllText(Path.Combine(pagesDir, "newer.md"), "---\ntitle: Newer note\nsummary: Newer summary\nupdated: 2026-10-15\n---\n\nBody.\n");
        File.WriteAllText(Path.Combine(pagesDir, "undated.md"), "---\ntitle: Undated note\nsummary: No date\n---\n\nBody.\n");

        var list = (await GetAsync("/api/pages"))["pages"]!.AsArray();
        Assert.Equal(["newer", "older", "undated"], list.Select(item => item!["slug"]!.GetValue<string>()));
        Assert.Equal("pages/older.md", list[1]!["path"]!.GetValue<string>());
        Assert.Equal("Older summary", list[1]!["summary"]!.GetValue<string>());
        Assert.Equal(8, list[1]!["lines"]!.GetValue<int>());
        Assert.Null(list[2]!["updated"]);

        var limited = (await GetAsync("/api/pages?limit=2"))["pages"]!.AsArray();
        Assert.Equal(["newer", "older"], limited.Select(item => item!["slug"]!.GetValue<string>()));

        using var badLimit = await _local.GetAsync(Url("/api/pages?limit=0"));
        Assert.Equal(HttpStatusCode.BadRequest, badLimit.StatusCode);

        var page = (await GetAsync("/api/pages/older"))["text"]!.GetValue<string>();
        Assert.Contains("Line one.", page, StringComparison.Ordinal);

        using var missing = await _local.GetAsync(Url("/api/pages/missing"));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Workstreams_are_created_updated_listed_and_refused_when_invalid()
    {
        var pagesDir = Path.Combine(_home.TacitHome, "context", "pages");
        Directory.CreateDirectory(pagesDir);
        File.WriteAllText(Path.Combine(pagesDir, "cache.md"), "---\ntitle: Cache Guide\nsummary: Valkey setup\nupdated: 2026-10-15\n---\n\nUse Valkey.\n");
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, "/api/workstreams", new { name = "done-ws", summary = "Done one" })).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Put, "/api/workstreams/done-ws", new { status = "done", log = "Finished." })).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, "/api/workstreams", new { name = "paused-ws", summary = "Paused one" })).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Put, "/api/workstreams/paused-ws", new { status = "paused" })).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, "/api/workstreams", new { name = "active-ws", summary = "Active one", state = "See [[cache|Cache]] and [[missing]]." })).Status);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SendAsync(HttpMethod.Post, "/api/workstreams", new { name = "active-ws", summary = "Dup" })).Status);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SendAsync(HttpMethod.Put, "/api/workstreams/missing", new { log = "Hi" })).Status);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SendAsync(HttpMethod.Put, "/api/workstreams/active-ws", new { })).Status);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SendAsync(HttpMethod.Put, "/api/workstreams/active-ws", new { status = "bogus" })).Status);

        Assert.Contains("(workstation): Finished.", (await GetAsync("/api/workstreams/done-ws"))["text"]!.GetValue<string>(), StringComparison.Ordinal);
        var active = await GetAsync("/api/workstreams/active-ws");
        var referenced = Assert.Single(active["referencedPages"]!.AsArray())!;
        Assert.Equal(("cache", "pages/cache.md", "Cache Guide", "Valkey setup"),
            (referenced["slug"]!.GetValue<string>(), referenced["path"]!.GetValue<string>(), referenced["title"]!.GetValue<string>(), referenced["summary"]!.GetValue<string>()));
        var list = (await GetAsync("/api/workstreams"))["workstreams"]!.AsArray();
        Assert.Equal(["active-ws", "paused-ws", "done-ws"], list.Select(item => item!["name"]!.GetValue<string>()));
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

        // The first user turn is found past other lines and lines that cannot be read, and folded onto one line.
        var late = Path.Combine(_home.TacitHome, "raw", "box", "omp", "2026-11", "s2.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(late)!);
        File.WriteAllText(late, """
            {"ts":"2026-11-02T08:00:00Z","role":"tool","summary":"bash: ls"}
            [1,2]
            not json
            {"ts":"2026-11-02T08:01:00Z","role":"user","text":"why\n  so   slow?"}
            """ + "\n");
        _service.Reindex();
        var listed = (await GetAsync("/api/raw?machine=box"))["sessions"]![0]!;
        Assert.Equal(("2026-11-02T08:00:00.000Z", "2026-11-02T08:01:00.000Z", 4, "why so slow?"),
            (listed["started"]!.GetValue<string>(), listed["ended"]!.GetValue<string>(), listed["entries"]!.GetValue<int>(), listed["title"]!.GetValue<string>()));

        // Half an emoji left by a client cutting text is passed over like any line that cannot be read, not the list
        // or the session: the first turn that can be read names it, and a damaged first line does not lose its time.
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(late)!, "s3.jsonl"), """
            not json
            {"ts":"2026-11-03T08:00:00Z","role":"user","text":"cut \ud83d"}
            {"ts":"2026-11-03T08:01:00Z","role":"user","text":"try again"}
            """ + "\n");
        _service.Reindex();
        var boxSessions = (await GetAsync("/api/raw?machine=box"))["sessions"]!.AsArray();
        Assert.Equal(["box/omp/2026-11/s3", "box/omp/2026-11/s2"], boxSessions.Select(item => item!["id"]!.GetValue<string>()));
        var cut = boxSessions[0]!;
        Assert.Equal(("2026-11-03T08:00:00.000Z", "2026-11-03T08:01:00.000Z", "try again"),
            (cut["started"]!.GetValue<string>(), cut["ended"]!.GetValue<string>(), cut["title"]!.GetValue<string>()));

        // Limit caps the returned sessions, reports the pre-limit total, and rejects non-positive values.
        var limitedBox = await GetAsync("/api/raw?machine=box&limit=1");
        Assert.Single(limitedBox["sessions"]!.AsArray());
        Assert.Equal(2, limitedBox["total"]!.GetValue<int>());
        var limitedMonth = await GetAsync("/api/raw?machine=box&month=2026-11&limit=1");
        Assert.Single(limitedMonth["sessions"]!.AsArray());
        Assert.Equal(2, limitedMonth["total"]!.GetValue<int>());
        var singleDay = await GetAsync("/api/raw?machine=box&since=2026-11-02&until=2026-11-02");
        Assert.Equal(["box/omp/2026-11/s2"], singleDay["sessions"]!.AsArray().Select(item => item!["id"]!.GetValue<string>()));
        Assert.Equal(1, singleDay["total"]!.GetValue<int>());
        using var badRange = await _local.GetAsync(Url("/api/raw?since=2026-11-10&until=2026-11-09"));
        Assert.Equal(HttpStatusCode.BadRequest, badRange.StatusCode);
        using var badLimit = await _local.GetAsync(Url("/api/raw?limit=0"));
        Assert.Equal(HttpStatusCode.BadRequest, badLimit.StatusCode);
        using var badMonth = await _local.GetAsync(Url("/api/raw?month=2026-13"));
        Assert.Equal(HttpStatusCode.BadRequest, badMonth.StatusCode);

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
    public async Task Fast_raw_search_works_without_models_while_default_search_returns_503()
    {
        using var home = new TestHome { HostName = "workstation" };
        await TacitInit.RunAsync(home.Options(), new InitTargets(), CancellationToken.None);
        var transcript = Path.Combine(home.TacitHome, "raw", "workstation", "claude", "2026-11", "fast1.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(transcript)!);
        File.WriteAllText(transcript, """{"ts":"2026-11-01T10:00:00Z","role":"user","text":"Fast lexical search works offline without models."}""" + "\n");

        var settings = SettingsLoader.Load(home.Options()) with { Port = 0 };
        await using var service = new TacitService(settings, home.Clock, NullLogger.Instance,
            (_, _) => Task.FromResult<float[][]?>(null), (_, _, _, _) => Task.FromResult<IReadOnlyDictionary<string, double>?>(null));
        service.Start(watch: false);
        await using var host = await TacitHost.TryStartAsync(
                service, home.Options(), 0, IPAddress.Loopback, NullLoggerProvider.Instance, PeerClients.OnlyLoopbackIsLocal, cancellationToken: CancellationToken.None)
            ?? throw new InvalidOperationException("Port 0 is never in use.");
        using var client = new HttpClient { BaseAddress = host.Endpoint };

        using var fullResp = await client.PostAsync("/api/raw/search", new StringContent("""{"query":"lexical"}""", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, fullResp.StatusCode);

        // Passing legacy "fast": true to /api/raw/search no longer bypasses model checks.
        using var legacyFastResp = await client.PostAsync("/api/raw/search", new StringContent("""{"query":"lexical","fast":true}""", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, legacyFastResp.StatusCode);

        using var findResp = await client.PostAsync("/api/raw/find", new StringContent("""{"query":"lexical"}""", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, findResp.StatusCode);
        var json = JsonNode.Parse(await findResp.Content.ReadAsStringAsync())!;
        Assert.Equal(1, json["totalMatches"]!.GetValue<int>());
        Assert.Empty(json["notes"]!.AsArray());
        Assert.Equal("workstation/claude/2026-11/fast1", json["items"]![0]!["source"]!.GetValue<string>());
        Assert.Null(json["items"]![0]!["probability"]);
    }

    [Fact]
    public async Task Page_and_raw_search_and_find_answer_separately_and_validate_inputs()
    {
        var pagesDir = Path.Combine(_home.TacitHome, "context", "pages");
        Directory.CreateDirectory(pagesDir);
        File.WriteAllText(Path.Combine(pagesDir, "cache.md"), "---\ntitle: Cache\nsummary: Valkey cache decision\nupdated: 2026-10-15\n---\n\nUse Valkey for the cache.\n");
        _service.Index.SyncPage("cache");

        var (pageStatus, pageAnswer) = await SendAsync(HttpMethod.Post, "/api/pages/search", new { query = "Valkey cache" });
        Assert.Equal(HttpStatusCode.OK, pageStatus);
        Assert.Equal("cache", pageAnswer["items"]![0]!["slug"]!.GetValue<string>());
        Assert.Equal("pages/cache.md", pageAnswer["items"]![0]!["path"]!.GetValue<string>());
        Assert.Equal(1, pageAnswer["totalMatches"]!.GetValue<int>());
        Assert.Contains("pages/cache.md#L7-7", pageAnswer["text"]!.GetValue<string>(), StringComparison.Ordinal);

        var (rawStatus, rawAnswer) = await SendAsync(HttpMethod.Post, "/api/raw/search", new { query = "line 40" });
        Assert.Equal(HttpStatusCode.OK, rawStatus);
        Assert.Equal("workstation/claude/2026-10/s1", rawAnswer["items"]![0]!["source"]!.GetValue<string>());

        var (findStatus, findAnswer) = await SendAsync(HttpMethod.Post, "/api/raw/find", new { query = "line 40", sort = "RECENT" });
        Assert.Equal(HttpStatusCode.OK, findStatus);
        Assert.Equal("workstation/claude/2026-10/s1", findAnswer["items"]![0]!["source"]!.GetValue<string>());
        Assert.Null(findAnswer["items"]![0]!["probability"]);
        Assert.Empty(findAnswer["notes"]!.AsArray());

        var (nullSortStatus, _) = await SendAsync(HttpMethod.Post, "/api/raw/find", new { query = "line 40", sort = (string?)null });
        Assert.Equal(HttpStatusCode.OK, nullSortStatus);

        foreach (var tricky in new[] { "---", "line\u0000", "\"", "foo\"bar", "*", "foo*", "AND", "OR", "NOT", "NEAR" })
        {
            var (trickyStatus, trickyBody) = await SendAsync(HttpMethod.Post, "/api/raw/find", new { query = tricky });
            Assert.Equal(HttpStatusCode.OK, trickyStatus);
            if (tricky == "---")
            {
                const string noIndexableHint = "Hint: no indexable keywords in query. Try plain words or 'tacit raw search'.";
                Assert.Equal($"No matching transcripts.\n\n{noIndexableHint}\n", trickyBody["text"]!.GetValue<string>());
                Assert.Equal([noIndexableHint], trickyBody["notes"]!.AsArray().Select(n => n!.GetValue<string>()));
            }
        }

        var (zeroAndStatus, zeroAndBody) = await SendAsync(HttpMethod.Post, "/api/raw/find", new { query = "no_such_term" });
        Assert.Equal(HttpStatusCode.OK, zeroAndStatus);
        Assert.Equal(
            ["Hint: raw find matches exact terms in one chunk (AND). Try 'tacit raw search' for natural-language queries, fewer keywords, or --any."],
            zeroAndBody["notes"]!.AsArray().Select(n => n!.GetValue<string>()));

        var (zeroAnyStatus, zeroAnyBody) = await SendAsync(HttpMethod.Post, "/api/raw/find", new { query = "no_such_term", any = true });
        Assert.Equal(HttpStatusCode.OK, zeroAnyStatus);
        Assert.Equal(
            ["Hint: raw find matches exact terms only. Try 'tacit raw search' for natural-language queries, or broader keywords."],
            zeroAnyBody["notes"]!.AsArray().Select(n => n!.GetValue<string>()));

        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, "/api/pages/search", new { query = " " })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, "/api/pages/search", new { query = "Valkey", limit = 0 })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, "/api/raw/search", new { query = " " })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, "/api/raw/search", new { query = "line", limit = -1 })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, "/api/raw/find", new { query = " " })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, "/api/raw/find", new { query = "line", limit = 0 })).Status);

        foreach (var badSort in new[] { "", "   ", "foo" })
        {
            var (badSortStatus, badSortBody) = await SendAsync(HttpMethod.Post, "/api/raw/find", new { query = "---", sort = badSort });
            Assert.Equal(HttpStatusCode.BadRequest, badSortStatus);
            var message = badSortBody["message"]!.GetValue<string>();
            Assert.Contains("recent", message, StringComparison.Ordinal);
            Assert.Contains("relevance", message, StringComparison.Ordinal);
        }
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
        Assert.All(settings["clients"]!["value"]!.AsArray(), client => Assert.False(client!.AsObject().ContainsKey("sessionsDir")));

        var presets = settings["presets"]!.AsArray();
        Assert.Equal(["claude", "codex", "opencode", "pi", "omp", "agy", "dsh", "hermes"], presets.Select(preset => preset!["name"]!.GetValue<string>()));
        Assert.Equal(Path.Combine(_home.UserHome, ".claude", "CLAUDE.md"), presets[0]!["contextFile"]!.GetValue<string>());
        Assert.All(presets, preset => Assert.False(preset!.AsObject().ContainsKey("sessionsDir")));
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
    public async Task A_configured_model_that_does_not_answer_notes_degraded_searches()
    {
        var pagesDir = Path.Combine(_home.TacitHome, "context", "pages");
        Directory.CreateDirectory(pagesDir);
        File.WriteAllText(Path.Combine(pagesDir, "cache.md"), "---\ntitle: Cache\nsummary: Valkey cache\nupdated: 2026-10-15\n---\n\nUse Valkey for the cache.\n");
        _service.Index.SyncPage("cache");

        var search = await SendAsync(HttpMethod.Post, "/api/pages/search", new { query = "Valkey cache" });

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
    }


    [Fact]
    public async Task A_page_rebinding_its_name_to_this_address_is_refused_from_another_device()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Url("/api/status"));
        request.Headers.Host = "evil.example:" + _host.Endpoint.Port;
        request.Headers.TryAddWithoutValidation("Origin", "http://evil.example:" + _host.Endpoint.Port);
        using var response = await _remote.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Forwarded_headers_do_not_make_another_device_count_as_this_machine()
    {
        // Only a local request may name localhost; trusting X-Forwarded-For would let another device claim to be one.
        using var request = new HttpRequestMessage(HttpMethod.Get, Url("/api/status"));
        request.Headers.Host = "localhost:" + _host.Endpoint.Port;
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
        await using var host = await TacitHost.TryStartAsync(
            _service, Options, 0, IPAddress.Loopback, NullLoggerProvider.Instance, PeerClients.OnlyLoopbackIsLocal, ["dev-box", "dev-box.tailnet.ts.net"]);
        var port = host!.Endpoint.Port;

        using var allowed = new HttpRequestMessage(HttpMethod.Get, new Uri(host.Endpoint, "/api/status"));
        allowed.Headers.Host = $"DEV-BOX:{port}";
        allowed.Headers.TryAddWithoutValidation("Origin", $"http://DEV-BOX:{port}");
        using var allowedResponse = await _remote.SendAsync(allowed);

        using var unknown = new HttpRequestMessage(HttpMethod.Get, new Uri(host.Endpoint, "/api/status"));
        unknown.Headers.Host = $"evil.example:{port}";
        unknown.Headers.TryAddWithoutValidation("Origin", $"http://evil.example:{port}");
        using var unknownResponse = await _remote.SendAsync(unknown);

        Assert.Equal(HttpStatusCode.OK, allowedResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, unknownResponse.StatusCode);
    }

    [Fact]
    public async Task A_body_without_a_required_field_is_a_bad_request()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, "/api/pages/search", new { })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Post, "/api/raw/search", new { })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Put, "/api/settings", new { })).Status);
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
    public async Task Transcript_ids_cannot_leave_raw(string id)
    {
        using var response = await _local.GetAsync(Url("/api/raw/lines?id=" + Uri.EscapeDataString(id)));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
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
        var port = _host.Endpoint.Port;
        using var request = new HttpRequestMessage(HttpMethod.Get, Url("/api/status"));
        request.Headers.Host = $"{name}:{port}";
        request.Headers.TryAddWithoutValidation("Origin", $"http://{name}:{port}");
        using var response = await _remote.SendAsync(request);
        return response.StatusCode;
    }
}

public sealed class UnconfiguredModelsTests : TacitApiTestBase
{
    private protected override string Config => """
        machine:
          name: workstation
        """;

    [Fact]
    public async Task Searches_are_refused_while_reads_and_workstream_writes_still_answer()
    {
        var refused = new[]
        {
            await SendAsync(HttpMethod.Post, "/api/pages/search", new { query = "anything" }),
            await SendAsync(HttpMethod.Post, "/api/raw/search", new { query = "anything" }),
        };

        foreach (var (status, body) in refused)
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
            Assert.Equal("ModelsNotConfigured", body["error"]!.GetValue<string>());
            Assert.Contains("embedding and decision models are not configured", body["message"]!.GetValue<string>(), StringComparison.Ordinal);
            Assert.Contains("config.yaml", body["message"]!.GetValue<string>(), StringComparison.Ordinal);
            Assert.Contains("tacit restart", body["message"]!.GetValue<string>(), StringComparison.Ordinal);
        }

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Post, "/api/workstreams", new { name = "app", summary = "Shipped." })).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Put, "/api/workstreams/app", new { log = "Done." })).Status);

        var service = await GetAsync("/api/status");
        Assert.Null(service["embedding"]);
        Assert.Null(service["decision"]);
        Assert.NotNull(service["context"]);
        Assert.Equal(0, service["generation"]!.GetValue<int>());
        var graph = await GetAsync("/api/graph");
        var graphNodes = graph["nodes"]!.AsArray();
        Assert.Contains(graphNodes, node => node!["id"]!.GetValue<string>() == "ws:app");
        Assert.Contains(graphNodes, node => node!["kind"]!.GetValue<string>() == "raw");
        Assert.Empty(graph["edges"]!.AsArray());
        Assert.Equal(HttpStatusCode.NotFound, (await _local.GetAsync(Url("/api/activity/days?from=2026-11-01&to=2026-11-02"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _local.GetAsync(Url("/api/activity/2026-11-01"))).StatusCode);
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

public sealed class OpenApiTests : TacitApiTestBase
{
    private const string UpdateVariable = "TACIT_UPDATE_OPENAPI";

    [Fact]
    public async Task The_document_matches_the_snapshot_and_has_no_v1_routes()
    {
        var json = await _local.GetStringAsync(Url("/api/openapi.json"));
        var document = JsonNode.Parse(json)!;
        var paths = document["paths"]!.AsObject().Select(path => path.Key).ToList();

        Assert.Contains("/api/update-check", paths);
        Assert.Contains("/api/pages/search", paths);
        Assert.Contains("/api/raw/search", paths);
        Assert.Contains("/api/raw/find", paths);
        Assert.Null(document["paths"]!["/api/raw/find"]!["post"]!["responses"]!["503"]);
        Assert.Null(document["components"]!["schemas"]!["RawSearchBody"]!["properties"]!["fast"]);
        Assert.Contains("/api/persona", paths);
        Assert.Contains("/api/persona/{domain}", paths);
        foreach (var removed in new[] { "/api/session", "/api/access-password", "/api/backup", "/api/restore", "/api/consolidation", "/api/prompts", "/api/recall/trace", "/api/bindings", "/api/sync/preview", "/api/sync/side", "/api/rules", "/api/candidates", "/api/search", "/api/pages/{slug}/history", "/api/pages/{slug}/corroborate", "/api/pages/{slug}/supersede" })
            Assert.DoesNotContain(paths, path => path.StartsWith(removed, StringComparison.Ordinal));
        Assert.DoesNotContain("\"401\"", json, StringComparison.Ordinal);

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
