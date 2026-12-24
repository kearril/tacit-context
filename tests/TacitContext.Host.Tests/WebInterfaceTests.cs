using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;
using TacitContext.Core;
using TacitContext.Core.Service;
using TacitContext.Core.Settings;
using TacitContext.Core.Tests;

namespace TacitContext.Host.Tests;

public sealed class WebInterfaceFixture : IAsyncLifetime
{
    public const string Page = "<!doctype html><title>TacitContext</title>";
    public const string Script = "console.log('tacit')";

    private readonly TestHome _home = new();
    private readonly ReleaseDouble _releases = new();
    private TacitService _service = null!;

    internal TestHostApp Host { get; private set; } = null!;
    public HttpClient Local { get; private set; } = null!;
    public HttpClient Remote { get; private set; } = null!;
    public string TacitHome => _home.TacitHome;
    internal TacitOptions Options => new()
    {
        TacitHome = _home.TacitHome,
        UserHome = _home.UserHome,
        HostName = "workstation",
        Time = _home.Clock,
        LatestReleaseAddress = _releases.Address,
        WebRoot = Path.Combine(_home.TacitHome, "web-dist"),
    };

    public async Task InitializeAsync()
    {
        var context = Path.Combine(_home.TacitHome, "context");
        var raw = Path.Combine(_home.TacitHome, "raw");
        foreach (var repo in new[] { context, raw })
        {
            Directory.CreateDirectory(repo);
            TestHome.Git(repo, "init", "-q", "-b", "main");
            TestHome.Git(repo, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", "init");
        }
        var webRoot = Options.WebRoot;
        Directory.CreateDirectory(Path.Combine(webRoot, "assets"));
        File.WriteAllText(Path.Combine(webRoot, "index.html"), Page);
        File.WriteAllText(Path.Combine(webRoot, "assets", "index-abc123.js"), Script);
        File.WriteAllText(Path.Combine(webRoot, "favicon.ico"), "icon");
        // A sibling of the web root, which a path climbing out of /ui must not reach.
        File.WriteAllText(Path.Combine(_home.TacitHome, "config-copy.yaml"), "secret: here");
        File.WriteAllText(Path.Combine(_home.TacitHome, "config.yaml"), "machine:\n  name: workstation\n");

        var settings = SettingsLoader.Load(Options);
        _service = new TacitService(settings, _home.Clock, NullLogger.Instance,
            (_, _) => Task.FromResult<float[][]?>(null), (_, _, _, _) => Task.FromResult<IReadOnlyDictionary<string, double>?>(null));
        _service.Start(watch: false);
        Host = await TestHostApp.StartAsync(_service, Options);
        Local = Host.CreateClient(TestHostApp.LocalIp);
        Remote = Host.CreateClient(TestHostApp.RemoteIp);
    }

    public async Task DisposeAsync()
    {
        Local?.Dispose();
        Remote?.Dispose();
        if (Host is not null)
            await Host.DisposeAsync();
        if (_service is not null)
            await _service.DisposeAsync();
        _releases.Dispose();
        _home.Dispose();
    }
}

public sealed class WebInterfaceTests(WebInterfaceFixture fixture) : IClassFixture<WebInterfaceFixture>
{
    [Fact]
    public async Task The_root_redirects_to_the_interface()
    {
        using var response = await fixture.Local.GetAsync("/");

        Assert.True(response.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.TemporaryRedirect, $"was {response.StatusCode}");
        Assert.Equal("/ui/", response.Headers.Location?.OriginalString);
    }

    [Theory]
    [InlineData("/ui/")]
    [InlineData("/ui")]
    [InlineData("/ui/context")]
    [InlineData("/ui/settings/models")]
    [InlineData("/ui/raw/workstation/claude/2026-12/sess.v2")]
    [InlineData("/ui/index.html")]
    public async Task Interface_paths_answer_the_page_without_caching(string path)
    {
        using var response = await fixture.Local.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(WebInterfaceFixture.Page, await response.Content.ReadAsStringAsync());
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoStore, "index.html must not be cached");
    }

