// -----------------------------------------------------------------------
// <copyright file="PageAccess.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Net;
using Netclaw.Configuration;

namespace Netclaw.Web;

/// <summary>Marks each connection with the listener that accepted it. A request cannot change this mark.</summary>
internal sealed record ListenerFeature(bool ServesDaemons);

/// <summary>Decides if a request may use the page. This is the only barrier: the page has no sign-in of its own.</summary>
internal sealed class PageAccess
{
    // A proxy that runs on this host also connects from loopback. These headers show that the request came through one.
    private static readonly string[] ForwardedHeaders = ["Forwarded", "X-Forwarded-For", "X-Forwarded-Host", "X-Real-IP"];

    private readonly PageAccessConfig _config;
    private readonly string? _publicHost;
    private readonly IReadOnlyList<IPNetwork> _proxies;
    private readonly IReadOnlyList<IPNetwork> _clients;

    public PageAccess(PageAccessConfig config)
    {
        _config = config;
        _publicHost = config.PublicOrigin is { } origin ? new Uri(origin).Authority : null;
        _proxies = Parse(config.TrustedProxies);
        _clients = Parse(config.AllowedNetworks);
    }

    public bool IsAllowed(HttpContext context)
    {
        var request = context.Request;
        var peer = context.Connection.RemoteIpAddress;
        if (peer is null)
            return false;
        if (peer.IsIPv4MappedToIPv6)
            peer = peer.MapToIPv4();

        string pageOrigin;
        switch (_config.Mode)
        {
            case PageAccessModes.Loopback:
                // A name that points to 127.0.0.1 is a DNS rebinding attack, so only literal loopback hosts pass.
                if (!IPAddress.IsLoopback(peer)
                    || !LoopbackHostName.IsStrictLoopback(request.Host.Host.Trim('[', ']'))
                    || ForwardedHeaders.Any(request.Headers.ContainsKey))
                    return false;
                // An SSH port forward can change the port, so the origin comes from this request.
                pageOrigin = $"{request.Scheme}://{request.Host.Value}";
                break;
            // The proxy comes first: a range that also holds the proxy must not loosen the check of its requests.
            case PageAccessModes.Proxy when _proxies.Any(network => network.Contains(peer)):
                if (!IsPublicHost(request))
                    return false;
                pageOrigin = _config.PublicOrigin!;
                break;
            case PageAccessModes.Proxy or PageAccessModes.TrustedNetwork when _clients.Any(network => network.Contains(peer)):
                // An unlisted proxy in the range would open the page to all clients of that proxy.
                if (ForwardedHeaders.Any(request.Headers.ContainsKey))
                    return false;
                if (_config.Mode == PageAccessModes.TrustedNetwork && IsPublicHost(request))
                    pageOrigin = _config.PublicOrigin!;
                // A rebound name is never an IP address, so an address needs no setting.
                else if (IPAddress.TryParse(request.Host.Host.Trim('[', ']'), out _))
                    pageOrigin = $"{request.Scheme}://{request.Host.Value}";
                else
                    return false;
                break;
            default:
                return false;
        }

        var origins = request.Headers.Origin;
        if (origins.Count > 0)
            return origins.Count == 1 && string.Equals(origins[0], pageOrigin, StringComparison.OrdinalIgnoreCase);

        // Browsers send no Origin with an ordinary page load. They always send one with these requests.
        var needsOrigin = !(HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
                          || request.Headers.Upgrade.Count > 0;
        return !needsOrigin;
    }

    private bool IsPublicHost(HttpRequest request)
        => _publicHost is not null && string.Equals(request.Host.Value, _publicHost, StringComparison.OrdinalIgnoreCase);

    private static List<IPNetwork> Parse(List<string> networks)
        => networks.Select(value => PageAccessConfig.TryParseNetwork(value, out var network)
            ? network
            : throw new InvalidOperationException($"'{value}' is not an IP address or a CIDR range.")).ToList();
}
