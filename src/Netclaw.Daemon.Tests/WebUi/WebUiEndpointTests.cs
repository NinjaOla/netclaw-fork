// -----------------------------------------------------------------------
// <copyright file="WebUiEndpointTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using Akka.Actor;
using Akka.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Netclaw.Actors.Hosting;
using Netclaw.Configuration;
using Netclaw.Daemon.Security;
using Netclaw.Daemon.Tests.Security;
using Netclaw.Daemon.WebUi;
using Netclaw.Tests.Utilities;
using Xunit;

namespace Netclaw.Daemon.Tests.WebUi;

public sealed class WebUiEndpointTests : IAsyncDisposable
{
    private const string PublicOrigin = "https://chat.example.com";
    private const string Negotiate = "/_blazor/negotiate?negotiateVersion=1";

    private readonly DisposableTempDir _dir = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly FakeSpeech _speech = new();
    private readonly DeviceRegistry _devices;
    private WebApplication? _app;

    public WebUiEndpointTests()
        => _devices = new DeviceRegistry(new NetclawPaths(_dir.Path), _time, NullLogger<DeviceRegistry>.Instance);

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
            await _app.DisposeAsync();
        _dir.Dispose();
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/webui/app.js")]
    [InlineData("/sign-in")]
    public async Task Disabled_web_chat_has_no_routes(string path)
    {
        using var client = await StartAsync(ExposureMode.Local, enabled: false);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(client, HttpMethod.Get, path)).StatusCode);
    }

    [Theory]
    [InlineData("GET", "/", null, HttpStatusCode.OK)]
    [InlineData("GET", "/", "http://evil.example", HttpStatusCode.Unauthorized)]
    [InlineData("POST", Negotiate, "http://localhost", HttpStatusCode.OK)]
    [InlineData("POST", Negotiate, "http://evil.example", HttpStatusCode.Unauthorized)]
    [InlineData("POST", "/api/voice/speech", "http://evil.example", HttpStatusCode.Unauthorized)]
    [InlineData("GET", "/sign-in", null, HttpStatusCode.NotFound)]
    public async Task Local_mode_uses_the_loopback_rule(string method, string path, string? origin, HttpStatusCode expected)
    {
        using var client = await StartAsync(ExposureMode.Local);
        Assert.Equal(expected, (await SendAsync(client, new HttpMethod(method), path, origin)).StatusCode);
        Assert.Equal(0, _speech.Calls);
    }

    [Fact]
    public async Task Page_has_a_strict_policy_and_each_asset_comes_from_the_binary()
    {
        using var client = await StartAsync(ExposureMode.Local);
        using var page = await SendAsync(client, HttpMethod.Get, "/");
        var policy = Assert.Single(page.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("script-src 'self';", policy);
        Assert.Contains("frame-ancestors 'none'", policy);
        Assert.DoesNotContain("unsafe", policy);
        var html = await page.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("<style", html);
        foreach (var asset in new[] { "blazor.web.js", "app.js", "app.css", "capture-worklet.js", "icon.svg" })
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, $"/webui/{asset}")).StatusCode);
    }

    [Theory]
    // A page load can have no Origin. A state change and a WebSocket upgrade cannot.
    [InlineData("GET", "/", null, false, HttpStatusCode.OK)]
    [InlineData("GET", "/", "https://evil.example", false, HttpStatusCode.Redirect)]
    [InlineData("POST", Negotiate, PublicOrigin, false, HttpStatusCode.OK)]
    [InlineData("POST", Negotiate, null, false, HttpStatusCode.Unauthorized)]
    [InlineData("POST", Negotiate, "https://evil.example", false, HttpStatusCode.Unauthorized)]
    [InlineData("GET", "/_blazor?id=x", "https://evil.example", true, HttpStatusCode.Unauthorized)]
    [InlineData("GET", "/_blazor?id=x", null, true, HttpStatusCode.Unauthorized)]
    [InlineData("GET", "/_blazor?id=x", PublicOrigin, true, HttpStatusCode.NotFound)]
    [InlineData("GET", "/api/other", PublicOrigin, false, HttpStatusCode.Unauthorized)]
    public async Task Sign_in_cookie_works_only_for_the_public_origin_and_the_web_chat(
        string method, string path, string? origin, bool upgrade, HttpStatusCode expected)
    {
        using var client = await StartAsync(ExposureMode.ReverseProxy);
        var cookie = await AddDeviceAsync("phone");
        Assert.Equal(expected, (await SendAsync(client, new HttpMethod(method), path, origin, cookie, upgrade)).StatusCode);
    }

    [Fact]
    public async Task Reverse_proxy_mode_does_not_trust_loopback()
    {
        using var client = await StartAsync(ExposureMode.ReverseProxy);
        using var page = await SendAsync(client, HttpMethod.Get, "/");
        Assert.Equal("/sign-in", page.Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(client, HttpMethod.Post, Negotiate, PublicOrigin)).StatusCode);
    }

    [Fact]
    public async Task Pairing_code_signs_the_browser_in_and_sign_out_removes_the_device()
    {
        using var client = await StartAsync(ExposureMode.ReverseProxy);
        var code = await GenerateCodeAsync();

        Assert.Equal(HttpStatusCode.Forbidden, (await SignInAsync(client, code, "https://evil.example")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(client, "AAAA-AAAA")).StatusCode);
        using var signedIn = await SignInAsync(client, code);
        Assert.Equal("/", signedIn.Headers.Location?.OriginalString);
        var header = Assert.Single(signedIn.Headers.GetValues("Set-Cookie"));
        foreach (var attribute in new[] { "__Host-netclaw-web=", "secure", "httponly", "samesite=strict", "path=/" })
            Assert.Contains(attribute, header);
        Assert.DoesNotContain("domain", header);

        var cookie = header[..header.IndexOf(';', StringComparison.Ordinal)];
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, "/", cookie: cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(client, code)).StatusCode);

        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync(client, HttpMethod.Post, "/sign-out", PublicOrigin, cookie)).StatusCode);
        Assert.Empty(await _devices.ListAsync(Ct));
        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync(client, HttpMethod.Get, "/", cookie: cookie)).StatusCode);
    }

    [Fact]
    public async Task Repeated_wrong_codes_reach_the_pairing_lockout()
    {
        using var client = await StartAsync(ExposureMode.ReverseProxy);
        var code = await GenerateCodeAsync();
        for (var attempt = 0; attempt < PairingExchangeGuard.FailureThreshold; attempt++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await SignInAsync(client, "AAAA-AAAA")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await SignInAsync(client, code)).StatusCode);
    }

    [Fact]
    public async Task Open_page_loses_access_when_its_device_is_revoked_or_replaced()
    {
        var access = new WebUiAccess(_devices);
        await AddDeviceAsync("phone");
        var device = Assert.Single(await _devices.ListAsync(Ct));
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(NetclawClaimTypes.TransportAuthenticity, nameof(TransportAuthenticity.Verified)),
            new Claim(NetclawClaimTypes.DeviceId, device.Name),
            new Claim(WebUiCookieAuthenticationHandler.DeviceCreatedClaim, $"{device.CreatedAt.UtcTicks}")
        ], "test"));
        Assert.True(await access.IsValidAsync(principal, Ct));
        await _devices.RemoveAsync("phone", Ct);
        Assert.False(await access.IsValidAsync(principal, Ct));
        _time.Advance(TimeSpan.FromMinutes(1));
        await AddDeviceAsync("phone");
        Assert.False(await access.IsValidAsync(principal, Ct));
        Assert.False(await access.IsValidAsync(new ClaimsPrincipal(), Ct));
    }

    [Fact]
    public async Task Voice_round_trip_passes_text_and_audio()
    {
        using var client = await StartAsync(ExposureMode.Local);
        using var transcript = await TranscribeAsync(client, new byte[2_000]);
        Assert.Equal("heard 2000", (await transcript.Content.ReadFromJsonAsync<TranscriptionResponse>(Ct))!.Text);
        using var speech = await SpeakAsync(client, "Hello");
        Assert.Equal("audio/mpeg", speech.Content.Headers.ContentType?.MediaType);
        Assert.Equal("Hello", System.Text.Encoding.UTF8.GetString(await speech.Content.ReadAsByteArrayAsync(Ct)));
    }

    [Fact]
    public async Task Voice_limits_apply_before_the_speech_server()
    {
        using var client = await StartAsync(ExposureMode.Local);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await TranscribeAsync(client, new byte[VoiceEndpoints.MaxAudioBytes + 1])).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await TranscribeAsync(client, new byte[VoiceEndpoints.MaxAudioBytes + 1], chunked: true)).StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await TranscribeAsync(client, new byte[10], "text/plain")).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await SpeakAsync(client, new string('a', VoiceEndpoints.MaxSpeechCharacters + 1))).StatusCode);
        Assert.Equal(0, _speech.Calls);
    }

    [Fact]
    public async Task Speech_server_failure_is_visible_and_hides_the_server_address()
    {
        _speech.Failure = new HttpRequestException("connection refused (10.1.2.3:8000)");
        using var client = await StartAsync(ExposureMode.Local);
        foreach (var response in new[] { await TranscribeAsync(client, new byte[10]), await SpeakAsync(client, "Hello") })
        {
            Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
            Assert.DoesNotContain("10.1.2.3", await response.Content.ReadAsStringAsync(Ct));
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<HttpClient> StartAsync(ExposureMode mode, bool enabled = true)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["WebUi:Enabled"] = enabled.ToString(),
            ["WebUi:PublicOrigin"] = PublicOrigin,
            ["Daemon:ExposureMode"] = mode.ToWireValue()
        });
        var daemon = new DaemonConfig { ExposureMode = mode };
        builder.Services.AddSingleton(_devices);
        builder.Services.AddSingleton<TimeProvider>(_time);
        builder.Services.AddSingleton(new PairingExchangeGuard(_time));
        builder.Services.AddNetclawAuthSchemes(daemon);
        builder.Services.AddAuthorization();
        builder.Services.AddWebUi(builder.Configuration, daemon);
        builder.Services.AddSingleton(new SpeechClients(new VoiceConfig()) { SpeechToText = _speech, TextToSpeech = _speech });
        builder.Services.AddAkka($"web-ui-{Guid.NewGuid():N}", (akka, _) => akka.WithPairingActor());
        // The framework limit has its own test in the pairing endpoint tests. This one must not hide the lockout.
        builder.Services.AddRateLimiter(options => options.AddFixedWindowLimiter("pairing-exchange", limiter =>
        {
            limiter.PermitLimit = 10_000;
            limiter.Window = TimeSpan.FromMinutes(1);
        }));

        _app = builder.Build();
        _app.Use(async (context, next) =>
        {
            context.Connection.RemoteIpAddress = IPAddress.Loopback;
            await next(context);
        });
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.UseRateLimiter();
        _app.MapWebUi();
        _app.MapGet("/api/other", () => "secret").RequireAuthorization();
        await _app.StartAsync(Ct);
        return _app.GetTestClient();
    }

    private static Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string path, string? origin = null, string? cookie = null, bool upgrade = false, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = content };
        if (origin is not null)
            request.Headers.Add("Origin", origin);
        if (cookie is not null)
            request.Headers.Add("Cookie", cookie);
        if (upgrade)
            request.Headers.Upgrade.Add(new ProductHeaderValue("websocket"));
        return client.SendAsync(request, Ct);
    }

    private static Task<HttpResponseMessage> SignInAsync(HttpClient client, string code, string origin = PublicOrigin)
        => SendAsync(client, HttpMethod.Post, "/sign-in", origin, content: new FormUrlEncodedContent(
            new Dictionary<string, string> { ["code"] = code, ["name"] = "phone" }));

    private static Task<HttpResponseMessage> TranscribeAsync(HttpClient client, byte[] audio, string type = "audio/wav", bool chunked = false)
    {
        HttpContent content = chunked ? new StreamContent(new UnknownLengthStream(audio)) : new ByteArrayContent(audio);
        content.Headers.ContentType = new MediaTypeHeaderValue(type);
        return SendAsync(client, HttpMethod.Post, "/api/voice/transcriptions", "http://localhost", content: content);
    }

    private static Task<HttpResponseMessage> SpeakAsync(HttpClient client, string text)
        => SendAsync(client, HttpMethod.Post, "/api/voice/speech", "http://localhost", content: JsonContent.Create(new { text }));

    private async Task<string> AddDeviceAsync(string name)
    {
        var (token, device) = DeviceTestHelpers.MakeDevice(name, _time.GetUtcNow());
        await _devices.AddAsync(device, Ct);
        return $"{WebUiCookieAuthenticationHandler.CookieName}={token}";
    }

    private async Task<string> GenerateCodeAsync()
    {
        var actor = await _app!.Services.GetRequiredService<IRequiredActor<PairingActor>>().GetAsync(Ct);
        return (await actor.Ask<PairingCodeResultDto>(new PairingActor.GenerateCode(Ct), TimeSpan.FromSeconds(10), Ct)).FormattedCode;
    }

    private sealed class UnknownLengthStream(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
    }

    private sealed class FakeSpeech : ISpeechToTextClient, ITextToSpeechClient
    {
        public int Calls { get; private set; }
        public Exception? Failure { get; set; }

        public Task<SpeechToTextResponse> GetTextAsync(Stream audioSpeechStream, SpeechToTextOptions? options = null, CancellationToken cancellationToken = default)
        {
            Record();
            return Task.FromResult(new SpeechToTextResponse($" heard {audioSpeechStream.Length} "));
        }

        public Task<TextToSpeechResponse> GetAudioAsync(string text, TextToSpeechOptions? options = null, CancellationToken cancellationToken = default)
        {
            Record();
            return Task.FromResult(new TextToSpeechResponse([new DataContent(System.Text.Encoding.UTF8.GetBytes(text), "audio/mpeg")]));
        }

        public IAsyncEnumerable<SpeechToTextResponseUpdate> GetStreamingTextAsync(Stream audioSpeechStream, SpeechToTextOptions? options = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public IAsyncEnumerable<TextToSpeechResponseUpdate> GetStreamingAudioAsync(string text, TextToSpeechOptions? options = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }

        private void Record()
        {
            Calls++;
            if (Failure is not null)
                throw Failure;
        }
    }
}
