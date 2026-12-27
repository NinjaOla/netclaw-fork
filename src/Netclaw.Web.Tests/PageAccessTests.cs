// -----------------------------------------------------------------------
// <copyright file="PageAccessTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Net;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Netclaw.Web.Tests;

public sealed class PageAccessTests
{
    private const string Origin = "https://chat.example.com";
    private const string Host = "chat.example.com";

    [Theory]
    [InlineData("127.0.0.1", "localhost:5280", null, "GET", true)]
    [InlineData("::1", "[::1]:5280", null, "GET", true)]
    [InlineData("::ffff:127.0.0.1", "127.0.0.1:5280", null, "GET", true)]
    [InlineData("127.0.0.1", "localhost:9000", "http://localhost:9000", "POST", true)]
    [InlineData("127.0.0.1", "localhost:5280", null, "POST", false)]
    [InlineData("127.0.0.1", "localhost:5280", "http://localhost:9000", "POST", false)]
    [InlineData("127.0.0.1", "localhost:5280", "null", "POST", false)]
    // The name of the attacker points to 127.0.0.1.
    [InlineData("127.0.0.1", "evil.example", null, "GET", false)]
    [InlineData("10.0.0.50", "localhost:5280", null, "GET", false)]
    public void Loopback_mode(string peer, string host, string? origin, string method, bool allowed)
        => Assert.Equal(allowed, new PageAccess(new PageAccessConfig()).IsAllowed(Request(peer, host, origin, method)));

    [Theory]
    [InlineData("X-Forwarded-For")]
    [InlineData("Forwarded")]
    public void Loopback_mode_refuses_a_proxy_on_the_same_host(string header)
    {
        var context = Request("127.0.0.1", "127.0.0.1:5280", null, "GET");
        context.Request.Headers[header] = "203.0.113.9";
        Assert.False(new PageAccess(new PageAccessConfig()).IsAllowed(context));
    }

    [Theory]
    [InlineData("10.0.0.2", Host, null, "GET", true)]
    [InlineData("::ffff:10.0.0.2", Host, Origin, "POST", true)]
    [InlineData("172.18.0.7", Host, null, "GET", true)]
    [InlineData("10.0.0.50", Host, null, "GET", false)]
    [InlineData("127.0.0.1", Host, null, "GET", false)]
    [InlineData("10.0.0.2", "10.0.0.5:5280", null, "GET", false)]
    [InlineData("10.0.0.2", Host, "https://evil.example", "POST", false)]
    [InlineData("10.0.0.2", Host, null, "POST", false)]
    public void Proxy_mode(string peer, string host, string? origin, string method, bool allowed)
    {
        var access = new PageAccess(new PageAccessConfig
        {
            Mode = PageAccessModes.Proxy, PublicOrigin = Origin, TrustedProxies = ["10.0.0.2", "172.18.0.0/16"]
        });
        Assert.Equal(allowed, access.IsAllowed(Request(peer, host, origin, method)));
    }

    private const string Server = "192.168.0.5:5280";

    [Theory]
    [InlineData("192.168.0.50", Server, null, "GET", true)]
    [InlineData("::ffff:192.168.0.50", Server, "http://" + Server, "POST", true)]
    [InlineData("fd00::50", "[fd00::5]:5280", null, "GET", true)]
    [InlineData("192.168.1.50", Server, null, "GET", false)]
    [InlineData("127.0.0.1", "127.0.0.1:5280", null, "GET", false)]
    [InlineData("192.168.0.50", "evil.example:5280", null, "GET", false)]
    [InlineData("192.168.0.50", Server, "http://evil.example", "POST", false)]
    [InlineData("192.168.0.50", Server, null, "POST", false)]
    public void Allowed_network_uses_the_address_of_the_server(string peer, string host, string? origin, string method, bool allowed)
    {
        var request = Request(peer, host, origin, method);
        Assert.Equal(allowed, new PageAccess(TrustedNetwork(null)).IsAllowed(request));
        Assert.Equal(allowed, new PageAccess(ProxyAndNetwork()).IsAllowed(request));
    }

    [Theory]
    [InlineData("192.168.0.2", Host, Origin, true)]
    // The proxy is in the allowed range, and its requests still need the public origin.
    [InlineData("192.168.0.2", Server, "http://" + Server, false)]
    // The public name belongs to the sign-in of the proxy.
    [InlineData("192.168.0.50", Host, Origin, false)]
    public void Allowed_network_does_not_change_the_proxy_check(string peer, string host, string origin, bool allowed)
        => Assert.Equal(allowed, new PageAccess(ProxyAndNetwork()).IsAllowed(Request(peer, host, origin, "POST")));

    [Theory]
    [InlineData("X-Forwarded-For")]
    [InlineData("Forwarded")]
    public void Allowed_network_refuses_an_unlisted_proxy(string header)
    {
        var context = Request("192.168.0.50", Server, null, "GET");
        context.Request.Headers[header] = "203.0.113.9";
        Assert.False(new PageAccess(TrustedNetwork(null)).IsAllowed(context));
    }

    [Theory]
    [InlineData(Host, null, "GET", false, true)]
    [InlineData(Host, Origin, "GET", true, true)]
    [InlineData(Host, null, "GET", true, false)]
    [InlineData(Host, "https://evil.example", "GET", true, false)]
    [InlineData("evil.example", null, "GET", false, false)]
    public void Trusted_network_mode(string host, string? origin, string method, bool upgrade, bool allowed)
    {
        var context = Request("192.168.0.50", host, origin, method);
        if (upgrade)
            context.Request.Headers.Upgrade = "websocket";
        Assert.Equal(allowed, new PageAccess(TrustedNetwork(Origin)).IsAllowed(context));
    }

    private static PageAccessConfig TrustedNetwork(string? origin) => new()
    {
        Mode = PageAccessModes.TrustedNetwork, PublicOrigin = origin, AllowedNetworks = ["192.168.0.0/24", "fd00::/64"]
    };

    private static PageAccessConfig ProxyAndNetwork() => new()
    {
        Mode = PageAccessModes.Proxy, PublicOrigin = Origin, TrustedProxies = ["192.168.0.2"], AllowedNetworks = ["192.168.0.0/24", "fd00::/64"]
    };

    private static DefaultHttpContext Request(string peer, string host, string? origin, string method)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(peer);
        context.Request.Scheme = "http";
        context.Request.Method = method;
        context.Request.Host = new HostString(host);
        if (origin is not null)
            context.Request.Headers.Origin = origin;
        return context;
    }
}
