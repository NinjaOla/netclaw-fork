// -----------------------------------------------------------------------
// <copyright file="IChatConnection.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using Netclaw.Actors.Protocol;

namespace Netclaw.Web;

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
    public static readonly ChatSendResult Admitted = new(ChatSendStatus.Admitted);
}

/// <summary>A daemon is offline, refused a request, or did not answer. The page shows the message.</summary>
internal sealed class ChatConnectionException(string message, Exception? inner = null) : Exception(message, inner);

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
