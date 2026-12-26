using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using TacitContext.Core;
using TacitContext.Core.Service;
using TacitContext.Core.Updates;
using TacitContext.Host.Api;

namespace TacitContext.Host.Tests;

/// <summary>
/// In-process <see cref="TestServer"/> running the real <see cref="TacitHost.ConfigureApp"/> pipeline.
/// Tests vary the apparent peer IP via <c>X-Test-Remote-Ip</c> instead of binding extra loopback aliases or sockets.
/// </summary>
internal sealed class TestHostApp : IAsyncDisposable
{
    public const string LocalIp = "127.0.0.1";
    public const string RemoteIp = "100.64.0.2";
    public const string PublicIp = "8.8.8.8";
    private const string RemoteIpHeader = "X-Test-Remote-Ip";

    private readonly WebApplication _app;
    private readonly ReleaseCheck _releases;

    private TestHostApp(WebApplication app, ReleaseCheck releases, TestServer server)
    {
        _app = app;
        _releases = releases;
        Server = server;
    }

    public TestServer Server { get; }

    public static async Task<TestHostApp> StartAsync(
        TacitService service, TacitOptions options, IReadOnlyList<string>? allowedHosts = null, Action? restart = null, Action? shutdown = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Logging.AddProvider(NullLoggerProvider.Instance);
        builder.Logging.AddFilter("Microsoft.Extensions.Hosting", LogLevel.None);
        builder.WebHost.UseTestServer();
        TacitApi.AddOpenApi(builder.Services);
        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            var remote = context.Request.Headers.TryGetValue(RemoteIpHeader, out var raw) && IPAddress.TryParse(raw, out var ip)
                ? ip
                : IPAddress.Loopback;
            context.Request.Headers.Remove(RemoteIpHeader);
            context.Connection.RemoteIpAddress = remote;
            context.Connection.LocalIpAddress = IPAddress.Loopback;
            await next(context);
        });
        var releases = new ReleaseCheck(options.LatestReleaseAddress, options.Time);
        TacitHost.ConfigureApp(app, service, options, releases, TacitHost.IsLoopback, allowedHosts ?? [], restart, shutdown);
        try
        {
            await app.StartAsync();
        }
        catch
        {
            releases.Dispose();
            await app.DisposeAsync();
            throw;
        }
        return new TestHostApp(app, releases, app.GetTestServer());
    }

    public HttpClient CreateClient(string remoteIp = LocalIp, string? host = null)
    {
        var handler = new PeerHeaderHandler(Server.CreateHandler(), remoteIp, host);
        return new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1/") };
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        _releases.Dispose();
    }

    private sealed class PeerHeaderHandler(HttpMessageHandler inner, string remoteIp, string? host) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.Remove(RemoteIpHeader);
            request.Headers.TryAddWithoutValidation(RemoteIpHeader, remoteIp);
            if (host is not null && request.Headers.Host is null)
                request.Headers.Host = host;
            return base.SendAsync(request, cancellationToken);
        }
    }
}
