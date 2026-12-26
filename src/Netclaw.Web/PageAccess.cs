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

    public PageAccess(PageAccessConfig config)
    {
        _config = config;
        _publicHost = config.PublicOrigin is { } origin ? new Uri(origin).Authority : null;
        _proxies = config.TrustedProxies
            .Select(value => PageAccessConfig.TryParseNetwork(value, out var network)
                ? network
                : throw new InvalidOperationException($"Access.TrustedProxies has the invalid value '{value}'."))
            .ToList();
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
            case PageAccessModes.Proxy when _proxies.Any(network => network.Contains(peer)):
            case PageAccessModes.TrustedNetwork:
                if (!string.Equals(request.Host.Value, _publicHost, StringComparison.OrdinalIgnoreCase))
                    return false;
                pageOrigin = _config.PublicOrigin!;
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
}
