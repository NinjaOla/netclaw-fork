// -----------------------------------------------------------------------
// <copyright file="WebLinkClient.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Net;
using Microsoft.AspNetCore.SignalR.Client;
using Netclaw.Actors.Protocol;
using Netclaw.Configuration;
using Netclaw.Daemon.Gateway;

namespace Netclaw.Daemon.WebLink;

internal enum WebLinkState
{
    Connecting,
    Online,

    /// <summary>The connection failed or dropped. The client tries again.</summary>
    Offline,

    /// <summary>The web server refused the token. Only a new join can repair this, so the client stops.</summary>
    Refused
}

internal sealed record WebLinkStatus(WebLinkState State, string? Reason);

/// <summary>
/// Runs one <see cref="WebLinkClient"/> for each enabled link. The clients share only the session services and the
/// owners of the settings and the prompt files, so a link that is down or refused does not affect the others.
/// </summary>
internal sealed class WebLinkClients(
    WebChannelConfig config,
    SessionRegistry registry,
    SessionClientDirectory directory,
    SessionCatalogService catalog,
    WebLinkSettings settings,
    WebLinkPrompts prompts,
    WebLinkAttachments attachments,
    TimeProvider timeProvider,
    ILogger<WebLinkClient> logger) : BackgroundService
{
    public IReadOnlyList<WebLinkClient> Links { get; } = config.EnabledLinks()
        .Select(link => new WebLinkClient(link, registry, directory, catalog, settings, prompts, attachments, timeProvider, logger))
        .ToList();

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
        => Task.WhenAll(Links.Select(link => link.RunAsync(stoppingToken)));
}

