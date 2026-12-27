// -----------------------------------------------------------------------
// <copyright file="WebServerFixture.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Net.Http.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Netclaw.Actors.Protocol;
using Netclaw.Tests.Utilities;
using Xunit;

namespace Netclaw.Web.Tests;

/// <summary>Runs the web server on two real loopback ports, because the listener is a part of its security rule.</summary>
internal sealed class WebServerFixture : IAsyncDisposable
{
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);

    private readonly DisposableTempDir _dir = new();
    private readonly List<HttpClient> _clients = [];
    private readonly List<FakeDaemon> _daemons = [];
    private WebApplication? _app;

    public string Home => _dir.Path;
    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
    public Uri PageUrl { get; private set; } = null!;
    public Uri DaemonUrl { get; private set; } = null!;
    public HttpClient Page { get; private set; } = null!;
    public HttpClient DaemonPort { get; private set; } = null!;
    public DaemonLinks Links => _app!.Services.GetRequiredService<DaemonLinks>();
    public DaemonStore Store => _app!.Services.GetRequiredService<DaemonStore>();
    public string Fingerprint => _app!.Services.GetRequiredService<DaemonCertificate>().Fingerprint;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async Task StartAsync(Action<IServiceCollection>? configure = null)
    {
        _app = WebHosting.Build(
            new WebServerConfig { Home = Home, Listen = "http://127.0.0.1:0", DaemonListen = "https://127.0.0.1:0" },
            services =>
            {
                services.AddSingleton<TimeProvider>(Time);
                configure?.Invoke(services);
            });
        await _app.StartAsync(Ct);
        PageUrl = new Uri(_app.Urls.Single(url => url.StartsWith("http:", StringComparison.Ordinal)));
        DaemonUrl = new Uri(_app.Urls.Single(url => url.StartsWith("https:", StringComparison.Ordinal)));
        Page = Client(PageUrl);
        DaemonPort = Client(DaemonUrl);
    }

    public async Task RestartAsync()
    {
        await StopAsync();
        await StartAsync();
    }

    public EnrollmentCode CreateCode() => _app!.Services.GetRequiredService<DaemonEnrollment>().CreateCode();

    public Task<HttpResponseMessage> EnrollAsync(string code, string name)
        => DaemonPort.PostAsJsonAsync(WebLinkContract.EnrollPath, new WebLinkEnrollRequest(code, name), Ct);

    public async Task<string> JoinAsync(string name)
    {
        using var response = await EnrollAsync(CreateCode().Value, name);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<WebLinkEnrollResponse>(Ct))!.Token!;
    }

    public async Task<FakeDaemon> ConnectAsync(
        string token, int version = WebLinkContract.Version, WebLinkConfiguration? configuration = null)
    {
        var daemon = new FakeDaemon(new Uri(DaemonUrl, WebLinkContract.HubPath), token) { Configuration = configuration };
        _daemons.Add(daemon);
        await daemon.StartAsync(version, Ct);
        return daemon;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _dir.Dispose();
    }

    private async Task StopAsync()
    {
        foreach (var daemon in _daemons)
            await daemon.DisposeAsync();
        _daemons.Clear();
        foreach (var client in _clients)
            client.Dispose();
        _clients.Clear();
        if (_app is not null)
            await _app.DisposeAsync();
    }

    private HttpClient Client(Uri url)
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true }
        }) { BaseAddress = url };
        _clients.Add(client);
        return client;
    }
}

