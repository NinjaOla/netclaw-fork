// -----------------------------------------------------------------------
// <copyright file="WebLinkPolicyTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using Netclaw.Configuration;
using Netclaw.Daemon.WebLink;
using Netclaw.Tests.Utilities;
using Xunit;

namespace Netclaw.Daemon.Tests.WebLink;

// Netclaw.Actors.MutationTests compiles this file too, for the web-link gate.
public sealed class WebLinkPolicyTests
{
    [Theory]
    // All local chats
    [InlineData(true, "signalr/abc", null, true)]
    [InlineData(true, "C0123/1700000000.000100", null, false)]
    [InlineData(true, "signalr/abc", "tui", true)]
    [InlineData(true, "anything", "signalr", true)]
    [InlineData(true, "signalr/web-work/1", "tui", true)]
    [InlineData(true, "signalr/abc", "slack", false)]
    [InlineData(true, "signalr/abc", "discord", false)]
    [InlineData(true, "signalr/abc", "not-a-channel", false)]
    // Own chats only
    [InlineData(false, "signalr/web-home/1", "tui", true)]
    [InlineData(false, "signalr/web-home/1", null, true)]
    [InlineData(false, "signalr/web-home/1", "slack", false)]
    [InlineData(false, "signalr/web-home-2/1", "tui", false)]
    [InlineData(false, "signalr/web-work/1", null, false)]
    [InlineData(false, "signalr/abc", "tui", false)]
    [InlineData(false, "signalr/abc", null, false)]
    public void Only_a_permitted_local_chat_opens(bool allowLocalChats, string sessionId, string? catalogChannel, bool allowed)
        => Assert.Equal(allowed, WebLinkPolicy.MayOpen(Link(allowLocalChats: allowLocalChats), sessionId, catalogChannel));

    [Fact]
    public void New_chat_belongs_only_to_its_link()
    {
        var sessionId = WebLinkPolicy.NewSessionId("home");
        Assert.True(WebLinkPolicy.MayOpen(Link(), sessionId, null));
        Assert.False(WebLinkPolicy.MayOpen(new NamedWebLink("work", new WebLinkConfig()), sessionId, null));
        Assert.NotEqual(sessionId, WebLinkPolicy.NewSessionId("home"));
    }

    [Theory]
    [InlineData(true, "web-link/home", "Offer")]
    [InlineData(true, "local", "Offer")]
    [InlineData(false, "web-link/home", "Deny")]
    [InlineData(false, "web-link/work", "ShowOnly")]
    [InlineData(false, "local", "ShowOnly")]
    [InlineData(false, null, "ShowOnly")]
    public void Prompt_needs_permission_of_the_daemon(bool allow, string? requester, string expected)
        => Assert.Equal(expected, WebLinkPolicy.DecidePrompt(Link(allowApprovals: allow), requester).ToString());

    [Fact]
    public void Only_an_attached_file_inside_the_session_is_readable()
    {
        using var root = new DisposableTempDir();
        var session = Directory.CreateDirectory(Path.Combine(root.Path, "session")).FullName;
        var (attached, other, secret) = (Path.Combine(session, "a.txt"), Path.Combine(session, "b.txt"), Path.Combine(root.Path, "secrets.json"));
        foreach (var file in new[] { attached, other, secret })
            File.WriteAllText(file, "x");
        var link = Link();

        Assert.Null(WebLinkPolicy.RefuseFileRead(link, [attached], attached, session));
        Assert.Contains("did not attach", WebLinkPolicy.RefuseFileRead(link, [attached], other, session));
        Assert.NotNull(WebLinkPolicy.RefuseFileRead(link, [], attached, session));
        Assert.NotNull(WebLinkPolicy.RefuseFileRead(link, [secret], secret, session));

        File.Delete(attached);
        File.CreateSymbolicLink(attached, secret);
        Assert.NotNull(WebLinkPolicy.RefuseFileRead(link, [attached], attached, session));
    }

    [Fact]
    public void Files_need_the_permission_that_is_on_by_default()
    {
        Assert.Null(WebLinkPolicy.RefuseAttachments(Link()));
        var closed = new NamedWebLink("home", new WebLinkConfig { AllowAttachments = false });
        Assert.Contains("WebChannel.Links.home.AllowAttachments", WebLinkPolicy.RefuseAttachments(closed));
        // The setting is the reason also for a file that the agent did not attach.
        Assert.Contains("AllowAttachments", WebLinkPolicy.RefuseFileRead(closed, [], "/s/a", "/s"));
    }

    [Fact]
    public void Web_identity_is_not_the_local_process()
    {
        var principal = WebLinkPolicy.CreatePrincipal("home");
        Assert.Equal(nameof(TransportAuthenticity.Verified), principal.FindFirst(NetclawClaimTypes.TransportAuthenticity)?.Value);
        Assert.Equal(nameof(PrincipalClassification.Operator), principal.FindFirst(NetclawClaimTypes.PrincipalClassification)?.Value);
        Assert.Equal("web-link/home", principal.FindFirst(NetclawClaimTypes.DeviceId)?.Value);
    }

    private static NamedWebLink Link(bool allowApprovals = false, bool allowLocalChats = false)
        => new("home", new WebLinkConfig { AllowApprovals = allowApprovals, AllowLocalChats = allowLocalChats });
}
