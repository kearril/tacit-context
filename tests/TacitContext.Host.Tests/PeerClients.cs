using System.Net;
using System.Net.Sockets;

namespace TacitContext.Host.Tests;

internal static class PeerClients
{
    // Host locality is narrowed to 127.0.0.1 in tests; 127.0.0.2 acts as a remote peer (requires lo0 alias on macOS).
    public static readonly IPAddress RemoteAddress = IPAddress.Parse("127.0.0.2");

    public static bool OnlyLoopbackIsLocal(IPAddress? peer) => peer?.Equals(IPAddress.Loopback) ?? false;

    public static HttpClient Local(bool followRedirects = true) =>
        new(new SocketsHttpHandler { AllowAutoRedirect = followRedirects });

    // UseCookies=false ensures each request sends only the exact cookie header supplied by the test.
    public static HttpClient Remote(bool followRedirects = true) =>
        new(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = followRedirects, ConnectCallback = ConnectFromRemoteAddress });

    private static async ValueTask<Stream> ConnectFromRemoteAddress(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            socket.Bind(new IPEndPoint(RemoteAddress, 0));
            await socket.ConnectAsync(context.DnsEndPoint, cancellationToken);
        }
        catch (SocketException e) when (e.SocketErrorCode == SocketError.AddressNotAvailable)
        {
            socket.Dispose();
            throw new InvalidOperationException(
                $"{RemoteAddress} is not a local address here. macOS has only 127.0.0.1 on lo0 by default; add the other one with "
                + $"'sudo ifconfig lo0 alias {RemoteAddress} up' (see docs/development.md).", e);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
        return new NetworkStream(socket, ownsSocket: true);
    }
}
