// -----------------------------------------------------------------------
// <copyright file="WebLinkPolicy.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Security.Claims;
using Netclaw.Actors.Channels;
using Netclaw.Actors.Protocol;
using Netclaw.Configuration;

namespace Netclaw.Daemon.WebLink;

internal enum WebLinkPromptAction
{
    /// <summary>The page can answer the prompt.</summary>
    Offer,

    /// <summary>The page shows the prompt without options, and the daemon denies the call.</summary>
    Deny,

    /// <summary>The page shows the prompt without options. The requester answers it on another client.</summary>
    ShowOnly
}

/// <summary>
/// The decisions that the daemon makes about its web chat server. The server is a separate machine, so no
/// value from it selects an identity, an audience, or a permission.
/// </summary>
internal static class WebLinkPolicy
{
    /// <summary>The sender of each web message. It is constant, so a prompt can get its answer after a reconnect.</summary>
    public const string SenderId = "web-link";

    // SessionRegistry gives this prefix to each session that a local client creates.
    private const string LocalSessionPrefix = "signalr/";

    /// <summary>
    /// The identity of web messages. A later contract version can carry a user of the web server. Map that user
    /// to a sender and a principal here, as the Discord ACL policy does.
    /// </summary>
    public static ClaimsPrincipal CreatePrincipal() => new(new ClaimsIdentity(
    [
        new Claim(NetclawClaimTypes.PrincipalClassification, nameof(PrincipalClassification.Operator)),
        new Claim(NetclawClaimTypes.TransportAuthenticity, nameof(TransportAuthenticity.Verified)),
        new Claim(NetclawClaimTypes.DeviceId, SenderId)
    ], "WebLink"));

    // <web-link-session>
    /// <summary>
    /// A web message carries Personal audience, so it must never enter the session of a shared channel.
    /// </summary>
    /// <param name="sessionId">The session that the web server asks for.</param>
    /// <param name="catalogChannel">The channel in the session catalog, or null when the catalog has no row.</param>
    public static bool MayOpen(string sessionId, string? catalogChannel)
        => catalogChannel is null
            ? sessionId.StartsWith(LocalSessionPrefix, StringComparison.Ordinal)
            : IsLocalChannel(catalogChannel);

    public static bool IsLocalChannel(string channel)
        => ChannelTypeExtensions.TryFromWireValue(channel, out var type)
           && type is ChannelType.Tui or ChannelType.SignalR;
    // </web-link-session>

    // <web-link-prompt>
    /// <summary>
    /// Without permission, a prompt of a web message is denied at once, because nobody could answer it.
    /// A prompt of another sender is not the business of the web server, so it stays open for that sender.
    /// </summary>
    public static WebLinkPromptAction DecidePrompt(bool allowApprovals, string? requesterSenderId)
        => allowApprovals
            ? WebLinkPromptAction.Offer
            : string.Equals(requesterSenderId, SenderId, StringComparison.Ordinal)
                ? WebLinkPromptAction.Deny
                : WebLinkPromptAction.ShowOnly;
    // </web-link-prompt>
}
