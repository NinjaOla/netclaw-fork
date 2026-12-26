// -----------------------------------------------------------------------
// <copyright file="WebLinkDoctorCheck.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using Netclaw.Cli.Daemon;
using Netclaw.Configuration;

namespace Netclaw.Cli.Doctor;

/// <summary>
/// Reports an invalid link to a web chat server, and a link that is down or refused. Only the daemon
/// knows the state of a link, so the check asks it.
/// </summary>
public sealed class WebLinkDoctorCheck(IConfiguration configuration, DaemonApi daemonApi) : IDoctorCheck
{
    private const string CheckName = "Web Chat Link";
    private const string JoinAgain = "Select \"Add a daemon\" in the web chat page, and run the `netclaw web join` command that it shows. To stop a link, run `netclaw web leave <name>`.";

    public async Task<DoctorCheckResult> RunAsync(CancellationToken cancellationToken = default)
    {
        if (WebChannelConfigValidator.Check(configuration) is { } error)
            return DoctorCheckResult.Error(CheckName, error, JoinAgain);

        var links = WebChannelConfigValidator.Bind(configuration).EnabledLinks();
        if (links.Count == 0)
            return DoctorCheckResult.Pass(CheckName, "No web chat server joined.");

        DaemonRuntimeStatus.Response? status;
        try
        {
            status = await daemonApi.GetStatusAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            var names = string.Join(", ", links.Select(link => $"'{link.Name}'"));
            return DoctorCheckResult.Pass(
                CheckName, $"Configured links: {names}. The daemon did not answer, so their state is not known.");
        }

        // One result has one severity. The worst link sets it, and the text names each link.
        var results = links.Select(link => Describe(link, status)).ToList();
        return new DoctorCheckResult(
            CheckName,
            results.Max(result => result.Severity),
            string.Join(' ', results.Select(result => result.Message)),
            results.Select(result => result.Remediation).OfType<string>().Distinct().ToList() is { Count: > 0 } steps
                ? string.Join(' ', steps)
                : null);
    }

    private static DoctorCheckResult Describe(NamedWebLink link, DaemonRuntimeStatus.Response? status)
    {
        var target = $"The link '{link.Name}' to {link.Config.Url}";
        var connector = status?.Connectors.Find(connector => connector.Key == DaemonRuntimeStatus.WebLinkKey(link.Name));
        return connector?.Status switch
        {
            "healthy" => DoctorCheckResult.Pass(CheckName, $"{target} is online."),
            "connecting" => DoctorCheckResult.Pass(CheckName, $"{target} connects now."),
            "auth-failed" => DoctorCheckResult.Error(CheckName, $"{target} stopped. {connector.Message}", JoinAgain),
            "disconnected" => DoctorCheckResult.Warning(
                CheckName,
                $"{target} is down: {connector.Message}",
                "Make sure that the web server runs and that this host can reach it. The daemon tries again by itself."),
            _ => DoctorCheckResult.Warning(
                CheckName,
                $"{target} is configured, but the running daemon does not use it.",
                "Run `netclaw status` to see if the daemon rejected the configuration, then restart the daemon.")
        };
    }
}
