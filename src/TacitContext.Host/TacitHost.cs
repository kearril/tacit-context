using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TacitContext.Core;
using TacitContext.Core.Service;
using TacitContext.Core.Updates;
using TacitContext.Host.Api;

namespace TacitContext.Host;

/// <summary>
/// Serves the HTTP API and the web interface of a started <see cref="TacitService"/> on every IPv4 address of this
/// machine, without a login: requests from outside the private networks (<see cref="PrivateNetworks"/>) are refused.
/// </summary>
internal sealed class TacitHost : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly ReleaseCheck _releases;

    private TacitHost(WebApplication app, ReleaseCheck releases, Uri endpoint)
    {
        _app = app;
        _releases = releases;
        Endpoint = endpoint;
    }

    /// <summary>The loopback address the CLI calls, such as http://127.0.0.1:18888/.</summary>
    public Uri Endpoint { get; }

    /// <summary>Null when the port is taken. <paramref name="restart"/> and <paramref name="shutdown"/> run once their request has been answered.</summary>
    public static Task<TacitHost?> TryStartAsync(
        TacitService service, TacitOptions options, int port, ILoggerProvider logs, IReadOnlyList<string>? allowedHosts = null,
        Action? restart = null, Action? shutdown = null, CancellationToken cancellationToken = default) =>
        TryStartAsync(service, options, port, IPAddress.Any, logs, IsLoopback, allowedHosts, restart, shutdown, cancellationToken);

    /// <summary>
    /// Internal entry point allowing tests to listen on <see cref="IPAddress.Loopback"/> alone with a custom locality check.
    /// </summary>
    internal static async Task<TacitHost?> TryStartAsync(
        TacitService service, TacitOptions options, int port, IPAddress listen, ILoggerProvider logs, Func<IPAddress?, bool> isLocal,
        IReadOnlyList<string>? allowedHosts = null, Action? restart = null, Action? shutdown = null, CancellationToken cancellationToken = default)
    {
        // Loopback is always listened on: a port taken there means another service runs.
        if (port != 0 && PortTaken(port))
            return null;
        var everywhere = listen.Equals(IPAddress.Any);
        try
        {
            return await StartOnAsync(service, options, port, everywhere, logs, isLocal, allowedHosts ?? [], restart, shutdown, cancellationToken);
        }
        catch (IOException e) when (e.InnerException is AddressInUseException)
        {
            return null;
        }
        catch (Exception e) when (everywhere && e is IOException or SocketException)
        {
            // Another address refused the port: the service still runs for this machine, and says why.
            service.ListenerProblem = $"Could not listen on other addresses ({(e.InnerException ?? e).Message}); serving on 127.0.0.1 only.";
        }

        try
        {
            var host = await StartOnAsync(service, options, port, everywhere: false, logs, isLocal, allowedHosts ?? [], restart, shutdown, cancellationToken);
            host._app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("TacitContext.Api").LogWarning("{Problem}", service.ListenerProblem);
            return host;
        }
        catch (IOException e) when (e.InnerException is AddressInUseException)
        {
            return null;
        }
    }

    private static async Task<TacitHost> StartOnAsync(
        TacitService service, TacitOptions options, int port, bool everywhere, ILoggerProvider logs, Func<IPAddress?, bool> isLocal,
        IReadOnlyList<string> allowedHosts, Action? restart, Action? shutdown, CancellationToken cancellationToken)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Logging.AddProvider(logs);
        builder.Logging.AddFilter("Microsoft.Extensions.Hosting", LogLevel.None);
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            // Elsewhere 0.0.0.0 covers loopback and cannot share its port with 127.0.0.1; Windows allows both.
            if (!everywhere || OperatingSystem.IsWindows())
                kestrel.Listen(IPAddress.Loopback, port);
            if (everywhere)
                kestrel.Listen(IPAddress.Any, port);
        });
        TacitApi.AddOpenApi(builder.Services);
        var app = builder.Build();
        var releases = new ReleaseCheck(options.LatestReleaseAddress, options.Time);
        ConfigureApp(app, service, options, releases, isLocal, allowedHosts, restart, shutdown);
        try
        {
            await app.StartAsync(cancellationToken);
        }
        catch
        {
            releases.Dispose();
            await app.DisposeAsync();
            throw;
        }

        var bound = new Uri(app.Urls.First()).Port;
        return new TacitHost(app, releases, new Uri($"http://127.0.0.1:{bound}/"));
    }

    internal static void ConfigureApp(
        WebApplication app, TacitService service, TacitOptions options, ReleaseCheck releases,
        Func<IPAddress?, bool> isLocal, IReadOnlyList<string> allowedHosts, Action? restart, Action? shutdown = null)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("TacitContext.Api");
        var names = new HostNames(options.HostName, allowedHosts);
        app.Use(async (context, next) =>
        {
            if (PrivateNetworks.Refusal(context.Connection.RemoteIpAddress) is { } refusal)
            {
                await TacitApi.Reply(refusal, StatusCodes.Status403Forbidden).ExecuteAsync(context);
                return;
            }
            await next(context);
        });
        WebInterface.Map(app, options.WebRoot, isLocal, names);
        TacitApi.Map(app, service, options, releases, isLocal, names, restart, logger, shutdown);
    }

    /// <summary>
    /// Whether another program listens on the port, on loopback or on all addresses; checked again when the host starts.
    /// Both are tried: off Windows a socket that reuses addresses still binds 127.0.0.1 beside one listening on 0.0.0.0.
    /// </summary>
    public static bool PortTaken(int port) =>
        new[] { IPAddress.Loopback, IPAddress.Any }.Any(address => Bind(address, port) is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse });

    private static SocketException? Bind(IPAddress address, int port)
    {
        try
        {
            using var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            // Off Windows a port left in TIME_WAIT by an earlier run is bound again, not reported as taken.
            if (!OperatingSystem.IsWindows())
                socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            socket.Bind(new IPEndPoint(address, port));
            return null;
        }
        catch (SocketException e)
        {
            return e;
        }
    }

    internal static bool IsLoopback(IPAddress? peer) =>
        peer is not null && IPAddress.IsLoopback(peer.IsIPv4MappedToIPv6 ? peer.MapToIPv4() : peer);

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        _releases.Dispose();
    }
}
