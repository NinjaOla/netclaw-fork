// -----------------------------------------------------------------------
// <copyright file="WebLinkDoctorCheck.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using Netclaw.Cli.Daemon;
using Netclaw.Configuration;

namespace Netclaw.Cli.Doctor;

/// <summary>
/// Reports an invalid link to the web chat server, and a link that is down or refused. Only the daemon
/// knows the state of the link, so the check asks it.
/// </summary>
public sealed class WebLinkDoctorCheck(IConfiguration configuration, DaemonApi daemonApi) : IDoctorCheck
{
    private const string CheckName = "Web Chat Link";
    private const string JoinAgain = "Select \"Add a daemon\" in the web chat page, and run the `netclaw web join` command that it shows. To stop the link, run `netclaw web leave`.";

    public async Task<DoctorCheckResult> RunAsync(CancellationToken cancellationToken = default)
    {
        WebChannelConfig config;
        try
        {
            config = WebChannelConfigValidator.Bind(configuration);
        }
        catch (InvalidOperationException ex)
        {
            return DoctorCheckResult.Error(CheckName, $"The WebChannel section is not valid: {ex.Message}", JoinAgain);
        }

        if (!config.Enabled)
            return DoctorCheckResult.Pass(CheckName, "No web chat server joined.");
        if (WebChannelConfigValidator.Validate(config) is { Count: > 0 } errors)
            return DoctorCheckResult.Error(CheckName, string.Join(' ', errors), JoinAgain);

        DaemonRuntimeStatus.Response? status;
        try
        {
            status = await daemonApi.GetStatusAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return DoctorCheckResult.Pass(
                CheckName, $"The link to {config.Url} is configured. The daemon did not answer, so its state is not known.");
        }

        var link = status?.Connectors.Find(connector => connector.Key == DaemonRuntimeStatus.WebLinkKey);
        return link?.Status switch
        {
            "healthy" => DoctorCheckResult.Pass(CheckName, $"The link to {config.Url} is online."),
            "connecting" => DoctorCheckResult.Pass(CheckName, $"The daemon connects to {config.Url} now."),
            "auth-failed" => DoctorCheckResult.Error(CheckName, $"The link to {config.Url} stopped. {link.Message}", JoinAgain),
            "disconnected" => DoctorCheckResult.Warning(
                CheckName,
                $"The link to {config.Url} is down: {link.Message}",
                "Make sure that the web server runs and that this host can reach it. The daemon tries again by itself."),
            _ => DoctorCheckResult.Warning(
                CheckName,
                $"The link to {config.Url} is configured, but the running daemon does not use it.",
                "Run `netclaw status` to see if the daemon rejected the configuration, then restart the daemon.")
        };
    }
}
