// -----------------------------------------------------------------------
// <copyright file="WebLinkContract.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
namespace Netclaw.Actors.Protocol;

/// <summary>
/// The contract between a daemon and the standalone web chat server. The daemon opens the connection, and
/// the web server calls <see cref="IWebLinkDaemon"/> on it. The list of operations is closed on purpose:
/// an operation that is not here gives the web server no access to the daemon.
/// </summary>
public static class WebLinkContract
{
    /// <summary>Raise this for each change that an older peer would read wrongly. The peers refuse a difference.</summary>
    public const int Version = 1;

    public const string HubPath = "/daemon/hub";

    /// <summary>A POST of <see cref="WebLinkEnrollRequest"/> exchanges a one-time code for a token.</summary>
    public const string EnrollPath = "/daemon/enroll";
}

/// <summary>Operations that the web server can call on a daemon.</summary>
public interface IWebLinkDaemon
{
    Task<IReadOnlyList<WebLinkSession>> ListSessions(int limit);

    /// <summary>Attaches a chat to a session, or creates a session when <paramref name="sessionId"/> is null.</summary>
    Task<WebLinkOpenResult> OpenChat(string chatId, string? sessionId);

    Task<WebLinkResult> SendMessage(string chatId, string text);

    Task<WebLinkResult> Respond(string chatId, string callId, string optionKey);

    Task CloseChat(string chatId);
}

/// <summary>Operations that a daemon can call on the web server.</summary>
public interface IWebLinkServer
{
    /// <summary>The first call on each connection. The daemon serves no chat before the server accepts it.</summary>
    Task<WebLinkResult> Hello(WebLinkHello hello);

    Task Output(string chatId, SessionOutputDto output);
}

public sealed record WebLinkEnrollRequest(string? Code, string? Name);

/// <summary>Exactly one of the two values is present.</summary>
public sealed record WebLinkEnrollResponse(string? Token, string? Refusal);

public sealed record WebLinkHello(int ContractVersion, string DaemonVersion);

public sealed record WebLinkSession(string SessionId, string Title, long LastActivityMs);

/// <summary>Exactly one of the two values is present.</summary>
public sealed record WebLinkOpenResult(string? SessionId, string? Refusal);

/// <summary>Wire values of <see cref="WebLinkResult.Status"/>.</summary>
public static class WebLinkStatuses
{
    public const string Accepted = "accepted";

    /// <summary>The peer did not act. The caller can try again.</summary>
    public const string Refused = "refused";

    /// <summary>The peer cannot prove the result. The caller must not repeat the call by itself.</summary>
    public const string Unconfirmed = "unconfirmed";
}

public sealed record WebLinkResult(string Status, string? Reason)
{
    public static WebLinkResult Accepted { get; } = new(WebLinkStatuses.Accepted, null);

    public static WebLinkResult Refused(string reason) => new(WebLinkStatuses.Refused, reason);

    public static WebLinkResult Unconfirmed(string reason) => new(WebLinkStatuses.Unconfirmed, reason);
}
