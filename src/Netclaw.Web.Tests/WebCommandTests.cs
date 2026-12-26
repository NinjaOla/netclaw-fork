// -----------------------------------------------------------------------
// <copyright file="WebCommandTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using Microsoft.Extensions.Configuration;
using Netclaw.Cli;
using Netclaw.Cli.Daemon;
using Netclaw.Configuration;
using Netclaw.Configuration.Secrets;
using Netclaw.Tests.Utilities;
using Xunit;

namespace Netclaw.Web.Tests;

/// <summary>Runs <c>netclaw web</c> against the real web server, and reads the result as the daemon does.</summary>
public sealed class WebCommandTests : IAsyncLifetime
{
    private readonly WebServerFixture _server = new();
    private readonly DisposableTempDir _home = new();
    private readonly NetclawPaths _paths;

    public WebCommandTests()
    {
        _paths = new NetclawPaths(_home.Path);
        _paths.EnsureDirectoriesExist();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private string Url => _server.DaemonUrl.GetLeftPart(UriPartial.Authority);

    public async ValueTask InitializeAsync() => await _server.StartAsync();

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        _home.Dispose();
    }

    [Theory]
    [InlineData("y", true)]
    [InlineData("", false)]
    public async Task Join_saves_a_link_that_the_daemon_accepts(string answer, bool allowApprovals)
    {
        // A different letter case in the file must not give a second key, which would stop the daemon.
        await File.WriteAllTextAsync(
            _paths.NetclawConfigPath, """{ "configVersion": 1, "webchannel": { "url": "https://old" }, "Session": { "MaxTurns": 7 } }""", Ct);

        var result = await JoinAsync($"{_server.CreateCode().Value.ToLowerInvariant()}\nhomelab\n{answer}\n");

        Assert.Equal((0, ""), (result.ExitCode, result.Error));
        var configuration = ReadAsDaemon();
        Assert.Null(WebChannelConfigValidator.Check(configuration));
        var link = WebChannelConfigValidator.Bind(configuration);
        Assert.True(link.Enabled);
        Assert.Equal(allowApprovals, link.AllowApprovals);
        Assert.Equal(Url, link.Url);
        Assert.Equal("7", configuration["Session:MaxTurns"]);

        // The daemon decrypts through a process-wide hook. The test decrypts directly, so it changes no other test.
        var token = SecretsProtection.CreateProtector(_paths).Unprotect(link.Token!.Value);
        Assert.DoesNotContain(token, await File.ReadAllTextAsync(_paths.NetclawConfigPath, Ct));
        Assert.DoesNotContain(token, await File.ReadAllTextAsync(_paths.SecretsPath, Ct));
        Assert.DoesNotContain(token, result.Output);
        var daemon = await _server.ConnectAsync(token);
        Assert.Equal("accepted", daemon.Accepted.Status);
    }

    [Theory]
    [InlineData("http://10.0.0.8:8080")]
    [InlineData("https://10.0.0.8:8443/daemon")]
    [InlineData("10.0.0.8:8443")]
    public async Task Join_refuses_an_unsafe_address_before_it_asks_for_the_code(string url)
    {
        var result = await RunAsync("", "web", "join", url, "--fingerprint", _server.Fingerprint);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("HTTPS URL", result.Error);
        Assert.DoesNotContain("code", result.Output);
        AssertNothingSaved();
    }

    [Fact]
    public async Task Join_does_not_send_the_code_to_a_server_with_another_certificate()
    {
        var code = _server.CreateCode().Value;

        var result = await RunAsync($"{code}\nhomelab\n\n", "web", "join", Url, "--fingerprint", new string('A', 64));

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(_server.Fingerprint, result.Error);
        Assert.Contains("The code was not sent.", result.Error);
        AssertNothingSaved();
        // The code still works, so the server did not get it.
        using var response = await _server.EnrollAsync(code, "homelab");
        Assert.True(response.IsSuccessStatusCode);
    }

