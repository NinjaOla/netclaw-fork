// -----------------------------------------------------------------------
// <copyright file="WebLinkPolicyTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using Netclaw.Configuration;
using Netclaw.Daemon.WebLink;
using Xunit;

namespace Netclaw.Daemon.Tests.WebLink;

// Netclaw.Actors.MutationTests compiles this file too, for the web-link gate.
public sealed class WebLinkPolicyTests
{
    [Theory]
    [InlineData("signalr/abc", null, true)]
    [InlineData("C0123/1700000000.000100", null, false)]
    [InlineData("signalr/abc", "tui", true)]
    [InlineData("anything", "signalr", true)]
    [InlineData("signalr/abc", "slack", false)]
    [InlineData("signalr/abc", "discord", false)]
    [InlineData("signalr/abc", "not-a-channel", false)]
    public void Only_a_local_chat_session_opens(string sessionId, string? catalogChannel, bool allowed)
        => Assert.Equal(allowed, WebLinkPolicy.MayOpen(sessionId, catalogChannel));

    [Theory]
    [InlineData(true, "web-link", "Offer")]
    [InlineData(true, "local", "Offer")]
    [InlineData(false, "web-link", "Deny")]
    [InlineData(false, "local", "ShowOnly")]
    [InlineData(false, null, "ShowOnly")]
    public void Prompt_needs_permission_of_the_daemon(bool allow, string? requester, string expected)
        => Assert.Equal(expected, WebLinkPolicy.DecidePrompt(allow, requester).ToString());

    [Fact]
    public void Web_identity_is_not_the_local_process()
    {
        var principal = WebLinkPolicy.CreatePrincipal();
        Assert.Equal(nameof(TransportAuthenticity.Verified), principal.FindFirst(NetclawClaimTypes.TransportAuthenticity)?.Value);
        Assert.Equal(nameof(PrincipalClassification.Operator), principal.FindFirst(NetclawClaimTypes.PrincipalClassification)?.Value);
        Assert.Equal("web-link", principal.FindFirst(NetclawClaimTypes.DeviceId)?.Value);
    }
}
