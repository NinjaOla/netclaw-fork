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

    [Theory]
    [InlineData(Host, null, "GET", false, true)]
    [InlineData(Host, Origin, "GET", true, true)]
    [InlineData(Host, null, "GET", true, false)]
    [InlineData(Host, "https://evil.example", "GET", true, false)]
    [InlineData("evil.example", null, "GET", false, false)]
    public void Trusted_network_mode(string host, string? origin, string method, bool upgrade, bool allowed)
    {
        var context = Request("10.0.0.50", host, origin, method);
        if (upgrade)
            context.Request.Headers.Upgrade = "websocket";
        var access = new PageAccess(new PageAccessConfig { Mode = PageAccessModes.TrustedNetwork, PublicOrigin = Origin });
        Assert.Equal(allowed, access.IsAllowed(context));
    }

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