    [Theory]
    [InlineData("WRNG-CODE", "homelab", "", "wrong, expired, or already used")]
    [InlineData(null, "bad name", "", "refused the name")]
    [InlineData(null, "taken", "", "already has a daemon")]
    [InlineData(null, "homelab", "maybe", "Answer y or n")]
    [InlineData("", "homelab", "", "code is required")]
    public async Task Refused_join_saves_nothing(string? code, string name, string approvals, string reason)
    {
        await _server.JoinAsync("taken");
        var valid = _server.CreateCode().Value;

        var result = await JoinAsync($"{code ?? valid}\n{name}\n{approvals}\n");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(reason, result.Error);
        AssertNothingSaved();
    }

    [Fact]
    public async Task Leave_disables_the_link_and_deletes_only_its_token()
    {
        await JoinAsync($"{_server.CreateCode().Value}\nhomelab\n\n");
        ConfigurationHasToken(expected: true);

        var result = await RunAsync("", "web", "leave");

        Assert.Equal((0, ""), (result.ExitCode, result.Error));
        ConfigurationHasToken(expected: false);
        Assert.Null(WebChannelConfigValidator.Check(ReadAsDaemon()));
        Assert.False(WebChannelConfigValidator.Bind(ReadAsDaemon()).Enabled);
    }

    [Fact]
    public async Task Leave_without_a_link_writes_no_file()
    {
        var result = await RunAsync("", "web", "leave");

        Assert.Equal(0, result.ExitCode);
        AssertNothingSaved();
    }

    [Theory]
    [InlineData("healthy", null, 0)]
    [InlineData("disconnected", "Connection refused", 1)]
    [InlineData("auth-failed", "Run `netclaw web join`.", 1)]
    public async Task Status_shows_the_state_that_the_daemon_reports(string state, string? reason, int exitCode)
    {
        await JoinAsync($"{_server.CreateCode().Value}\nhomelab\n\n");

        var result = await RunAsync("", ["web", "status"], _ => Task.FromResult<DaemonRuntimeStatus.Response?>(Status(state, reason)));

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Contains(state, result.Output);
        Assert.Contains(reason ?? Url, result.Output);
    }

    [Fact]
    public async Task Status_does_not_guess_when_the_daemon_is_stopped()
    {
        await JoinAsync($"{_server.CreateCode().Value}\nhomelab\n\n");

        var result = await RunAsync("", ["web", "status"], _ => throw new HttpRequestException("refused"));

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("unknown", result.Output);
        Assert.Contains("did not answer", result.Error);
    }

    private Task<Result> JoinAsync(string input)
        => RunAsync(input, "web", "join", Url, "--fingerprint", _server.Fingerprint);

    private Task<Result> RunAsync(string input, params string[] args)
        => RunAsync(input, args, _ => throw new InvalidOperationException("This command must not call the daemon."));

    private async Task<Result> RunAsync(
        string input, string[] args, Func<CancellationToken, Task<DaemonRuntimeStatus.Response?>> readStatus)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var cli = new CliContext(_paths, TimeProvider.System, new StringReader(input), output, error);
        var exitCode = await WebCommand.RunAsync(cli, args, readStatus, Ct);
        return new Result(exitCode, output.ToString(), error.ToString());
    }

    private IConfigurationRoot ReadAsDaemon() => new ConfigurationBuilder().AddNetclawDaemonSources(_paths).Build();

    private void ConfigurationHasToken(bool expected)
        => Assert.Equal(expected, !WebChannelConfigValidator.Bind(ReadAsDaemon()).Token.IsNullOrEmpty());

    private void AssertNothingSaved()
    {
        Assert.False(File.Exists(_paths.NetclawConfigPath));
        Assert.False(File.Exists(_paths.SecretsPath));
    }

    private static DaemonRuntimeStatus.Response Status(string state, string? reason) => new()
    {
        Build = new DaemonRuntimeStatus.Build { Version = "1", CommitHash = "1", BuildTimestamp = "1" },
        Process = new DaemonRuntimeStatus.Process(),
        Persistence = new DaemonRuntimeStatus.Persistence { Provider = "Sqlite" },
        Telemetry = new DaemonRuntimeStatus.Telemetry { Channels = [] },
        Connectors =
        [
            new DaemonRuntimeStatus.Connector { Key = DaemonRuntimeStatus.WebLinkKey, DisplayName = "Web", Enabled = true, Status = state, Message = reason }
        ]
    };

    private sealed record Result(int ExitCode, string Output, string Error);
}
