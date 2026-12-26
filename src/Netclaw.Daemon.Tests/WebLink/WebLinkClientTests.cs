// -----------------------------------------------------------------------
// <copyright file="WebLinkClientTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading.Channels;
using Akka;
using Akka.Actor;
using Akka.Hosting;
using Akka.Hosting.TestKit;
using Akka.Streams;
using Akka.Streams.Dsl;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Netclaw.Actors.Channels;
using Netclaw.Actors.Hosting;
using Netclaw.Actors.Protocol;
using Netclaw.Actors.Sessions;
using Netclaw.Configuration;
using Netclaw.Daemon.Gateway;
using Netclaw.Daemon.Services;
using Netclaw.Daemon.WebLink;
using Netclaw.Tests.Utilities;
using Netclaw.Tools;
using Xunit;
using static Netclaw.Actors.Sessions.SessionProtocol;

namespace Netclaw.Daemon.Tests.WebLink;

/// <summary>Runs the link client against a real HTTPS hub, with a scripted pipeline in place of the model session.</summary>
public sealed class WebLinkClientTests(ITestOutputHelper output) : TestKit(output: output), IAsyncDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);

    private readonly DisposableTempDir _directory = new();
    private readonly ScriptedPipeline _pipeline = new();
    private readonly FakeTimeProvider _time = new();
    private readonly X509Certificate2 _certificate = CreateCertificate();
    private readonly WebServer _server = new();
    private WebApplication? _app;
    private WebLinkClients? _clients;
    private WebLinkClient _client = null!;
    private SessionCatalogService _catalog = null!;

    protected override void ConfigureServices(HostBuilderContext context, IServiceCollection services)
    {
        services.AddSessionHubSignalR();
        services.AddSingleton<ISessionPipeline>(_pipeline);
    }

    protected override void ConfigureAkka(AkkaConfigurationBuilder builder, IServiceProvider provider)
        => builder.WithSignalRGateway();

    [Fact]
    public async Task Message_carries_the_web_identity_and_the_reply_arrives_in_order()
    {
        var ct = TestContext.Current.CancellationToken;
        var daemon = await JoinAsync(allowApprovals: false);

        var opened = await daemon.OpenChat("c1", null).WaitAsync(Wait, ct);
        Assert.StartsWith("signalr/web-home/", opened.SessionId);
        Assert.Equal(WebLinkStatuses.Accepted, (await daemon.SendMessage("c1", "hello").WaitAsync(Wait, ct)).Status);

        var input = await _pipeline.Inputs.Reader.ReadAsync(ct).AsTask().WaitAsync(Wait, ct);
        Assert.Equal("web-link/home", input.SenderId.Value);
        Assert.Equal(PrincipalClassification.Operator, input.Principal);
        Assert.Equal(TransportAuthenticity.Verified, input.Provenance.TransportAuthenticity);
        Assert.Equal(TrustAudience.Personal, input.Audience);

        var sessionId = new SessionId(opened.SessionId!);
        foreach (var i in Enumerable.Range(0, 20))
            await _pipeline.EmitAsync(new TextDeltaOutput($"{i}") { SessionId = sessionId });
        for (var i = 0; i < 20; i++)
        {
            var (chatId, dto) = await _server.Outputs.Reader.ReadAsync(ct).AsTask().WaitAsync(Wait, ct);
            Assert.Equal("c1", chatId);
            Assert.Equal($"{i}", dto.Text);
        }
    }

    [Fact]
    public async Task Refused_admission_reports_the_reason_and_a_slow_admission_holds_no_other_call()
    {
        var ct = TestContext.Current.CancellationToken;
        var daemon = await JoinAsync(allowApprovals: false);
        await daemon.OpenChat("c1", null).WaitAsync(Wait, ct);
        _pipeline.HoldAcknowledgement = true;

        var send = daemon.SendMessage("c1", "slow");
        var held = await _pipeline.Inputs.Reader.ReadAsync(ct).AsTask().WaitAsync(Wait, ct);
        Assert.NotNull((await daemon.OpenChat("c2", null).WaitAsync(Wait, ct)).SessionId);
        Assert.False(send.IsCompleted);

        held.AckTarget.Tell(CommandNack.For(new SessionId("signalr/x"), "journal is full"));
        var result = await send.WaitAsync(Wait, ct);
        Assert.Equal(WebLinkStatuses.Refused, result.Status);
        Assert.Contains("journal is full", result.Reason);
        Assert.Equal(WebLinkStatuses.Refused, (await daemon.SendMessage("unknown", "x").WaitAsync(Wait, ct)).Status);
    }

    [Fact]
    public async Task Two_links_have_their_own_identity_chats_and_failures()
    {
        var ct = TestContext.Current.CancellationToken;
        var other = Link(allowApprovals: false, allowConfiguration: false, allowLocalChats: false);
        other.Token = new SensitiveString("secret-of-work");
        var home = await JoinAsync(allowApprovals: true, work: other);
        var workClient = _clients!.Links.Single(link => link.Name == "work");
        await AwaitAssertAsync(() => Assert.Equal(WebLinkState.Online, workClient.Status.State), Wait, cancellationToken: ct);
        var work = Daemon("secret-of-work");

        var homeChat = (await home.OpenChat("c1", null).WaitAsync(Wait, ct)).SessionId!;
        var workChat = (await work.OpenChat("c1", null).WaitAsync(Wait, ct)).SessionId!;
        _catalog.OnSessionActivated(new SessionId(homeChat), ChannelType.Tui);
        _catalog.OnSessionActivated(new SessionId(workChat), ChannelType.Tui);

        Assert.Equal(homeChat, Assert.Single(await home.ListSessions(50).WaitAsync(Wait, ct)).SessionId);
        Assert.Equal(workChat, Assert.Single(await work.ListSessions(50).WaitAsync(Wait, ct)).SessionId);
        Assert.Contains("WebChannel.Links.work.AllowLocalChats", (await work.OpenChat("c2", homeChat).WaitAsync(Wait, ct)).Refusal);
        await work.SendMessage("c1", "from work").WaitAsync(Wait, ct);
        Assert.Equal("web-link/work", (await _pipeline.Inputs.Reader.ReadAsync(ct).AsTask().WaitAsync(Wait, ct)).SenderId.Value);

        // The page of work removes the daemon. Its token fails at the next connection, and home continues.
        _server.RefusedToken = "secret-of-work";
        _server.Connections.Last(connection => connection.Token == "secret-of-work").Context.Abort();
        await AwaitAssertAsync(() =>
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(WebLinkState.Refused, workClient.Status.State);
        }, Wait, cancellationToken: ct);
        Assert.Equal(WebLinkState.Online, _client.Status.State);
        Assert.Equal(WebLinkStatuses.Accepted, (await home.SendMessage("c1", "from home").WaitAsync(Wait, ct)).Status);
        Assert.Equal("web-link/home", (await _pipeline.Inputs.Reader.ReadAsync(ct).AsTask().WaitAsync(Wait, ct)).SenderId.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Session_of_a_shared_channel_is_not_listed_and_does_not_open(bool allowLocalChats)
    {
        var ct = TestContext.Current.CancellationToken;
        var daemon = await JoinAsync(allowApprovals: false, allowLocalChats: allowLocalChats);
        _catalog.OnSessionActivated(new SessionId("C1/1.1"), ChannelType.Slack);
        _catalog.OnSessionActivated(new SessionId("signalr/mine"), ChannelType.Tui);

        var listed = await daemon.ListSessions(50).WaitAsync(Wait, ct);
        Assert.Equal(allowLocalChats ? ["signalr/mine"] : [], listed.Select(session => session.SessionId));
        var refused = await daemon.OpenChat("c1", "C1/1.1").WaitAsync(Wait, ct);
        Assert.Null(refused.SessionId);
        Assert.NotNull(refused.Refusal);
        var local = await daemon.OpenChat("c2", "signalr/mine").WaitAsync(Wait, ct);
        Assert.Equal(allowLocalChats ? "signalr/mine" : null, local.SessionId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Approval_reaches_the_session_only_with_permission(bool allow)
    {
        var ct = TestContext.Current.CancellationToken;
        var daemon = await JoinAsync(allow);
        var sessionId = new SessionId((await daemon.OpenChat("c1", null).WaitAsync(Wait, ct)).SessionId!);
        await _pipeline.EmitAsync(Prompt(sessionId, "call-1", "web-link/home"));
        var (_, prompt) = await _server.Outputs.Reader.ReadAsync(ct).AsTask().WaitAsync(Wait, ct);

        // A compromised web server can send an answer although the page offers none.
        var answer = await daemon.Respond("c1", "call-1", ApprovalOptionKeys.ApproveOnce).WaitAsync(Wait, ct);
        var feedback = await _pipeline.Feedback.Reader.ReadAsync(ct).AsTask().WaitAsync(Wait, ct);

        Assert.Equal("web-link/home", feedback.SenderId.Value);
        Assert.False(_pipeline.Feedback.Reader.TryRead(out _));
        if (allow)
        {
            Assert.NotEmpty(prompt.InteractionOptions!);
            Assert.Equal(WebLinkStatuses.Accepted, answer.Status);
            Assert.Equal(ApprovalOptionKeys.ApproveOnce, feedback.SelectedKey.Value);
        }
        else
        {
            Assert.Empty(prompt.InteractionOptions!);
            Assert.Contains("WebChannel.Links.home.AllowApprovals", prompt.InteractionNotes);
            Assert.Equal(WebLinkStatuses.Refused, answer.Status);
            Assert.Equal(ApprovalOptionKeys.Deny, feedback.SelectedKey.Value);
        }
    }

    [Fact]
    public async Task Lost_link_ends_its_chats_and_reconnects_after_the_delay()
    {
        var ct = TestContext.Current.CancellationToken;
        var daemon = await JoinAsync(allowApprovals: false);
        var opened = await daemon.OpenChat("c1", null).WaitAsync(Wait, ct);
        await _pipeline.Opened.Reader.ReadAsync(ct).AsTask().WaitAsync(Wait, ct);
        var session = await Sys.ActorSelection($"/user/signalr-gateway/{Uri.EscapeDataString(opened.SessionId!)}").ResolveOne(Wait, ct);
        await WatchAsync(session);

        _server.Connections.Last().Context.Abort();
        await ExpectTerminatedAsync(session, Wait, cancellationToken: ct);
        await AwaitAssertAsync(() => Assert.Equal(WebLinkState.Offline, _client.Status.State), Wait, cancellationToken: ct);
        Assert.Single(_server.Connections);

        // The state changes just before the delay starts, so advance until the timer exists.
        await AwaitAssertAsync(() =>
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(2, _server.Connections.Count);
            Assert.Equal(WebLinkState.Online, _client.Status.State);
        }, Wait, cancellationToken: ct);
        var refused = await Daemon().SendMessage("c1", "x").WaitAsync(Wait, ct);
        Assert.Equal(WebLinkStatuses.Refused, refused.Status);
    }

    [Fact]
    public async Task Refused_token_stops_the_client()
    {
        var ct = TestContext.Current.CancellationToken;
        _server.RefusedToken = "secret";
        await StartAsync(_certificate.GetCertHashString(HashAlgorithmName.SHA256), Link(false, false, false));

        await _clients!.ExecuteTask!.WaitAsync(Wait, ct);
        Assert.Equal(WebLinkState.Refused, _client.Status.State);
        Assert.Contains("refused the token", _client.Status.Reason);
        Assert.Empty(_server.Connections);
    }

    [Fact]
    public async Task Other_certificate_never_sees_the_token()
    {
        var ct = TestContext.Current.CancellationToken;
        await StartAsync(new string('a', 64), Link(false, false, false));

        await AwaitAssertAsync(() => Assert.Equal(WebLinkState.Offline, _client.Status.State), Wait, cancellationToken: ct);
        Assert.Contains("fingerprint", _client.Status.Reason);
        Assert.Contains("netclaw web join", _client.Status.Reason);
        Assert.Equal(0, _server.Requests);
    }

    [Fact]
    public async Task Refused_contract_version_shows_the_reason()
    {
        var ct = TestContext.Current.CancellationToken;
        _server.HelloResult = WebLinkResult.Refused("Update this daemon.");
        await StartAsync(_certificate.GetCertHashString(HashAlgorithmName.SHA256), Link(false, false, false));

        await AwaitAssertAsync(() => Assert.Equal(new WebLinkStatus(WebLinkState.Offline, "Update this daemon."), _client.Status),
            Wait, cancellationToken: ct);
    }

    [Fact]
    public void Startup_refuses_a_link_without_tls()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["WebChannel:Links:home:Enabled"] = "true",
            ["WebChannel:Links:home:Url"] = "http://10.0.0.5:5443"
        }).Build();
        var error = Assert.Throws<OptionsValidationException>(() => new ServiceCollection().AddWebLink(configuration));
        Assert.Contains("WebChannel.Links.home.Url", error.Message);
    }

    [Fact]
    public void Delay_doubles_to_one_minute()
    {
        Assert.Equal([1, 2, 4, 8, 16, 32, 60, 60], Enumerable.Range(1, 8).Select(i => WebLinkBackoff.Next(i, 0).TotalSeconds));
        Assert.Equal(48, WebLinkBackoff.Next(1000, 1).TotalSeconds, precision: 6);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Settings_cross_the_link_only_with_permission(bool allow)
    {
        var ct = TestContext.Current.CancellationToken;
        var daemon = await JoinAsync(allowApprovals: false, allowConfiguration: allow);
        var file = new NetclawPaths(_directory.Path).NetclawConfigPath;
        await File.WriteAllTextAsync(file, """{"Session":{"MaxToolIterationsPerTurn":60}}""", ct);

        Assert.Equal(allow, _server.Hellos.Last().AllowsConfiguration);
        var read = await daemon.GetConfiguration().WaitAsync(Wait, ct);
        Assert.Equal(allow, read.Values is not null);
        Assert.Equal(allow, read.Refusal is null);

        // A compromised web server knows the content of a file that it guesses, and sends the save anyway.
        var revision = read.Revision ?? ConfigReloadBaseline.HashNetclawJson(await File.ReadAllBytesAsync(file, ct))!;
        var saved = await daemon.SaveConfiguration(
            revision, [new WebLinkSettingChange(["Session", "MaxToolIterationsPerTurn"], "40")]).WaitAsync(Wait, ct);

        Assert.Equal(allow ? WebLinkStatuses.Accepted : WebLinkStatuses.Refused, saved.Status);
        Assert.Contains(allow ? "40" : "60", await File.ReadAllTextAsync(file, ct));

        var prompts = await daemon.GetPromptFiles().WaitAsync(Wait, ct);
        Assert.Equal((allow, allow ? 3 : 0), (prompts.Refusal is null, prompts.Files.Count));
        var prompt = await daemon.SavePromptFile("AGENTS.md", "none", "Be brief.").WaitAsync(Wait, ct);
        Assert.Equal(allow ? WebLinkStatuses.Accepted : WebLinkStatuses.Refused, prompt.Status);
        Assert.Equal(allow, File.Exists(new NetclawPaths(_directory.Path).AgentsPath));
    }

    [Fact]
    public void Hello_of_an_older_daemon_permits_no_configuration()
    {
        var hello = JsonSerializer.Deserialize<WebLinkHello>(
            """{"contractVersion":1,"daemonVersion":"0.28.5"}""", new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.False(hello!.AllowsConfiguration);
    }

    [Fact]
    public void Contract_values_survive_json()
    {
        object[] values =
        [
            new WebLinkHello(1, "0.28.5", true), new WebLinkSession("signalr/a", "Title", 5), new WebLinkOpenResult(null, "no"),
            WebLinkResult.Unconfirmed("lost")
        ];
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Assert.All(values, value => Assert.Equal(value, JsonSerializer.Deserialize(JsonSerializer.Serialize(value, options), value.GetType(), options)));
    }

    private static ToolInteractionRequest Prompt(SessionId sessionId, string callId, string requester) => new()
    {
        SessionId = sessionId,
        Kind = "approval",
        CallId = new ToolCallId(callId),
        ToolName = new ToolName("shell_execute"),
        DisplayText = "git push",
        RequesterSenderId = new SenderId(requester),
        Patterns = [],
        Options =
        [
            new ToolInteractionOption(new ApprovalOptionKey(ApprovalOptionKeys.ApproveOnce), "Once"),
            new ToolInteractionOption(ApprovalOptionKeys.DenyKey, "Deny")
        ]
    };

    private async Task<IWebLinkDaemon> JoinAsync(
        bool allowApprovals, bool allowConfiguration = false, bool allowLocalChats = false, WebLinkConfig? work = null)
    {
        await StartAsync(_certificate.GetCertHashString(HashAlgorithmName.SHA256), Link(allowApprovals, allowConfiguration, allowLocalChats), work);
        await AwaitAssertAsync(() => Assert.Equal(WebLinkState.Online, _client.Status.State), Wait);
        return Daemon();
    }

    private static WebLinkConfig Link(bool allowApprovals, bool allowConfiguration, bool allowLocalChats) => new()
    {
        Enabled = true,
        Token = new SensitiveString("secret"),
        AllowApprovals = allowApprovals,
        AllowConfiguration = allowConfiguration,
        AllowLocalChats = allowLocalChats
    };

    private IWebLinkDaemon Daemon(string token = "secret")
        => _app!.Services.GetRequiredService<IHubContext<LinkHub, IWebLinkDaemon>>().Clients.Client(
            _server.Connections.Last(connection => connection.Token == token).Context.ConnectionId);

    private async Task StartAsync(string fingerprint, WebLinkConfig home, WebLinkConfig? work = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrelHttpsConfiguration();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(_certificate)));
        builder.Services.AddSignalR();
        builder.Services.AddSingleton(_server);
        _app = builder.Build();
        _app.Use(async (context, next) =>
        {
            _server.CountRequest();
            var authorization = context.Request.Headers.Authorization.ToString();
            if (authorization is not ("Bearer secret" or "Bearer secret-of-work") || authorization == $"Bearer {_server.RefusedToken}")
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            else
                await next(context);
        });
        _app.MapHub<LinkHub>(WebLinkContract.HubPath);
        await _app.StartAsync();

        var paths = new NetclawPaths(_directory.Path);
        paths.EnsureDirectoriesExist();
        _catalog = new SessionCatalogService(paths, _time, new TestSessionStorageResolver(paths), NullLogger<SessionCatalogService>.Instance);
        var registry = new SessionRegistry(
            Host.Services.GetRequiredService<IRequiredActor<SignalRGatewayActorKey>>(), _pipeline, new SessionIngressGate(),
            new ClaimsPrincipalMapper(), TimeProvider.System, NullLogger<SessionRegistry>.Instance);
        var config = new WebChannelConfig { Links = { ["home"] = home } };
        if (work is not null)
            config.Links["work"] = work;
        foreach (var link in config.Links.Values)
        {
            link.Url = _app.Urls.Single();
            link.CertificateFingerprint = fingerprint;
        }

        _clients = new WebLinkClients(
            config, registry, Host.Services.GetRequiredService<SessionClientDirectory>(), _catalog,
            new WebLinkSettings(paths, (_, _) => null, NullLogger<WebLinkSettings>.Instance),
            new WebLinkPrompts(paths, NullLogger<WebLinkPrompts>.Instance), _time, NullLogger<WebLinkClient>.Instance);
        _client = _clients.Links.Single(link => link.Name == "home");
        await _clients.StartAsync(CancellationToken.None);
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        if (_clients is not null)
        {
            await _clients.StopAsync(CancellationToken.None);
            _clients.Dispose();
        }

        if (_app is not null)
            await _app.DisposeAsync();
        try { await base.DisposeAsync(); }
        finally
        {
            _certificate.Dispose();
            _directory.Dispose();
        }
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=netclaw-web", key, HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddYears(200));
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), null);
    }

    public sealed class WebServer
    {
        private int _requests;

        public ConcurrentQueue<(string Token, HubCallerContext Context)> Connections { get; } = new();
        public Channel<(string ChatId, SessionOutputDto Output)> Outputs { get; } = Channel.CreateUnbounded<(string, SessionOutputDto)>();
        public ConcurrentQueue<WebLinkHello> Hellos { get; } = new();
        public WebLinkResult HelloResult { get; set; } = WebLinkResult.Accepted;
        public string? RefusedToken { get; set; }
        public int Requests => _requests;
        public void CountRequest() => Interlocked.Increment(ref _requests);
    }

    public sealed class LinkHub(WebServer server) : Hub<IWebLinkDaemon>, IWebLinkServer
    {
        public Task<WebLinkResult> Hello(WebLinkHello hello)
        {
            Assert.Equal(WebLinkContract.Version, hello.ContractVersion);
            server.Hellos.Enqueue(hello);
            // The request of a closed connection is not readable, so keep the token now.
            server.Connections.Enqueue((Context.GetHttpContext()!.Request.Headers.Authorization.ToString()["Bearer ".Length..], Context));
            return Task.FromResult(server.HelloResult);
        }

        public Task Output(string chatId, SessionOutputDto output) => server.Outputs.Writer.WriteAsync((chatId, output)).AsTask();
    }

    private sealed class ScriptedPipeline : ISessionPipeline
    {
        private volatile ISourceQueueWithComplete<SessionOutput>? _output;

        public Channel<ChannelInput> Inputs { get; } = Channel.CreateUnbounded<ChannelInput>();
        public Channel<ToolInteractionResponse> Feedback { get; } = Channel.CreateUnbounded<ToolInteractionResponse>();
        public Channel<SessionId> Opened { get; } = Channel.CreateUnbounded<SessionId>();
        public bool HoldAcknowledgement { get; set; }

        public async Task EmitAsync(SessionOutput output)
        {
            using var timeout = new CancellationTokenSource(Wait);
            if (_output is null)
                await Opened.Reader.ReadAsync(timeout.Token);
            await _output!.OfferAsync(output);
        }

        public Task<MaterializedSession> CreateAsync(SessionId sessionId, SessionPipelineOptions options,
            IMaterializer? materializer = null, CancellationToken cancellationToken = default)
        {
            var kill = KillSwitches.Shared(sessionId.Value);
            var input = Flow.Create<ChannelInput>().Via(kill.Flow<ChannelInput>()).To(Sink.ForEach<ChannelInput>(value =>
            {
                if (!HoldAcknowledgement)
                    value.AckTarget?.Tell(CommandAck.For(sessionId));
                Inputs.Writer.TryWrite(value);
            }).MapMaterializedValue(_ => NotUsed.Instance));
            var (queue, source) = Source.Queue<SessionOutput>(64, OverflowStrategy.Backpressure)
                .Via(kill.Flow<SessionOutput>()).PreMaterialize(materializer!);
            _output = queue;
            Opened.Writer.TryWrite(sessionId);
            return Task.FromResult(new MaterializedSession(input, source, kill));
        }

        public Task SendFeedbackAsync(IWithSessionId feedback, CancellationToken ct = default)
            => Feedback.Writer.WriteAsync((ToolInteractionResponse)feedback, ct).AsTask();

        public Task<ISessionResponse> SendFeedbackAndWaitAsync(IWithSessionId feedback, CancellationToken ct = default)
            => throw new NotSupportedException();
    }
}
