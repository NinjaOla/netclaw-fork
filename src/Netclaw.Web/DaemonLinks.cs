// -----------------------------------------------------------------------
// <copyright file="DaemonLinks.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.SignalR;
using Netclaw.Actors.Protocol;
using Netclaw.Configuration;

namespace Netclaw.Web;

public enum DaemonState
{
    Offline,
    Online,

    /// <summary>The last connection used a contract version that this server does not know.</summary>
    Incompatible
}

/// <summary>A daemon row in the page.</summary>
/// <param name="Name">The name from the join.</param>
/// <param name="State">The state of its connection.</param>
/// <param name="Reason">Why the daemon is not usable.</param>
/// <param name="ConnectionId">Identifies the live connection. A daemon that restarts gets a new one.</param>
/// <param name="AllowsConfiguration">True when the daemon said that it gives its settings to the page.</param>
/// <param name="AllowsAttachments">True when the daemon said that it transfers files.</param>
public sealed record DaemonSummary(
    string Name, DaemonState State, string? Reason, string? ConnectionId, bool AllowsConfiguration, bool AllowsAttachments);

/// <summary>A session row in the page.</summary>
internal sealed record ChatSessionSummary(string SessionId, string Title, DateTimeOffset LastActivity);

/// <summary>
/// The endpoint of the daemon connections. The token check runs before it, so <see cref="Hub.Context"/> always
/// has the identity of a joined daemon.
/// </summary>
internal sealed class WebLinkHub(DaemonLinks links) : Hub<IWebLinkDaemon>, IWebLinkServer
{
    public Task<WebLinkResult> Hello(WebLinkHello hello) => Task.FromResult(links.Accept(Context, hello));

    public Task Output(string chatId, SessionOutputDto output)
    {
        links.Deliver(Context, chatId, output);
        return Task.CompletedTask;
    }

    public IAsyncEnumerable<byte[]> ReadAttachment(string chatId, string attachmentId, CancellationToken cancellationToken)
        => links.ReadAttachment(Context, chatId, attachmentId, cancellationToken);

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        links.Disconnected(Context);
        return base.OnDisconnectedAsync(exception);
    }
}

