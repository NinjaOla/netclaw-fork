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

    /// <summary>Reads the open settings. The daemon refuses the call unless its configuration permits it.</summary>
    Task<WebLinkConfiguration> GetConfiguration();

    /// <summary>Saves all changes or none. <paramref name="revision"/> comes from <see cref="GetConfiguration"/>.</summary>
    Task<WebLinkResult> SaveConfiguration(string revision, IReadOnlyList<WebLinkSettingChange> changes);

    /// <summary>Reads the prompt files of the agent. The same permission as <see cref="GetConfiguration"/> applies.</summary>
    Task<WebLinkPromptFiles> GetPromptFiles();

    /// <summary>Replaces the text of one prompt file. The name and the revision come from <see cref="GetPromptFiles"/>.</summary>
    Task<WebLinkResult> SavePromptFile(string name, string revision, string text);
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

/// <param name="ContractVersion">The value of <see cref="WebLinkContract.Version"/> in the daemon.</param>
/// <param name="DaemonVersion">The release of the daemon.</param>
/// <param name="AllowsConfiguration">
/// Selects what the page shows. The daemon checks its own setting on each call. An older daemon does not send
/// the value, which reads as false.
/// </param>
public sealed record WebLinkHello(int ContractVersion, string DaemonVersion, bool AllowsConfiguration);

/// <summary>Either <paramref name="Refusal"/> is present, or the other values are.</summary>
/// <param name="Revision">Identifies the content of the file. A save with an older revision is refused.</param>
/// <param name="Schema">The open part of the JSON schema, without references.</param>
/// <param name="Values">The open values that the file holds, as a JSON object.</param>
/// <param name="Overridden">
/// The colon paths that an environment variable or secrets.json supplies. A file value would have no effect.
/// </param>
/// <param name="StoredSecrets">
/// The colon paths of the secrets that have a value. The daemon never sends the value. Null from an older daemon.
/// </param>
/// <param name="Refusal">The reason for a refused call.</param>
public sealed record WebLinkConfiguration(
    string? Revision, string? Schema, string? Values, IReadOnlyList<string> Overridden,
    IReadOnlyList<string>? StoredSecrets, string? Refusal);

/// <summary>One changed setting.</summary>
/// <param name="Path">The key of each level. It is a list, because a key such as a model name can contain a dot.</param>
/// <param name="Json">The new value as JSON. Null removes the key, so the default applies.</param>
public sealed record WebLinkSettingChange(IReadOnlyList<string> Path, string? Json);

/// <summary>The daemon selects the files and describes them, so the page names none.</summary>
/// <param name="Files">The prompt files. Empty when the call is refused.</param>
/// <param name="Refusal">The reason for a refused call.</param>
public sealed record WebLinkPromptFiles(IReadOnlyList<WebLinkPromptFile> Files, string? Refusal);

/// <param name="Name">The file name, for example <c>SOUL.md</c>.</param>
/// <param name="Description">What the agent uses the file for.</param>
/// <param name="Revision">Identifies the content. A save with an older revision is refused.</param>
/// <param name="Text">The content. Empty when the file does not exist.</param>
public sealed record WebLinkPromptFile(string Name, string Description, string Revision, string Text);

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
