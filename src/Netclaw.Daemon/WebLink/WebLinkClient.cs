// -----------------------------------------------------------------------
// <copyright file="WebLinkClient.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.SignalR.Client;
using Netclaw.Actors.Protocol;
using Netclaw.Configuration;
using Netclaw.Daemon.Gateway;

namespace Netclaw.Daemon.WebLink;

internal enum WebLinkState
{
    Disabled,
    Connecting,
    Online,

    /// <summary>The connection failed or dropped. The client tries again.</summary>
    Offline,

    /// <summary>The web server refused the token. Only a new join can repair this, so the client stops.</summary>
    Refused
}

internal sealed record WebLinkStatus(WebLinkState State, string? Reason);

/// <summary>
/// Keeps one outbound connection to the web chat server. The daemon needs no open port, because the server
/// sends its calls over this connection.
/// </summary>
internal sealed class WebLinkClient(
    WebChannelConfig config,
    SessionRegistry registry,
    SessionClientDirectory directory,
    SessionCatalogService catalog,
    TimeProvider timeProvider,
    ILogger<WebLinkClient> logger) : BackgroundService
{
    private volatile WebLinkStatus _status = new(config.Enabled ? WebLinkState.Connecting : WebLinkState.Disabled, null);

    public WebLinkStatus Status => _status;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.Enabled)
            return;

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
                const string reason = "The web server refused the token of this daemon. Join the web server again.";
                _status = new WebLinkStatus(WebLinkState.Refused, reason);
                logger.LogError("Web chat link stopped: {Reason}", reason);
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
                "Web chat link to {Url} is down: {Reason}. The next attempt starts in {Delay}.", config.Url, attempt.Failure, delay);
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
            registry, directory, catalog, config,
            (chatId, output) => connection.SendAsync(nameof(IWebLinkServer.Output), chatId, output, cancellationToken),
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
            new WebLinkHello(WebLinkContract.Version, BuildInfo.Version),
            cancellationToken);
        if (accepted.Status != WebLinkStatuses.Accepted)
        {
            attempt.Failure = accepted.Reason ?? "The web server refused this daemon.";
            return;
        }

        attempt.WasOnline = true;
        _status = new WebLinkStatus(WebLinkState.Online, null);
        logger.LogInformation("Web chat link to {Url} is online.", config.Url);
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
        connection.On<string, string, string, WebLinkResult>(nameof(IWebLinkDaemon.Respond), chats.Respond);
        connection.On<string>(nameof(IWebLinkDaemon.CloseChat), chats.CloseChat);
    }

    private HubConnection Build(Attempt attempt)
    {
        var url = new Uri(new Uri(config.Url!), WebLinkContract.HubPath);
        return new HubConnectionBuilder()
            .WithUrl(url, options =>
            {
                options.AccessTokenProvider = () => Task.FromResult<string?>(config.Token!.Value);
                // The daemon connects directly. A system proxy or a redirect could move the token to another host.
                options.HttpMessageHandlerFactory = _ => new SocketsHttpHandler
                {
                    AllowAutoRedirect = false,
                    UseProxy = false,
                    SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = CheckCertificate }
                };
                options.WebSocketConfiguration = socket =>
                {
                    socket.Proxy = null;
                    socket.RemoteCertificateValidationCallback = CheckCertificate;
                };
            })
            .Build();

        // The pin replaces the name, issuer, and expiry checks, because the web server signs its own certificate.
        // TLS runs before HTTP, so a different server never sees the token.
        bool CheckCertificate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
        {
            var fingerprint = certificate?.GetCertHashString(HashAlgorithmName.SHA256);
            if (string.Equals(fingerprint, config.CertificateFingerprint, StringComparison.OrdinalIgnoreCase))
                return true;

            attempt.Failure = $"The certificate {fingerprint ?? "(none)"} is not the one in WebChannel.CertificateFingerprint";
            return false;
        }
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
