// -----------------------------------------------------------------------
// <copyright file="WebServerTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Net;
using System.Net.Http.Json;
using Netclaw.Actors.Protocol;
using Xunit;

namespace Netclaw.Web.Tests;

public sealed class WebServerTests : IAsyncDisposable
{
    private readonly WebServerFixture _server = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _server.DisposeAsync();

    [Fact]
    public async Task Page_has_a_strict_policy_and_each_asset_comes_from_the_binary()
    {
        await _server.StartAsync();
        using var page = await _server.Page.GetAsync("/", Ct);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var policy = Assert.Single(page.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("script-src 'self';", policy);
        Assert.Contains("frame-ancestors 'none'", policy);
        Assert.DoesNotContain("unsafe", policy);
        Assert.DoesNotContain("<style", await page.Content.ReadAsStringAsync(Ct));
        foreach (var asset in new[] { "blazor.web.js", "app.js", "app.css", "capture-worklet.js", "icon.svg" })
            Assert.Equal(HttpStatusCode.OK, (await _server.Page.GetAsync($"/webui/{asset}", Ct)).StatusCode);
    }

    [Fact]
    public async Task Each_listener_serves_only_its_own_routes()
    {
        await _server.StartAsync();
        foreach (var path in new[] { "/", "/webui/app.js", "/_blazor/negotiate", "/api/voice/speech" })
            Assert.Equal(HttpStatusCode.NotFound, (await _server.DaemonPort.GetAsync(path, Ct)).StatusCode);
        foreach (var path in new[] { WebLinkContract.HubPath, "/Daemon/hub/negotiate", "/%64aemon/enroll" })
            Assert.Equal(HttpStatusCode.NotFound, (await _server.Page.GetAsync(path, Ct)).StatusCode);

        // The Host header must not select the listener.
        using var spoofed = new HttpRequestMessage(HttpMethod.Get, "/");
        spoofed.Headers.Host = _server.PageUrl.Authority;
        Assert.Equal(HttpStatusCode.NotFound, (await _server.DaemonPort.SendAsync(spoofed, Ct)).StatusCode);
    }

    [Theory]
    [InlineData("/_blazor/negotiate?negotiateVersion=1", "http://evil.example", HttpStatusCode.Forbidden)]
    [InlineData("/_blazor/negotiate?negotiateVersion=1", null, HttpStatusCode.Forbidden)]
    [InlineData("/_blazor/negotiate?negotiateVersion=1", "self", HttpStatusCode.OK)]
    public async Task Page_connection_needs_the_origin_of_the_page(string path, string? origin, HttpStatusCode expected)
    {
        await _server.StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        if (origin is not null)
            request.Headers.Add("Origin", origin == "self" ? $"http://{_server.PageUrl.Authority}" : origin);
        Assert.Equal(expected, (await _server.Page.SendAsync(request, Ct)).StatusCode);
    }

    [Fact]
    public async Task Certificate_and_joined_daemon_stay_after_a_restart()
    {
        await _server.StartAsync();
        var fingerprint = _server.Fingerprint;
        var token = await _server.JoinAsync("homelab");
        await _server.RestartAsync();
        Assert.Equal(fingerprint, _server.Fingerprint);
        Assert.Equal(WebLinkStatuses.Accepted, (await _server.ConnectAsync(token)).Accepted.Status);

        foreach (var name in new[] { DaemonStore.FileName, DaemonCertificate.FileName })
        {
            var path = Path.Combine(_server.Home, name);
            Assert.DoesNotContain(token, await File.ReadAllTextAsync(path, Ct));
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }
    }

    [Theory]
    [InlineData(DaemonStore.FileName, "[{")]
    [InlineData(DaemonStore.FileName, "null")]
    [InlineData(DaemonStore.FileName, """[{"name":"lab","tokenHash":"","createdAt":"2026-12-01T00:00:00Z"}]""")]
    [InlineData(DaemonCertificate.FileName, "not a certificate")]
    public async Task Damaged_file_stops_the_start_and_stays_as_it_is(string name, string content)
    {
        var path = Path.Combine(_server.Home, name);
        await File.WriteAllTextAsync(path, content, Ct);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => _server.StartAsync());
        Assert.Contains(path, error.Message);
        Assert.Equal(content, await File.ReadAllTextAsync(path, Ct));
    }

