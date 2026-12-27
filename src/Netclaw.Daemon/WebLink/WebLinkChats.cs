// -----------------------------------------------------------------------
// <copyright file="WebLinkChats.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.AI;
using Netclaw.Actors.Channels;
using Netclaw.Actors.Protocol;
using Netclaw.Configuration;
using Netclaw.Daemon.Gateway;
using static Netclaw.Actors.Sessions.SessionProtocol;

namespace Netclaw.Daemon.WebLink;

/// <summary>
/// The chats of one link connection. Each chat is an in-process client of <see cref="SessionRegistry"/>, so it
/// passes the same admission as a terminal chat. A lost connection ends all its chats.
/// </summary>
internal sealed class WebLinkChats(
    SessionRegistry registry,
    SessionClientDirectory directory,
    SessionCatalogService catalog,
    WebLinkSettings settings,
    WebLinkPrompts prompts,
    WebLinkAttachments attachments,
    NamedWebLink link,
    Func<string, SessionOutputDto, Task> sendOutput,
    Func<string, string, CancellationToken, IAsyncEnumerable<byte[]>> readAttachment,
    ILogger logger) : IWebLinkDaemon, IAsyncDisposable
{
    private const string UnconfirmedPrefix = "Message admission is unconfirmed";
    private const string PersistencePrefix = "session-";
    private const int PageSize = 100;
    private const int MaxPages = 5;

    private readonly ClaimsPrincipal _principal = WebLinkPolicy.CreatePrincipal(link.Name);
    private readonly string _approvalsOffNotice =
        $"This daemon does not accept approvals from this web chat. Set {link.Setting(nameof(WebLinkConfig.AllowApprovals))} to true to permit them.";

    private readonly ConcurrentDictionary<string, Chat> _chats = new(StringComparer.Ordinal);
    private volatile bool _closed;

    public Task<IReadOnlyList<WebLinkSession>> ListSessions(int limit)
    {
        var rows = new List<WebLinkSession>();
        limit = Math.Clamp(limit, 1, PageSize);
        // The catalog mixes every channel, so a busy Slack workspace can fill the first page.
        for (var page = 0; page < MaxPages && rows.Count < limit; page++)
        {
            var entries = catalog.ListRecent(PageSize, page * PageSize);
            rows.AddRange(entries.Where(entry => WebLinkPolicy.MayOpen(link, ToSessionId(entry), entry.Channel)).Select(ToSession));
            if (entries.Count < PageSize)
                break;
        }

        return Task.FromResult<IReadOnlyList<WebLinkSession>>(rows.Take(limit).ToList());
    }

    public async Task<WebLinkOpenResult> OpenChat(string chatId, string? sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
            sessionId = WebLinkPolicy.NewSessionId(link.Name);
        else if (!WebLinkPolicy.MayOpen(link, sessionId, catalog.FindChannel(PersistencePrefix + sessionId)))
            return new WebLinkOpenResult(null, $"This web chat cannot open that session. To permit all local chats, set {link.Setting(nameof(WebLinkConfig.AllowLocalChats))} to true.");

        var chat = new Chat(this, chatId);
        if (_closed || !_chats.TryAdd(chatId, chat))
            return new WebLinkOpenResult(null, "This chat is already open, or the link closed.");

        directory.Register(chat.ConnectionId, chat);
        try
        {
            var ensured = await registry.EnsureSessionAsync(
                chat.ConnectionId, sessionId, ChannelType.Tui.ToWireValue(), _principal);
            chat.SessionId = ensured.SessionId;
        }
        catch (HubException ex)
        {
            await EndAsync(chatId);
            return new WebLinkOpenResult(null, ex.Message);
        }
        catch
        {
            await EndAsync(chatId);
            throw;
        }

        // The chat can close, or the link can drop, while the registry attaches the session.
        if (!_closed && _chats.ContainsKey(chatId))
            return new WebLinkOpenResult(chat.SessionId, null);

        await DetachAsync(chat);
        return new WebLinkOpenResult(null, "The chat closed before it was ready.");
    }

    public async Task<WebLinkResult> SendMessage(string chatId, string text)
    {
        if (!TryGetOpen(chatId, out var chat, out var sessionId))
            return WebLinkResult.Refused("This chat is not open.");

        return await AdmitAsync(chat, sessionId, [new TextContent(text)]);
    }

    public async Task<WebLinkResult> SendFiles(string chatId, string text, IReadOnlyList<WebLinkAttachment> files)
    {
        if (WebLinkPolicy.RefuseAttachments(link) is { } refusal)
            return WebLinkResult.Refused(refusal);
        if (!TryGetOpen(chatId, out var chat, out var sessionId))
            return WebLinkResult.Refused("This chat is not open.");

        var received = await attachments.ReceiveAsync(
            sessionId, files, (id, cancellationToken) => readAttachment(chatId, id, cancellationToken));
        if (received.Refusal is { } reason)
            return WebLinkResult.Refused(reason);

        var result = await AdmitAsync(
            chat, sessionId, string.IsNullOrWhiteSpace(text) ? received.Contents : [new TextContent(text), .. received.Contents]);
        // The page sends the files again with the next attempt. An unconfirmed message can be in the session already.
        if (result.Status == WebLinkStatuses.Refused)
            attachments.Discard(received);
        return result;
    }

    public async Task<WebLinkFileChunk> ReadFile(string chatId, string path, long offset)
        => TryGetOpen(chatId, out var chat, out var sessionId)
            ? await attachments.ReadAsync(link, sessionId, chat.SentFiles, path, offset)
            : new WebLinkFileChunk(null, 0, "This chat is not open.");

    private async Task<WebLinkResult> AdmitAsync(Chat chat, string sessionId, IReadOnlyList<AIContent> contents)
    {
        try
        {
            await registry.SendMessageAsync(chat.ConnectionId, sessionId, contents, _principal);
            return WebLinkResult.Accepted;
        }
        catch (HubException ex)
        {
            // The registry throws before dispatch or after an explicit rejection, with one exception:
            // an acknowledgement that did not arrive.
            return ex.Message.StartsWith(UnconfirmedPrefix, StringComparison.Ordinal)
                ? WebLinkResult.Unconfirmed(ex.Message)
                : WebLinkResult.Refused(ex.Message);
        }
    }

    public async Task<WebLinkResult> Respond(string chatId, string callId, string optionKey)
    {
        // Security gate: the page hides the options, but only this check stops a web server that sends an answer.
        if (!link.Config.AllowApprovals)
            return WebLinkResult.Refused(_approvalsOffNotice);
        if (!TryGetOpen(chatId, out var chat, out var sessionId))
            return WebLinkResult.Refused("This chat is not open.");

        try
        {
            await registry.RespondToInteractionAsync(chat.ConnectionId, sessionId, callId, optionKey, _principal);
            return WebLinkResult.Accepted;
        }
        catch (HubException ex)
        {
            return WebLinkResult.Refused(ex.Message);
        }
    }

    public Task CloseChat(string chatId) => EndAsync(chatId);

    public Task<WebLinkConfiguration> GetConfiguration() => Task.FromResult(settings.Read(link));

    public Task<WebLinkResult> SaveConfiguration(string revision, IReadOnlyList<WebLinkSettingChange> changes)
        => Task.FromResult(settings.Save(link, revision, changes));

    public Task<WebLinkPromptFiles> GetPromptFiles() => Task.FromResult(prompts.Read(link));

    public Task<WebLinkResult> SavePromptFile(string name, string revision, string text)
        => Task.FromResult(prompts.Save(link, name, revision, text));

    public async ValueTask DisposeAsync()
    {
        _closed = true;
        foreach (var chatId in _chats.Keys)
            await EndAsync(chatId);
    }

    private Task EndAsync(string chatId)
        => _chats.TryRemove(chatId, out var chat) ? DetachAsync(chat) : Task.CompletedTask;

    private Task DetachAsync(Chat chat)
    {
        directory.Unregister(chat.ConnectionId);
        return registry.OnDisconnectedAsync(chat.ConnectionId);
    }

    private bool TryGetOpen(
        string chatId,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Chat? chat,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? sessionId)
    {
        sessionId = _chats.TryGetValue(chatId, out chat) ? chat.SessionId : null;
        return chat is not null && sessionId is not null;
    }

    private async Task DeliverAsync(Chat chat, SessionOutputDto output)
    {
        if (output is { Type: SessionOutputTypes.File, FilePath: { } path })
            chat.RecordFile(path);
        if (output.Type != SessionOutputTypes.ToolInteraction)
        {
            await sendOutput(chat.Id, output);
            return;
        }

        var action = WebLinkPolicy.DecidePrompt(link, output.RequesterSenderId);
        if (action == WebLinkPromptAction.Offer)
        {
            await sendOutput(chat.Id, output);
            return;
        }

        // Deny first. A page that cannot be reached must not keep the call open.
        if (action == WebLinkPromptAction.Deny && output.CallId is { } callId)
        {
            logger.LogInformation("Denied tool call {CallId} of the web chat link {Link}, because its AllowApprovals is false.", callId, link.Name);
            await registry.RespondToInteractionAsync(
                chat.ConnectionId, output.SessionId, callId, ApprovalOptionKeys.Deny, _principal);
        }

        await sendOutput(chat.Id, output with { InteractionOptions = [], InteractionNotes = _approvalsOffNotice });
    }

    private static string ToSessionId(SessionCatalogEntry entry)
        => entry.PersistenceId.StartsWith(PersistencePrefix, StringComparison.Ordinal)
            ? entry.PersistenceId[PersistencePrefix.Length..]
            : entry.PersistenceId;

    private static WebLinkSession ToSession(SessionCatalogEntry entry) => new(
        ToSessionId(entry),
        string.IsNullOrWhiteSpace(entry.Title) ? "Untitled chat" : entry.Title,
        entry.LastActivity);

    private sealed class Chat(WebLinkChats owner, string id) : ISessionHubClient
    {
        public string Id => id;

        // The daemon makes this ID. A chat ID from the web server could equal the connection ID of another client.
        public string ConnectionId { get; } = $"web-{Guid.NewGuid():N}";

        public string? SessionId { get; set; }

        private readonly ConcurrentDictionary<string, byte> _sentFiles = new(StringComparer.Ordinal);

        /// <summary>The paths of the files that the agent attached. The page can read only these.</summary>
        public IReadOnlyCollection<string> SentFiles => [.. _sentFiles.Keys];

        public void RecordFile(string path) => _sentFiles.TryAdd(path, 0);

        public Task ReceiveOutput(SessionOutputDto output) => owner.DeliverAsync(this, output);
    }
}