/// <summary>
/// Keeps one outbound connection to a web chat server. The daemon needs no open port, because the server
/// sends its calls over this connection.
/// </summary>
internal sealed class WebLinkClient(
    NamedWebLink link,
    SessionRegistry registry,
    SessionClientDirectory directory,
    SessionCatalogService catalog,
    WebLinkSettings settings,
    WebLinkPrompts prompts,
    WebLinkAttachments attachments,
    TimeProvider timeProvider,
    ILogger logger)
{
    private volatile WebLinkStatus _status = new(WebLinkState.Connecting, null);

    public string Name => link.Name;

    public WebLinkStatus Status => _status;

    /// <summary>Ends when the daemon stops, or when the web server refuses the token.</summary>
    public async Task RunAsync(CancellationToken stoppingToken)
    {
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            _status = new WebLinkStatus(WebLinkState.Connecting, _status.Reason);
            var attempt = new Attempt();
            try
            {
                await RunConnectionAsync(attempt, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
            {
                const string reason = "The web server refused the token of this daemon. Run `netclaw web join`.";
                _status = new WebLinkStatus(WebLinkState.Refused, reason);
                logger.LogError("Web chat link {Link} stopped: {Reason}", link.Name, reason);
                return;
            }
            catch (Exception ex)
            {
                attempt.Failure ??= ex.Message;
            }

            failures = attempt.WasOnline ? 1 : failures + 1;
            var delay = WebLinkBackoff.Next(failures, Random.Shared.NextDouble());
            _status = new WebLinkStatus(WebLinkState.Offline, attempt.Failure);
            logger.LogWarning(
                "Web chat link {Link} to {Url} is down: {Reason}. The next attempt starts in {Delay}.", link.Name, link.Config.Url, attempt.Failure, delay);
            try
            {
                await Task.Delay(delay, timeProvider, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task RunConnectionAsync(Attempt attempt, CancellationToken cancellationToken)
    {
        await using var connection = Build(attempt);
        // The connection closes its chats before it is disposed, so no session keeps a client that is gone.
        await using var chats = new WebLinkChats(
            registry, directory, catalog, settings, prompts, attachments, link,
            (chatId, output) => connection.SendAsync(nameof(IWebLinkServer.Output), chatId, output, cancellationToken),
            (chatId, attachmentId, token) => connection.StreamAsync<byte[]>(nameof(IWebLinkServer.ReadAttachment), chatId, attachmentId, token),
            logger);
        Register(connection, chats);

        var closed = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.Closed += error =>
        {
            closed.TrySetResult(error);
            return Task.CompletedTask;
        };

        await connection.StartAsync(cancellationToken);
        var accepted = await connection.InvokeAsync<WebLinkResult>(
            nameof(IWebLinkServer.Hello),
            new WebLinkHello(WebLinkContract.Version, BuildInfo.Version, link.Config.AllowConfiguration, link.Config.AllowAttachments),
            cancellationToken);
        if (accepted.Status != WebLinkStatuses.Accepted)
        {
            attempt.Failure = accepted.Reason ?? "The web server refused this daemon.";
            return;
        }

        attempt.WasOnline = true;
        _status = new WebLinkStatus(WebLinkState.Online, null);
        logger.LogInformation("Web chat link {Link} to {Url} is online.", link.Name, link.Config.Url);
        var error = await closed.Task.WaitAsync(cancellationToken);
        attempt.Failure = error?.Message ?? "The web server closed the connection.";
    }

    // SignalR runs handlers that return a result without waiting for the previous one, so a slow admission in one
    // chat does not hold the others.
    private static void Register(HubConnection connection, IWebLinkDaemon chats)
    {
        connection.On<int, IReadOnlyList<WebLinkSession>>(nameof(IWebLinkDaemon.ListSessions), chats.ListSessions);
        connection.On<string, string?, WebLinkOpenResult>(nameof(IWebLinkDaemon.OpenChat), chats.OpenChat);
        connection.On<string, string, WebLinkResult>(nameof(IWebLinkDaemon.SendMessage), chats.SendMessage);
        connection.On<string, string, IReadOnlyList<WebLinkAttachment>, WebLinkResult>(
            nameof(IWebLinkDaemon.SendFiles), chats.SendFiles);
        connection.On<string, string, long, WebLinkFileChunk>(nameof(IWebLinkDaemon.ReadFile), chats.ReadFile);
        connection.On<string, string, string, WebLinkResult>(nameof(IWebLinkDaemon.Respond), chats.Respond);
        connection.On<string>(nameof(IWebLinkDaemon.CloseChat), chats.CloseChat);
        connection.On<WebLinkConfiguration>(nameof(IWebLinkDaemon.GetConfiguration), chats.GetConfiguration);
        connection.On<string, IReadOnlyList<WebLinkSettingChange>, WebLinkResult>(
            nameof(IWebLinkDaemon.SaveConfiguration), chats.SaveConfiguration);
        connection.On<WebLinkPromptFiles>(nameof(IWebLinkDaemon.GetPromptFiles), chats.GetPromptFiles);
        connection.On<string, string, string, WebLinkResult>(nameof(IWebLinkDaemon.SavePromptFile), chats.SavePromptFile);
    }

    private HubConnection Build(Attempt attempt)
    {
        var url = new Uri(new Uri(link.Config.Url!), WebLinkContract.HubPath);
        var pin = WebLinkTls.Pin(link.Config.CertificateFingerprint!, reason =>
            attempt.Failure = $"{reason} If the web server has a new certificate, run `netclaw web join`.");
        return new HubConnectionBuilder()
            .WithUrl(url, options =>
            {
                options.AccessTokenProvider = () => Task.FromResult<string?>(link.Config.Token!.Value);
                options.HttpMessageHandlerFactory = _ => WebLinkTls.CreateHandler(pin);
                options.WebSocketConfiguration = socket =>
                {
                    socket.Proxy = null;
                    socket.RemoteCertificateValidationCallback = pin;
                };
            })
            .Build();
    }

    private sealed class Attempt
    {
        public bool WasOnline { get; set; }

        /// <summary>The certificate check sets this first, because its reason says more than the TLS exception.</summary>
        public string? Failure { get; set; }
    }
}

internal static class WebLinkBackoff
{
    private static readonly TimeSpan Maximum = TimeSpan.FromSeconds(60);

    /// <summary>Doubles from one second. The jitter of up to 20 percent keeps several daemons apart after a server restart.</summary>
    /// <param name="failures">The number of failures in sequence, from 1.</param>
    /// <param name="jitter">A value from 0 to 1.</param>
    public static TimeSpan Next(int failures, double jitter)
    {
        var seconds = Math.Min(Maximum.TotalSeconds, Math.Pow(2, Math.Min(failures - 1, 6)));
        return TimeSpan.FromSeconds(seconds * (1 - (0.2 * jitter)));
    }
}
