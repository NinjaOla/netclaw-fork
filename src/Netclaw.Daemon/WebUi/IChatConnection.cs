// -----------------------------------------------------------------------
// <copyright file="IChatConnection.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;
using Netclaw.Actors.Channels;
using Netclaw.Actors.Protocol;
using Netclaw.Daemon.Gateway;

namespace Netclaw.Daemon.WebUi;

/// <summary>How a daemon answered one chat message.</summary>
internal enum ChatSendStatus
{
    Admitted,

    /// <summary>The daemon did not accept the text. The operator can send it again.</summary>
    Rejected,

    /// <summary>The daemon can have the text. The page must not send it again by itself.</summary>
    Unconfirmed
}

internal sealed record ChatSendResult(ChatSendStatus Status, string? Reason = null)
{
    private const string UnconfirmedPrefix = "Message admission is unconfirmed";
    private const string RemoteHubExceptionMarker = "HubException: ";

    public static readonly ChatSendResult Admitted = new(ChatSendStatus.Admitted);

    /// <summary>
    /// <see cref="SessionRegistry"/> throws a <see cref="HubException"/> before dispatch or after an explicit
    /// rejection, with one exception: an acknowledgement that did not arrive.
    /// </summary>
    public static ChatSendResult FromRegistryMessage(string message)
        => message.StartsWith(UnconfirmedPrefix, StringComparison.Ordinal)
            ? new ChatSendResult(ChatSendStatus.Unconfirmed, message)
            : new ChatSendResult(ChatSendStatus.Rejected, StripPrefix(message, SessionEnsureResultDto.TextRejectionPrefix));

    /// <summary>
    /// A remote hub wraps the registry message. Text without the wrapper is an unknown server failure, which
    /// does not prove a rejection.
    /// </summary>
    public static ChatSendResult FromRemoteMessage(string message)
    {
        var marker = message.IndexOf(RemoteHubExceptionMarker, StringComparison.Ordinal);
        return marker < 0
            ? new ChatSendResult(ChatSendStatus.Unconfirmed, message)
            : FromRegistryMessage(message[(marker + RemoteHubExceptionMarker.Length)..]);
    }

    private static string StripPrefix(string text, string prefix)
        => text.StartsWith(prefix, StringComparison.Ordinal) ? text[prefix.Length..] : text;
}

/// <summary>
/// One attachment of a page to one session on one daemon. A session change disposes the connection and
/// creates another one, so late output of the old session has no path to the page.
/// </summary>
internal interface IChatConnection : IAsyncDisposable
{
    /// <summary>Attaches to <paramref name="sessionId"/>, or creates a session when it is null.</summary>
    Task<string> OpenAsync(string? sessionId, CancellationToken cancellationToken);

    Task<ChatSendResult> SendAsync(string text, CancellationToken cancellationToken);

    Task RespondAsync(string callId, string selectedKey, CancellationToken cancellationToken);
}

/// <summary>Receives the output of an <see cref="IChatConnection"/>.</summary>
internal interface IChatConnectionObserver
{
    Task OnOutputAsync(SessionOutputDto output);

    Task OnDroppedAsync(string reason);
}

/// <summary>Attaches a page to this daemon through <see cref="SessionRegistry"/>, the same path as a hub client.</summary>
internal sealed class LocalChatConnection(
    SessionRegistry registry,
    SessionClientDirectory directory,
    ClaimsPrincipal principal,
    IChatConnectionObserver observer) : IChatConnection, ISessionHubClient
{
    private readonly string _connectionId = $"web-{Guid.NewGuid():N}";
    private string? _sessionId;

    public async Task<string> OpenAsync(string? sessionId, CancellationToken cancellationToken)
    {
        directory.Register(_connectionId, this);
        var ensured = await registry.EnsureSessionAsync(
            _connectionId, sessionId, ChannelType.Tui.ToWireValue(), principal);
        return _sessionId = ensured.SessionId;
    }

    public async Task<ChatSendResult> SendAsync(string text, CancellationToken cancellationToken)
    {
        try
        {
            await registry.SendMessageAsync(_connectionId, RequireSession(), text, principal);
            return ChatSendResult.Admitted;
        }
        catch (HubException ex)
        {
            return ChatSendResult.FromRegistryMessage(ex.Message);
        }
    }

    public Task RespondAsync(string callId, string selectedKey, CancellationToken cancellationToken)
        => registry.RespondToInteractionAsync(_connectionId, RequireSession(), callId, selectedKey, principal);

    Task ISessionHubClient.ReceiveOutput(SessionOutputDto output) => observer.OnOutputAsync(output);

    public async ValueTask DisposeAsync()
    {
        directory.Unregister(_connectionId);
        await registry.OnDisconnectedAsync(_connectionId);
    }

    private string RequireSession()
        => _sessionId ?? throw new InvalidOperationException("The chat connection is not open.");
}
