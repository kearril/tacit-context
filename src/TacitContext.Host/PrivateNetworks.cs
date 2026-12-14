using System.Net;
using TacitContext.Core;
using TacitContext.Host.Api;

namespace TacitContext.Host;

/// <summary>
/// The networks a request may come from: this machine, the private IPv4 ranges, Tailscale's 100.64.0.0/10, and IPv6
/// unique local and link-local addresses. The service has no login, so a machine on a public address, such as a cloud
/// server, is never open to the internet.
/// </summary>
internal static class PrivateNetworks
{
    private static readonly (IPAddress Network, int Bits)[] Ranges =
    [
        (IPAddress.Parse("127.0.0.0"), 8),
        (IPAddress.Parse("10.0.0.0"), 8),
        (IPAddress.Parse("172.16.0.0"), 12),
        (IPAddress.Parse("192.168.0.0"), 16),
        (IPAddress.Parse("100.64.0.0"), 10),
        (IPAddress.IPv6Loopback, 128),
        (IPAddress.Parse("fc00::"), 7),
        (IPAddress.Parse("fe80::"), 10),
    ];

    public static bool Contains(IPAddress address)
    {
        var peer = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return Ranges.Any(range => range.Network.AddressFamily == peer.AddressFamily && Within(peer, range.Network, range.Bits));
    }

    public static ApiFailure? Refusal(IPAddress? peer) =>
        peer is not null && Contains(peer) ? null
            : new ApiFailure(TacitError.ApiSourceRefused, "Only this machine and private networks (LAN, Tailscale) are served; this request came from elsewhere.");

    private static bool Within(IPAddress address, IPAddress network, int bits)
    {
        var a = address.GetAddressBytes();
        var n = network.GetAddressBytes();
        for (var i = 0; i < bits / 8; i++)
        {
            if (a[i] != n[i])
                return false;
        }
        var rest = bits % 8;
        if (rest == 0)
            return true;
        var mask = (byte)(0xFF << (8 - rest));
        return (a[bits / 8] & mask) == (n[bits / 8] & mask);
    }
}