    [Fact]
    public async Task Code_joins_one_daemon_and_a_name_in_use_keeps_the_code()
    {
        await _server.StartAsync();
        await _server.JoinAsync("homelab");
        var code = _server.CreateCode().Value;
        Assert.Equal(HttpStatusCode.Conflict, (await _server.EnrollAsync(code, "HomeLab")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _server.EnrollAsync(code, "<b>")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _server.EnrollAsync(code.ToLowerInvariant(), "laptop")).StatusCode);

        using var used = await _server.EnrollAsync(code, "third");
        Assert.Equal(HttpStatusCode.Unauthorized, used.StatusCode);
        Assert.Null((await used.Content.ReadFromJsonAsync<WebLinkEnrollResponse>(Ct))!.Token);
        Assert.Equal(["homelab", "laptop"], _server.Links.List().Select(daemon => daemon.Name));
    }

    [Fact]
    public async Task Expired_code_is_refused_and_a_new_code_replaces_an_open_one()
    {
        await _server.StartAsync();
        var first = _server.CreateCode().Value;
        var second = _server.CreateCode().Value;
        Assert.Equal(HttpStatusCode.Unauthorized, (await _server.EnrollAsync(first, "a")).StatusCode);
        _server.Time.Advance(DaemonEnrollment.Lifetime);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _server.EnrollAsync(second, "a")).StatusCode);
        Assert.Empty(_server.Links.List());
    }

    [Fact]
    public async Task Wrong_codes_lock_the_address_for_a_limited_time()
    {
        await _server.StartAsync();
        for (var i = 0; i < DaemonEnrollment.MaxFailures; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await _server.EnrollAsync("AAAA-AAAA", "a")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await _server.EnrollAsync(_server.CreateCode().Value, "a")).StatusCode);
        _server.Time.Advance(DaemonEnrollment.Lifetime);
        Assert.Equal(HttpStatusCode.OK, (await _server.EnrollAsync(_server.CreateCode().Value, "a")).StatusCode);
    }

    [Fact]
    public async Task Removed_daemon_loses_its_connection_and_its_token()
    {
        await _server.StartAsync();
        var token = await _server.JoinAsync("homelab");
        var daemon = await _server.ConnectAsync(token);
        Assert.Equal(DaemonState.Online, Assert.Single(_server.Links.List()).State);

        _server.Links.Remove("homelab");
        await daemon.ConnectionClosed.WaitAsync(WebServerFixture.Wait, Ct);
        Assert.Empty(_server.Links.List());
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => _server.ConnectAsync(token));
        Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
    }

    [Fact]
    public async Task Hub_needs_a_token()
    {
        await _server.StartAsync();
        await _server.JoinAsync("homelab");
        foreach (var token in new[] { "", "wrong" })
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await Assert.ThrowsAsync<HttpRequestException>(() => _server.ConnectAsync(token))).StatusCode);
    }

    [Theory]
    [InlineData(WebLinkContract.Version - 1, "daemon needs an update")]
    [InlineData(WebLinkContract.Version + 1, "web server needs an update")]
    public async Task Unknown_contract_version_is_refused_with_a_reason(int version, string reason)
    {
        await _server.StartAsync();
        var token = await _server.JoinAsync("homelab");
        var daemon = await _server.ConnectAsync(token, version);
        Assert.Equal(WebLinkStatuses.Refused, daemon.Accepted.Status);
        var row = Assert.Single(_server.Links.List());
        Assert.Equal(DaemonState.Incompatible, row.State);
        Assert.Contains(reason, row.Reason);
        Assert.Throws<ChatConnectionException>(() => _server.Links.Connect("homelab", new ChatObserver()));

        await _server.ConnectAsync(token);
        Assert.Equal(DaemonState.Online, Assert.Single(_server.Links.List()).State);
    }

    [Fact]
    public async Task Second_connection_with_the_same_token_replaces_the_first()
    {
        await _server.StartAsync();
        var token = await _server.JoinAsync("homelab");
        var first = await _server.ConnectAsync(token);
        var second = await _server.ConnectAsync(token);
        await first.ConnectionClosed.WaitAsync(WebServerFixture.Wait, Ct);

        // The late end of the first connection must not take the second one offline.
        second.Sessions = [new WebLinkSession("signalr/1", "One", 0)];
        Assert.Equal("One", Assert.Single(await _server.Links.ListSessionsAsync("homelab", Ct)).Title);
    }
}
