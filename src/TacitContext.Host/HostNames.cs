using System.Net;

namespace TacitContext.Host;

/// <summary>
/// The host names a request from another device may use. A page that rebinds its own name to this machine's address
/// would pass the origin check, so only names that belong to this machine are served: the address the request came in
/// on, this machine's name alone or as name.local or name.&lt;tailnet&gt;.ts.net (Tailscale MagicDNS), and server.allowedHosts.
/// </summary>
internal sealed class HostNames(string machine, IReadOnlyList<string> allowed)
{
    private readonly string _machine = machine.Split('.')[0].ToLowerInvariant();
    private readonly HashSet<string> _allowed = new(allowed, StringComparer.OrdinalIgnoreCase);

    public bool Allows(string name, IPAddress? local)
    {
        var lower = name.ToLowerInvariant();
        if (_allowed.Contains(lower) || lower == _machine || lower == _machine + ".local"
            || (lower.StartsWith(_machine + ".", StringComparison.Ordinal) && lower.EndsWith(".ts.net", StringComparison.Ordinal)))
            return true;
        if (local is null)
            return false;
        var bound = local.IsIPv4MappedToIPv6 ? local.MapToIPv4() : local;
        return IPAddress.TryParse(name, out var named) && named.Equals(bound);
    }
}
