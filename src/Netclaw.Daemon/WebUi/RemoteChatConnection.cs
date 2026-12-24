// -----------------------------------------------------------------------
// <copyright file="RemoteChatConnection.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http.Connections.Client;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Netclaw.Actors.Channels;
using Netclaw.Actors.Protocol;
using Netclaw.Configuration;
using Netclaw.Daemon.Gateway;

namespace Netclaw.Daemon.WebUi;

/// <summary>
/// Attaches a page to another daemon through its session hub, the same contract that the CLI uses.
/// The device token stays in this process.
/// </summary>
internal sealed class RemoteChatConnection : IChatConnection
{
    private readonly HubConnection _connection;
    private readonly IDisposable _output;
    private string? _sessionId;
    private volatile bool _disposed;

    public RemoteChatConnection(
        Uri baseUrl,
        SensitiveString? deviceToken,
        IChatConnectionObserver observer,
        Action<HttpConnectionOptions>? configureHttp)
    {
        _connection = new HubConnectionBuilder()
            .WithUrl(new Uri(baseUrl, "hub/session"), options =>
            {
                if (!deviceToken.IsNullOrEmpty())
                    options.AccessTokenProvider = () => Task.FromResult<string?>(deviceToken.Value);
                configureHttp?.Invoke(options);
            })
            .Build();
        _output = _connection.On<SessionOutputDto>(nameof(ISessionHubClient.ReceiveOutput), observer.OnOutputAsync);
        _connection.Closed += error => _disposed
            ? Task.CompletedTask
            : observer.OnDroppedAsync(error?.Message ?? "The daemon closed the connection.");
    }

    public async Task<string> OpenAsync(string? sessionId, CancellationToken cancellationToken)
    {
        await _connection.StartAsync(cancellationToken);
        var ensured = await _connection.InvokeAsync<SessionEnsureResultDto>(
            nameof(SessionHub.EnsureSession), sessionId, ChannelType.Tui.ToWireValue(), cancellationToken);
        if (ensured.TextAdmissionVersion != SessionEnsureResultDto.SupportedTextAdmissionVersion)
            throw new InvalidOperationException("The daemon does not confirm message admission. Update it to a compatible version.");
        return _sessionId = ensured.SessionId;
    }

    public async Task<ChatSendResult> SendAsync(string text, CancellationToken cancellationToken)
    {
        try
        {
            await _connection.InvokeAsync(nameof(SessionHub.SendMessage), RequireSession(), text, cancellationToken);
            return ChatSendResult.Admitted;
        }
        catch (HubException ex)
        {
            return ChatSendResult.FromRemoteMessage(ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // The connection failed after dispatch started, so the other daemon can have the text.
            return new ChatSendResult(ChatSendStatus.Unconfirmed, ex.Message);
        }
    }

    public Task RespondAsync(string callId, string selectedKey, CancellationToken cancellationToken)
        => _connection.InvokeAsync(
            nameof(SessionHub.RespondToInteraction), RequireSession(), callId, selectedKey, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        _output.Dispose();
        await _connection.DisposeAsync();
    }

    private string RequireSession()
        => _sessionId ?? throw new InvalidOperationException("The chat connection is not open.");

    internal static async Task<IReadOnlyList<SessionCatalogEntry>> ListSessionsAsync(
        HttpClient http, Uri baseUrl, SensitiveString? deviceToken, int limit, int offset, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get, new Uri(baseUrl, $"api/sessions?limit={limit}&offset={offset}"));
        if (!deviceToken.IsNullOrEmpty())
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", deviceToken.Value);
        using var response = await http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<SessionCatalogEntry>>(cancellationToken) ?? [];
    }
}
