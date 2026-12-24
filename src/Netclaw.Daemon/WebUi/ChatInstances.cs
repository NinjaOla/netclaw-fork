// -----------------------------------------------------------------------
// <copyright file="ChatInstances.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Security.Claims;
using Netclaw.Actors.Channels;
using Netclaw.Configuration;
using Netclaw.Daemon.Gateway;

namespace Netclaw.Daemon.WebUi;

/// <summary>A session row in the page.</summary>
internal sealed record ChatSessionSummary(string SessionId, string Title, DateTimeOffset LastActivity);

/// <summary>
/// The daemons that the page can use: this one, and each entry of <c>WebUi.Instances</c>. The browser
/// selects by name only, so it cannot point this process at an address of its choice.
/// </summary>
internal sealed class ChatInstances(
    WebUiConfig config,
    SessionRegistry registry,
    SessionCatalogService catalog,
    SessionClientDirectory directory,
    IHttpClientFactory httpClientFactory)
{
    public const string HttpClientName = "WebUiInstances";
    private const int PageSize = 100;
    private const int MaxPages = 5;
    private const int MaxRows = 50;

    public IReadOnlyList<string> Names { get; } =
        [WebUiConfig.HomeInstanceName, .. config.Instances.Keys.Order(StringComparer.OrdinalIgnoreCase)];

    public bool Contains(string name) => Names.Contains(name, StringComparer.OrdinalIgnoreCase);

    public IChatConnection Connect(string name, ClaimsPrincipal principal, IChatConnectionObserver observer)
    {
        if (IsHome(name))
            return new LocalChatConnection(registry, directory, principal, observer);

        var instance = Require(name);
        return new RemoteChatConnection(BaseUrl(instance), instance.DeviceToken, observer, configureHttp: null);
    }

    public async Task<IReadOnlyList<ChatSessionSummary>> ListSessionsAsync(string name, CancellationToken cancellationToken)
    {
        var rows = new List<ChatSessionSummary>();
        // The catalog mixes every channel, so a busy Slack workspace can fill the first page.
        for (var page = 0; page < MaxPages && rows.Count < MaxRows; page++)
        {
            var entries = await ListPageAsync(name, page * PageSize, cancellationToken);
            rows.AddRange(entries.Where(IsLocalChat).Select(ToSummary));
            if (entries.Count < PageSize)
                break;
        }

        return rows.Take(MaxRows).ToList();
    }

    private async Task<IReadOnlyList<SessionCatalogEntry>> ListPageAsync(string name, int offset, CancellationToken cancellationToken)
    {
        if (IsHome(name))
            return catalog.ListRecent(PageSize, offset);

        var instance = Require(name);
        using var http = httpClientFactory.CreateClient(HttpClientName);
        return await RemoteChatConnection.ListSessionsAsync(
            http, BaseUrl(instance), instance.DeviceToken, PageSize, offset, cancellationToken);
    }

    // Turns in the page carry Personal audience, so it lists local chat sessions and never a shared channel.
    internal static bool IsLocalChat(SessionCatalogEntry entry)
        => ChannelTypeExtensions.TryFromWireValue(entry.Channel, out var channel)
           && channel is ChannelType.Tui or ChannelType.SignalR;

    private static ChatSessionSummary ToSummary(SessionCatalogEntry entry)
    {
        const string persistencePrefix = "session-";
        var id = entry.PersistenceId.StartsWith(persistencePrefix, StringComparison.Ordinal)
            ? entry.PersistenceId[persistencePrefix.Length..]
            : entry.PersistenceId;
        return new ChatSessionSummary(
            id,
            string.IsNullOrWhiteSpace(entry.Title) ? "Untitled chat" : entry.Title,
            DateTimeOffset.FromUnixTimeMilliseconds(entry.LastActivity));
    }

    private static bool IsHome(string name)
        => string.Equals(name, WebUiConfig.HomeInstanceName, StringComparison.OrdinalIgnoreCase);

    private WebUiInstanceConfig Require(string name)
        => config.Instances.TryGetValue(name, out var instance)
            ? instance
            : throw new InvalidOperationException($"No daemon has the name '{name}'.");

    private static Uri BaseUrl(WebUiInstanceConfig instance)
        => new(instance.Url ?? throw new InvalidOperationException("The daemon URL is missing."));
}