/// <summary>A scripted daemon on the other end of a real link.</summary>
internal sealed class FakeDaemon : IAsyncDisposable
{
    private readonly HubConnection _connection;
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public FakeDaemon(Uri url, string token)
    {
        _connection = new HubConnectionBuilder().WithUrl(url, options =>
        {
            options.AccessTokenProvider = () => Task.FromResult<string?>(token);
            options.HttpMessageHandlerFactory = _ => new SocketsHttpHandler
            {
                SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true }
            };
            options.WebSocketConfiguration = socket => socket.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        }).Build();
        _connection.Closed += _ =>
        {
            _closed.TrySetResult();
            return Task.CompletedTask;
        };
        _connection.On<int, IReadOnlyList<WebLinkSession>>(nameof(IWebLinkDaemon.ListSessions), _ => Task.FromResult(Sessions));
        _connection.On<string, string?, WebLinkOpenResult>(nameof(IWebLinkDaemon.OpenChat), (chat, session) =>
        {
            Opened.Writer.TryWrite(chat);
            return Task.FromResult(session == "refused"
                ? new WebLinkOpenResult(null, "not a local chat")
                : new WebLinkOpenResult(session ?? "signalr/new", null));
        });
        _connection.On<string, string, WebLinkResult>(nameof(IWebLinkDaemon.SendMessage), (_, text) =>
        {
            Messages.Writer.TryWrite(text);
            return SendResult.Task;
        });
        _connection.On<string, string, IReadOnlyList<WebLinkAttachment>, WebLinkResult>(nameof(IWebLinkDaemon.SendFiles), (_, _, files) =>
        {
            Files.Writer.TryWrite(files);
            return SendResult.Task;
        });
        _connection.On<string, string, long, WebLinkFileChunk>(nameof(IWebLinkDaemon.ReadFile), (_, path, offset) => Task.FromResult(
            path == "/s/report.pdf"
                ? new WebLinkFileChunk(new byte[] { 1, 2, 3 }[(int)offset..], 3, null)
                : new WebLinkFileChunk(null, 0, "no such file")));
        _connection.On<string, string, string, WebLinkResult>(
            nameof(IWebLinkDaemon.Respond), (_, call, key) => Task.FromResult(WebLinkResult.Refused($"{call}/{key}")));
        _connection.On<string>(nameof(IWebLinkDaemon.CloseChat), chat => Closed.Writer.TryWrite(chat));
        _connection.On<WebLinkConfiguration>(nameof(IWebLinkDaemon.GetConfiguration), () => Task.FromResult(
            Configuration ?? new WebLinkConfiguration(null, null, null, [], null, "configuration is off")));
        _connection.On<string, IReadOnlyList<WebLinkSettingChange>, WebLinkResult>(
            nameof(IWebLinkDaemon.SaveConfiguration), (revision, changes) =>
            {
                Saves.Writer.TryWrite((revision, changes));
                return SendResult.Task;
            });
        _connection.On<WebLinkPromptFiles>(nameof(IWebLinkDaemon.GetPromptFiles), () => Task.FromResult(
            new WebLinkPromptFiles([new WebLinkPromptFile("NEW.md", "about", "r1", "old")], null)));
        _connection.On<string, string, string, WebLinkResult>(nameof(IWebLinkDaemon.SavePromptFile),
            (name, revision, text) => Task.FromResult(WebLinkResult.Refused($"{name}/{revision}/{text}")));
    }

    public WebLinkResult Accepted { get; private set; } = null!;
    public Task ConnectionClosed => _closed.Task;
    public IReadOnlyList<WebLinkSession> Sessions { get; set; } = [];
    public TaskCompletionSource<WebLinkResult> SendResult { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public WebLinkConfiguration? Configuration { get; init; }
    public Channel<(string Revision, IReadOnlyList<WebLinkSettingChange> Changes)> Saves { get; } =
        Channel.CreateUnbounded<(string, IReadOnlyList<WebLinkSettingChange>)>();
    public Channel<string> Opened { get; } = Channel.CreateUnbounded<string>();
    public Channel<IReadOnlyList<WebLinkAttachment>> Files { get; } = Channel.CreateUnbounded<IReadOnlyList<WebLinkAttachment>>();
    public Channel<string> Messages { get; } = Channel.CreateUnbounded<string>();
    public Channel<string> Closed { get; } = Channel.CreateUnbounded<string>();

    public async Task StartAsync(int version, CancellationToken ct)
    {
        await _connection.StartAsync(ct);
        Accepted = await _connection.InvokeAsync<WebLinkResult>(nameof(IWebLinkServer.Hello), new WebLinkHello(version, "test", Configuration is not null, true), ct);
    }

    public Task OutputAsync(string chatId, SessionOutputDto output, CancellationToken ct)
        => _connection.InvokeAsync(nameof(IWebLinkServer.Output), chatId, output, ct);

    public async Task<byte[]> ReadAttachmentAsync(string chatId, string attachmentId, CancellationToken ct)
    {
        var content = new List<byte>();
        await foreach (var part in _connection.StreamAsync<byte[]>(nameof(IWebLinkServer.ReadAttachment), chatId, attachmentId, ct))
            content.AddRange(part);
        return [.. content];
    }

    public ValueTask DisposeAsync() => _connection.DisposeAsync();
}
