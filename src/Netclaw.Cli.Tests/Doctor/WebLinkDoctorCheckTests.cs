// -----------------------------------------------------------------------
// <copyright file="WebLinkDoctorCheckTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Net;
using Microsoft.Extensions.Configuration;
using Netclaw.Cli.Daemon;
using Netclaw.Cli.Doctor;
using Netclaw.Configuration;
using Netclaw.Tests.Utilities;
using Xunit;

namespace Netclaw.Cli.Tests.Doctor;

public sealed class WebLinkDoctorCheckTests : IDisposable
{
    private readonly DisposableTempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Theory]
    [InlineData("healthy", DoctorSeverity.Pass, "online")]
    [InlineData("connecting", DoctorSeverity.Pass, "connects")]
    [InlineData("disconnected", DoctorSeverity.Warning, "is down: the reason")]
    [InlineData("disabled", DoctorSeverity.Warning, "does not use it")]
    [InlineData("auth-failed", DoctorSeverity.Error, "stopped. the reason")]
    public async Task Reports_the_state_that_the_daemon_gives(string state, DoctorSeverity severity, string text)
    {
        var result = await RunAsync(Link(), () => FakeHttpMessageHandler.JsonResponse(new
        {
            build = new { version = "1", commitHash = "1", buildTimestamp = "1" },
            process = new { },
            persistence = new { provider = "Sqlite" },
            telemetry = new { channels = Array.Empty<object>() },
            connectors = new[] { new { key = "web-link:home", displayName = "Web", enabled = true, status = state, message = "the reason" } }
        }));

        Assert.Equal(severity, result.Severity);
        Assert.Contains(text, result.Message);
        Assert.Equal(state == "auth-failed", result.Remediation?.Contains("netclaw web join") == true);
    }

    [Fact]
    public async Task Worst_link_sets_the_severity_and_each_link_has_its_name()
    {
        var links = Link();
        foreach (var (key, value) in Link())
            links[key.Replace(":home:", ":work:", StringComparison.Ordinal)] = value;

        var result = await RunAsync(links, () => FakeHttpMessageHandler.JsonResponse(new
        {
            build = new { version = "1", commitHash = "1", buildTimestamp = "1" },
            process = new { },
            persistence = new { provider = "Sqlite" },
            telemetry = new { channels = Array.Empty<object>() },
            connectors = new[]
            {
                new { key = "web-link:work", displayName = "Web", enabled = true, status = "auth-failed", message = "the reason" },
                new { key = "web-link:home", displayName = "Web", enabled = true, status = "healthy", message = "" }
            }
        }));

        Assert.Equal(DoctorSeverity.Error, result.Severity);
        Assert.Contains("'home' to https://10.0.0.5:5443 is online", result.Message);
        Assert.Contains("'work' to https://10.0.0.5:5443 stopped. the reason", result.Message);
    }

    [Fact]
    public async Task Stopped_daemon_gives_an_unknown_state()
    {
        var result = await RunAsync(Link(), () => throw new HttpRequestException("refused"));

        Assert.Equal(DoctorSeverity.Pass, result.Severity);
        Assert.Contains("not known", result.Message);
    }

    [Theory]
    [InlineData("WebChannel:Links:home:Url", "http://10.0.0.8:8080", "WebChannel.Links.home.Url")]
    [InlineData("WebChannel:Links:home:Token", "", "WebChannel.Links.home.Token")]
    [InlineData("WebChannel:Links:home:AllowApprovals", "maybe", "AllowApprovals")]
    public async Task Invalid_link_names_the_setting_and_the_command(string key, string value, string expected)
    {
        var link = Link();
        link[key] = value;

        var result = await RunAsync(link, () => throw new InvalidOperationException("The check must not call the daemon."));

        Assert.Equal(DoctorSeverity.Error, result.Severity);
        Assert.Contains(expected, result.Message);
        Assert.Contains("netclaw web join", result.Remediation);
    }

    [Fact]
    public async Task Daemon_without_a_link_passes()
    {
        var result = await RunAsync([], () => throw new InvalidOperationException("The check must not call the daemon."));

        Assert.Equal(DoctorSeverity.Pass, result.Severity);
    }

    private static Dictionary<string, string?> Link() => new()
    {
        ["WebChannel:Links:home:Enabled"] = "true",
        ["WebChannel:Links:home:Url"] = "https://10.0.0.5:5443",
        ["WebChannel:Links:home:CertificateFingerprint"] = new string('A', 64),
        ["WebChannel:Links:home:Token"] = "secret"
    };

    private async Task<DoctorCheckResult> RunAsync(Dictionary<string, string?> settings, Func<HttpResponseMessage> respond)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var api = new DaemonApi(
            new FakeHttpClientFactory(_ => respond()), configuration, new NetclawPaths(_dir.Path),
            DaemonApiTestDependencies.CreateProofProtector(), TimeProvider.System);
        return await new WebLinkDoctorCheck(configuration, api).RunAsync(TestContext.Current.CancellationToken);
    }
}
