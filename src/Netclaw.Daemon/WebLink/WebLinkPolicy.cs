// -----------------------------------------------------------------------
// <copyright file="WebLinkPolicy.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Security.Claims;
using Netclaw.Actors.Channels;
using Netclaw.Actors.Protocol;
using Netclaw.Configuration;
using Netclaw.Security;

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
/// The decisions that the daemon makes about a web chat server. The server is a separate machine, so no
/// value from it selects an identity, an audience, or a permission.
/// </summary>
internal static class WebLinkPolicy
{
    /// <summary>
    /// The sender of each message of a link. It is constant, so a prompt can get its answer after a reconnect. It is
    /// different for each link, so a server with approvals cannot answer a prompt of a server without them.
    /// </summary>
    public static string SenderId(string linkName) => $"web-link/{linkName}";

    // SessionRegistry gives this prefix to each session that a local client creates.
    private const string LocalSessionPrefix = "signalr/";

    /// <summary>
    /// The identity of web messages. A later contract version can carry a user of the web server. Map that user
    /// to a sender and a principal here, as the Discord ACL policy does.
    /// </summary>
    public static ClaimsPrincipal CreatePrincipal(string linkName) => new(new ClaimsIdentity(
    [
        new Claim(NetclawClaimTypes.PrincipalClassification, nameof(PrincipalClassification.Operator)),
        new Claim(NetclawClaimTypes.TransportAuthenticity, nameof(TransportAuthenticity.Verified)),
        new Claim(NetclawClaimTypes.DeviceId, SenderId(linkName))
    ], "WebLink"));

    /// <summary>The ID of a new chat. It holds the link that owns the chat, so the owner is as durable as the session.</summary>
    public static string NewSessionId(string linkName) => $"{OwnSessionPrefix(linkName)}{Guid.NewGuid():N}";

    // The last slash keeps the link "home" away from the chats of the link "home-2".
    private static string OwnSessionPrefix(string linkName) => $"{LocalSessionPrefix}web-{linkName}/";

    // <web-link-session>
    /// <summary>
    /// A web message carries Personal audience, so it must never enter the session of a shared channel. A link
    /// without <see cref="WebLinkConfig.AllowLocalChats"/> gets only the chats that started through it.
    /// </summary>
    /// <param name="link">The link of the web server.</param>
    /// <param name="sessionId">The session that the web server asks for.</param>
    /// <param name="catalogChannel">The channel in the session catalog, or null when the catalog has no row.</param>
    public static bool MayOpen(NamedWebLink link, string sessionId, string? catalogChannel)
        => (link.Config.AllowLocalChats || sessionId.StartsWith(OwnSessionPrefix(link.Name), StringComparison.Ordinal))
           && (catalogChannel is null
               ? sessionId.StartsWith(LocalSessionPrefix, StringComparison.Ordinal)
               : IsLocalChannel(catalogChannel));

    private static bool IsLocalChannel(string channel)
        => ChannelTypeExtensions.TryFromWireValue(channel, out var type)
           && type is ChannelType.Tui or ChannelType.SignalR;
    // </web-link-session>

    // <web-link-prompt>
    /// <summary>
    /// Without permission, a prompt of a web message is denied at once, because nobody could answer it.
    /// A prompt of another sender is not the business of this web server, so it stays open for that sender.
    /// </summary>
    public static WebLinkPromptAction DecidePrompt(NamedWebLink link, string? requesterSenderId)
        => link.Config.AllowApprovals
            ? WebLinkPromptAction.Offer
            : string.Equals(requesterSenderId, SenderId(link.Name), StringComparison.Ordinal)
                ? WebLinkPromptAction.Deny
                : WebLinkPromptAction.ShowOnly;
    // </web-link-prompt>

    // <web-link-file>
    /// <summary>Returns the reason for a refusal, or null when the link may transfer files.</summary>
    public static string? RefuseAttachments(NamedWebLink link)
        => link.Config.AllowAttachments
            ? null
            : $"This daemon does not transfer files with this web chat. Set {link.Setting(nameof(WebLinkConfig.AllowAttachments))} to true to permit them.";

    /// <summary>
    /// The web server names a path, but only a file that the agent attached in this chat passes. The folder check stops
    /// a file that a link replaced after the agent attached it.
    /// </summary>
    /// <returns>The reason for a refusal, or null.</returns>
    public static string? RefuseFileRead(
        NamedWebLink link, IReadOnlyCollection<string> sentFiles, string path, string sessionDirectory)
        => RefuseAttachments(link)
           ?? (sentFiles.Contains(path, StringComparer.Ordinal) && PathUtility.IsWithinRootWithoutLinks(path, sessionDirectory)
               ? null
               : "The agent did not attach this file in this open chat. Ask the agent to attach it again.");
    // </web-link-file>
}