/// <summary>Owns the live daemon connections and their open chats. All its state is process-local.</summary>
internal sealed class DaemonLinks(
    DaemonStore store, IHubContext<WebLinkHub, IWebLinkDaemon> hub, ILogger<DaemonLinks> logger)
{
    /// <summary>The claim that holds the token hash, which identifies one join. A name can be used again.</summary>
    public const string DaemonClaim = "netclaw_web_daemon";

    private const int SessionRows = 50;
    private static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SettingsTimeout = TimeSpan.FromSeconds(30);

    private readonly Lock _lock = new();
    private readonly Dictionary<string, DaemonLink> _online = [];
    private readonly Dictionary<string, string> _refusals = [];

    /// <summary>A daemon came, went, joined, or was removed. A handler must not block.</summary>
    public event Action? Changed;

    public IReadOnlyList<DaemonSummary> List()
    {
        lock (_lock)
        {
            return store.Daemons.Select(daemon =>
                _online.TryGetValue(daemon.TokenHash, out var link)
                    ? new DaemonSummary(daemon.Name, DaemonState.Online, null, link.ConnectionId, link.AllowsConfiguration, link.AllowsAttachments)
                : _refusals.TryGetValue(daemon.TokenHash, out var reason)
                    ? new DaemonSummary(daemon.Name, DaemonState.Incompatible, reason, null, false, false)
                : new DaemonSummary(daemon.Name, DaemonState.Offline, null, null, false, false)).ToList();
        }
    }

    public IChatConnection Connect(string name, IChatConnectionObserver observer)
        => new LinkedChatConnection(Require(name), observer, logger);

    public async Task<IReadOnlyList<ChatSessionSummary>> ListSessionsAsync(string name, CancellationToken cancellationToken)
    {
        var link = Require(name);
        try
        {
            var sessions = await link.Client.ListSessions(SessionRows).WaitAsync(ListTimeout, cancellationToken);
            return sessions.Select(session => new ChatSessionSummary(
                session.SessionId, session.Title, DateTimeOffset.FromUnixTimeMilliseconds(session.LastActivityMs))).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            throw new ChatConnectionException($"Daemon '{name}' did not list its chats. {ex.Message}", ex);
        }
    }

    /// <summary>Reads the open settings of a daemon. Throws <see cref="ChatConnectionException"/> with the reason of a refusal.</summary>
    public async Task<SettingsDraft> GetSettingsAsync(string name, CancellationToken cancellationToken)
    {
        var configuration = await ReadAsync(name, "settings", daemon => daemon.GetConfiguration(), cancellationToken);
        return configuration.Refusal is null
            ? new SettingsDraft(configuration)
            : throw new ChatConnectionException(configuration.Refusal);
    }

    /// <summary>Saves the changes. Throws <see cref="ChatConnectionException"/> when the daemon did not confirm them.</summary>
    public Task SaveSettingsAsync(
        string name, string revision, IReadOnlyList<WebLinkSettingChange> changes, CancellationToken cancellationToken)
        => SaveAsync(name, "settings", daemon => daemon.SaveConfiguration(revision, changes), cancellationToken);

    /// <summary>Reads the prompt files of a daemon. Throws <see cref="ChatConnectionException"/> with the reason of a refusal.</summary>
    public async Task<IReadOnlyList<WebLinkPromptFile>> GetPromptFilesAsync(string name, CancellationToken cancellationToken)
    {
        var prompts = await ReadAsync(name, "prompt files", daemon => daemon.GetPromptFiles(), cancellationToken);
        return prompts.Refusal is null ? prompts.Files : throw new ChatConnectionException(prompts.Refusal);
    }

    /// <summary>Saves one prompt file. Throws <see cref="ChatConnectionException"/> when the daemon did not confirm it.</summary>
    public Task SavePromptFileAsync(string name, WebLinkPromptFile file, string text, CancellationToken cancellationToken)
        => SaveAsync(name, file.Name, daemon => daemon.SavePromptFile(file.Name, file.Revision, text), cancellationToken);

    private async Task<T> ReadAsync<T>(
        string name, string subject, Func<IWebLinkDaemon, Task<T>> read, CancellationToken cancellationToken)
    {
        var link = Require(name);
        try
        {
            return await read(link.Client).WaitAsync(SettingsTimeout, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            throw new ChatConnectionException($"Daemon '{name}' did not send its {subject}. {ex.Message}", ex);
        }
    }

    private async Task SaveAsync(
        string name, string subject, Func<IWebLinkDaemon, Task<WebLinkResult>> save, CancellationToken cancellationToken)
    {
        var link = Require(name);
        WebLinkResult result;
        try
        {
            result = await save(link.Client).WaitAsync(SettingsTimeout, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            throw new ChatConnectionException(
                $"Daemon '{name}' did not confirm the save of {subject}. Load again to see the result. {ex.Message}", ex);
        }

        if (result.Status != WebLinkStatuses.Accepted)
            throw new ChatConnectionException(result.Reason ?? "The daemon refused the save.");
        logger.LogInformation("The page saved {Subject} of daemon {Name}.", subject, name);
    }

    /// <summary>Tells the pages about a daemon that joined.</summary>
    public void NotifyJoined() => Changed?.Invoke();

    /// <summary>Deletes the token first, so the daemon cannot connect again, and then closes its connection.</summary>
    public void Remove(string name)
    {
        if (store.FindByName(name) is not { } daemon || !store.Remove(daemon))
            return;

        DaemonLink? link;
        lock (_lock)
        {
            _online.Remove(daemon.TokenHash, out link);
            _refusals.Remove(daemon.TokenHash);
        }

        logger.LogInformation("Daemon {Name} was removed.", daemon.Name);
        link?.End("The daemon was removed.");
        Changed?.Invoke();
    }

    public WebLinkResult Accept(HubCallerContext context, WebLinkHello hello)
    {
        var id = DaemonId(context);
        if (hello.ContractVersion != WebLinkContract.Version)
        {
            var reason = hello.ContractVersion < WebLinkContract.Version
                ? $"The daemon needs an update. It uses link version {hello.ContractVersion}, and the web server uses version {WebLinkContract.Version}."
                : $"The web server needs an update. It uses link version {WebLinkContract.Version}, and the daemon uses version {hello.ContractVersion}.";
            lock (_lock)
                _refusals[id] = reason;
            Changed?.Invoke();
            return WebLinkResult.Refused(reason);
        }

        DaemonLink? previous;
        EnrolledDaemon? daemon;
        lock (_lock)
        {
            // Remove deletes the entry before it takes this lock. This check therefore stops a removed daemon that
            // passed the token check a moment ago.
            daemon = store.Daemons.FirstOrDefault(entry => entry.TokenHash == id);
            if (daemon is null)
                return WebLinkResult.Refused("The daemon was removed.");
            _online.TryGetValue(id, out previous);
            _online[id] = new DaemonLink(context, hub.Clients.Client(context.ConnectionId), hello);
            _refusals.Remove(id);
        }

        if (previous is not null)
        {
            logger.LogWarning("Daemon {Name} connected again with the same token. The earlier connection is closed.", daemon.Name);
            previous.End("Another connection with the token of this daemon replaced it.");
        }

        logger.LogInformation("Daemon {Name} {Version} is online.", daemon.Name, hello.DaemonVersion);
        Changed?.Invoke();
        return WebLinkResult.Accepted;
    }

    public void Deliver(HubCallerContext context, string chatId, SessionOutputDto output)
    {
        if (Current(context)?.Chats.TryGetValue(chatId, out var chat) == true)
            chat.Deliver(output);
    }

    /// <summary>A daemon reaches only the files of its own chats.</summary>
    public IAsyncEnumerable<byte[]> ReadAttachment(
        HubCallerContext context, string chatId, string attachmentId, CancellationToken cancellationToken)
        => Current(context)?.Chats.TryGetValue(chatId, out var chat) == true
            ? chat.ReadAttachmentAsync(attachmentId, cancellationToken)
            : throw new HubException("This chat is not open.");

    public void Disconnected(HubCallerContext context)
    {
        DaemonLink? link;
        lock (_lock)
        {
            // A replaced or removed connection also ends here, and must not touch the new one.
            link = Current(context);
            if (link is null)
                return;
            _online.Remove(DaemonId(context));
        }

        link.End("The daemon disconnected.");
        Changed?.Invoke();
    }

    private DaemonLink? Current(HubCallerContext context)
    {
        lock (_lock)
        {
            return _online.TryGetValue(DaemonId(context), out var link) && link.ConnectionId == context.ConnectionId
                ? link
                : null;
        }
    }

    private DaemonLink Require(string name)
    {
        lock (_lock)
        {
            return store.FindByName(name) is { } daemon && _online.TryGetValue(daemon.TokenHash, out var link)
                ? link
                : throw new ChatConnectionException($"Daemon '{name}' is offline.");
        }
    }

    private static string DaemonId(HubCallerContext context)
        => context.User?.FindFirst(DaemonClaim)?.Value
           ?? throw new InvalidOperationException("The daemon connection has no identity.");
}

/// <summary>One live connection of one daemon.</summary>
internal sealed class DaemonLink(HubCallerContext context, IWebLinkDaemon client, WebLinkHello hello)
{
    private volatile string? _endReason;

    public string ConnectionId => context.ConnectionId;

    public IWebLinkDaemon Client => client;

    public bool AllowsConfiguration => hello.AllowsConfiguration;

    public bool AllowsAttachments => hello.AllowsAttachments;

    public ConcurrentDictionary<string, LinkedChatConnection> Chats { get; } = new(StringComparer.Ordinal);

    /// <summary>Null while the connection is live.</summary>
    public string? EndReason => _endReason;

    public void End(string reason)
    {
        _endReason = reason;
        foreach (var chatId in Chats.Keys)
        {
            if (Chats.TryRemove(chatId, out var chat))
                chat.Drop(reason);
        }

        context.Abort();
    }
}

/// <summary>Attaches a page to one session of a daemon over its link.</summary>
internal sealed class LinkedChatConnection(DaemonLink link, IChatConnectionObserver observer, ILogger logger) : IChatConnection
{
    // The daemon has its own shorter limit for an admission. This one covers a daemon that does not answer at all.
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(5);

    private readonly string _chatId = Guid.NewGuid().ToString("N");

    // Only the files of a send that is open now. The daemon can read each one time.
    private readonly ConcurrentDictionary<string, OutgoingFile> _offered = new(StringComparer.Ordinal);

    public async Task<string> OpenAsync(string? sessionId, CancellationToken cancellationToken)
    {
        // The first output can arrive before the result, so the chat is known before the call.
        link.Chats[_chatId] = this;
        if (link.EndReason is { } ended)
        {
            link.Chats.TryRemove(_chatId, out _);
            throw new ChatConnectionException(ended);
        }

        WebLinkOpenResult result;
        try
        {
            result = await link.Client.OpenChat(_chatId, sessionId).WaitAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            throw new ChatConnectionException(link.EndReason ?? ex.Message, ex);
        }

        return result.SessionId ?? throw new ChatConnectionException(result.Refusal ?? "The daemon refused the chat.");
    }

    public async Task<ChatSendResult> SendAsync(
        string text, IReadOnlyList<OutgoingFile> files, CancellationToken cancellationToken)
    {
        // An ended link proves that this text did not leave. A failure after the call starts proves nothing.
        if (link.EndReason is { } ended)
            return new ChatSendResult(ChatSendStatus.Rejected, ended);

        var attachments = files.Select(file =>
            new WebLinkAttachment(Guid.NewGuid().ToString("N"), file.Name, file.MimeType, file.Size)).ToList();
        foreach (var (attachment, file) in attachments.Zip(files))
            _offered[attachment.Id] = file;
        try
        {
            // A daemon from before the attachments knows only SendMessage.
            var result = files.Count == 0
                ? await link.Client.SendMessage(_chatId, text).WaitAsync(CallTimeout, cancellationToken)
                : await link.Client.SendFiles(_chatId, text, attachments)
                    .WaitAsync(CallTimeout + (WebLinkContract.FileTimeout * files.Count), cancellationToken);
            return result.Status switch
            {
                WebLinkStatuses.Accepted => ChatSendResult.Admitted,
                WebLinkStatuses.Refused => new ChatSendResult(
                    ChatSendStatus.Rejected, StripPrefix(result.Reason ?? "The daemon gave no reason.")),
                _ => new ChatSendResult(ChatSendStatus.Unconfirmed, result.Reason)
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "A chat message has no confirmation.");
            return new ChatSendResult(ChatSendStatus.Unconfirmed, ex.Message);
        }
        finally
        {
            foreach (var attachment in attachments)
                _offered.TryRemove(attachment.Id, out _);
        }
    }

    public async IAsyncEnumerable<byte[]> ReadAttachmentAsync(
        string attachmentId, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (!_offered.TryRemove(attachmentId, out var file))
            throw new HubException("This file is not a part of an open message.");

        await using var stream = await file.OpenAsync(cancellationToken);
        var buffer = new byte[WebLinkContract.FileChunkBytes];
        while (await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken) is > 0 and var count)
            yield return buffer[..count];
    }

    public async Task<WebLinkFileChunk> ReadFileAsync(string path, long offset, CancellationToken cancellationToken)
    {
        WebLinkFileChunk chunk;
        try
        {
            chunk = await link.Client.ReadFile(_chatId, path, offset).WaitAsync(CallTimeout, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            throw new ChatConnectionException($"The daemon did not send the file. {link.EndReason ?? ex.Message}", ex);
        }

        return chunk.Data is null
            ? throw new ChatConnectionException(chunk.Refusal ?? "The daemon refused the file.")
            : chunk;
    }

    public async Task RespondAsync(string callId, string selectedKey, CancellationToken cancellationToken)
    {
        WebLinkResult result;
        try
        {
            result = await link.Client.Respond(_chatId, callId, selectedKey).WaitAsync(CallTimeout, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            throw new ChatConnectionException($"The daemon did not confirm the answer. {ex.Message}", ex);
        }

        if (result.Status != WebLinkStatuses.Accepted)
            throw new ChatConnectionException(result.Reason ?? "The daemon refused the answer.");
    }

    public async ValueTask DisposeAsync()
    {
        // Without an entry, no late output reaches the page. An ended link closed its chats on the daemon already.
        if (!link.Chats.TryRemove(_chatId, out _))
            return;
        try
        {
            await link.Client.CloseChat(_chatId).WaitAsync(CloseTimeout);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "The daemon did not confirm that the chat closed.");
        }
    }

    // Neither call waits for the page. A slow page must not hold the output of the other chats on the link. The
    // renderer runs its queue in order, so the output stays in order.
    public void Deliver(SessionOutputDto output) => _ = NotifyAsync(() => observer.OnOutputAsync(output));

    public void Drop(string reason) => _ = NotifyAsync(() => observer.OnDroppedAsync(reason));

    private async Task NotifyAsync(Func<Task> notify)
    {
        try
        {
            await notify();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The page did not handle an update of its chat.");
        }
    }

    private static string StripPrefix(string text)
        => text.StartsWith(SessionEnsureResultDto.TextRejectionPrefix, StringComparison.Ordinal)
            ? text[SessionEnsureResultDto.TextRejectionPrefix.Length..]
            : text;
}