    [Fact]
    public async Task Hashed_assets_are_cached_long_and_other_files_are_revalidated()
    {
        using var asset = await fixture.Local.GetAsync("/ui/assets/index-abc123.js");
        using var icon = await fixture.Local.GetAsync("/ui/favicon.ico");

        Assert.Equal(HttpStatusCode.OK, asset.StatusCode);
        Assert.Equal(WebInterfaceFixture.Script, await asset.Content.ReadAsStringAsync());
        Assert.True(asset.Headers.CacheControl?.MaxAge >= TimeSpan.FromDays(365));
        Assert.Equal(HttpStatusCode.OK, icon.StatusCode);
        Assert.True(icon.Headers.CacheControl?.NoCache);
    }

    [Theory]
    [InlineData("/ui/missing.js")]
    [InlineData("/ui/assets/gone-123.css")]
    public async Task A_missing_file_is_not_answered_with_the_page(string path)
    {
        using var response = await fixture.Local.GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("/ui/..%2F..%2Fconfig.yaml")]
    [InlineData("/ui/..%2Fconfig-copy.yaml")]
    [InlineData("/ui/%2E%2E/config-copy.yaml")]
    [InlineData("/ui/assets/..%5C..%5Cconfig-copy.yaml")]
    [InlineData("/ui/../config-copy.yaml")]
    [InlineData("/ui/assets/..\\..\\config-copy.yaml")]
    public async Task Paths_that_climb_out_are_refused(string path)
    {
        // Sent directly into the pipeline so neither HttpClient nor a URI parser resolves dot segments before WebInterface.Map sees them.
        var context = await fixture.Host.Server.SendAsync(ctx =>
        {
            ctx.Request.Method = HttpMethods.Get;
            ctx.Request.Scheme = "http";
            ctx.Request.Host = new HostString("127.0.0.1");
            ctx.Request.Path = PathString.FromUriComponent(path);
        });
        using var reader = new StreamReader(context.Response.Body);
        var body = await reader.ReadToEndAsync();

        Assert.Equal(StatusCodes.Status404NotFound, context.Response.StatusCode);
        Assert.DoesNotContain("secret", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Writes_to_the_interface_are_not_served()
    {
        using var response = await fixture.Local.PostAsync("/ui/", new StringContent("{}", Encoding.UTF8, "application/json"));

        Assert.True(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, $"was {response.StatusCode}");
        Assert.NotEqual(WebInterfaceFixture.Page, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_missing_build_says_how_to_build_it()
    {
        using var emptyHome = new TestHome { HostName = "workstation" };
        using var releases = new ReleaseDouble();
        TestHome.CopyDirectory(Path.Combine(fixture.TacitHome, "context"), Path.Combine(emptyHome.TacitHome, "context"));
        TestHome.CopyDirectory(Path.Combine(fixture.TacitHome, "raw"), Path.Combine(emptyHome.TacitHome, "raw"));
        File.WriteAllText(Path.Combine(emptyHome.TacitHome, "config.yaml"), "machine:\n  name: workstation\n");
        var options = new TacitOptions
        {
            TacitHome = emptyHome.TacitHome,
            UserHome = emptyHome.UserHome,
            HostName = "workstation",
            Time = emptyHome.Clock,
            LatestReleaseAddress = releases.Address,
            WebRoot = Path.Combine(emptyHome.TacitHome, "missing-web-dist"),
        };
        var settings = SettingsLoader.Load(options);
        await using var service = new TacitService(settings, emptyHome.Clock, NullLogger.Instance,
            (_, _) => Task.FromResult<float[][]?>(null), (_, _, _, _) => Task.FromResult<IReadOnlyDictionary<string, double>?>(null));
        service.Start(watch: false);
        await using var host = await TestHostApp.StartAsync(service, options);
        using var client = host.CreateClient(TestHostApp.LocalIp);

        using var response = await client.GetAsync("/ui/");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("bun run build", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(TestHostApp.LocalIp)]
    [InlineData(TestHostApp.RemoteIp)]
    public async Task An_unknown_host_name_is_refused_as_for_the_api(string remoteIp)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/ui/");
        request.Headers.Host = "evil.example";

        using var response = await (remoteIp == TestHostApp.LocalIp ? fixture.Local : fixture.Remote).SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
