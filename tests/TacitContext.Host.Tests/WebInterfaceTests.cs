using System.Net;
using System.Text;

namespace TacitContext.Host.Tests;

public sealed class WebInterfaceTests : TacitApiTestBase
{
    private const string Page = "<!doctype html><title>TacitContext</title>";
    private const string Script = "console.log('tacit')";

    private void WriteBuild()
    {
        Directory.CreateDirectory(Path.Combine(WebRoot, "assets"));
        File.WriteAllText(Path.Combine(WebRoot, "index.html"), Page);
        File.WriteAllText(Path.Combine(WebRoot, "assets", "index-abc123.js"), Script);
        File.WriteAllText(Path.Combine(WebRoot, "favicon.ico"), "icon");
        // A sibling of the web root, which a path climbing out of /ui must not reach.
        File.WriteAllText(Path.Combine(_home.TacitHome, "config-copy.yaml"), "secret: here");
    }

    [Fact]
    public async Task The_root_redirects_to_the_interface()
    {
        WriteBuild();
        using var client = PeerClients.Local(followRedirects: false);

        using var response = await client.GetAsync(Url("/"));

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
        WriteBuild();

        using var response = await _local.GetAsync(Url(path));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Page, await response.Content.ReadAsStringAsync());
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoStore, "index.html must not be cached");
    }

    [Fact]
    public async Task Hashed_assets_are_cached_long_and_other_files_are_revalidated()
    {
        WriteBuild();

        using var asset = await _local.GetAsync(Url("/ui/assets/index-abc123.js"));
        using var icon = await _local.GetAsync(Url("/ui/favicon.ico"));

        Assert.Equal(HttpStatusCode.OK, asset.StatusCode);
        Assert.Equal(Script, await asset.Content.ReadAsStringAsync());
        Assert.True(asset.Headers.CacheControl?.MaxAge >= TimeSpan.FromDays(365));
        Assert.Equal(HttpStatusCode.OK, icon.StatusCode);
        Assert.True(icon.Headers.CacheControl?.NoCache);
    }

    [Theory]
    [InlineData("/ui/missing.js")]
    [InlineData("/ui/assets/gone-123.css")]
    public async Task A_missing_file_is_not_answered_with_the_page(string path)
    {
        WriteBuild();

        using var response = await _local.GetAsync(Url(path));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("/ui/..%2F..%2Fconfig.yaml")]
    [InlineData("/ui/..%2Fconfig-copy.yaml")]
    [InlineData("/ui/%2E%2E/config-copy.yaml")]
    [InlineData("/ui/assets/..%5C..%5Cconfig-copy.yaml")]
    public async Task Paths_that_climb_out_are_refused(string path)
    {
        WriteBuild();
        // Sent as written: HttpClient would otherwise resolve the dot segments before they reach the service.
        var address = new Uri(_host.Endpoint + path.TrimStart('/'), new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true });
        using var request = new HttpRequestMessage(HttpMethod.Get, address);

        using var response = await _local.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain("secret", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Writes_to_the_interface_are_not_served()
    {
        WriteBuild();

        using var response = await _local.PostAsync(Url("/ui/"), new StringContent("{}", Encoding.UTF8, "application/json"));

        Assert.True(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, $"was {response.StatusCode}");
        Assert.NotEqual(Page, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_missing_build_says_how_to_build_it()
    {
        using var response = await _local.GetAsync(Url("/ui/"));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("bun run build", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_unknown_host_name_is_refused_as_for_the_api(bool local)
    {
        WriteBuild();
        using var request = new HttpRequestMessage(HttpMethod.Get, Url("/ui/"));
        request.Headers.Host = $"evil.example:{_host.Endpoint.Port}";

        using var response = await (local ? _local : _remote).SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
