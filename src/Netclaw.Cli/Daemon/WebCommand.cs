// -----------------------------------------------------------------------
// <copyright file="WebCommand.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Netclaw.Actors.Protocol;
using Netclaw.Cli.Config;
using Netclaw.Configuration;

namespace Netclaw.Cli.Daemon;

/// <summary>
/// Handles <c>netclaw web</c>: joins this daemon to a standalone web chat server, leaves it, and shows the
/// link. Join and leave change only the files; the config watcher of a running daemon applies them.
/// </summary>
internal static class WebCommand
{
    private const int MaximumResponseBytes = 4 * 1024;
    private const string EnvironmentPrefix = "NETCLAW_" + WebChannelConfig.SectionName + "__";
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);

    public static async Task<int> RunAsync(
        CliContext cli,
        string[] args,
        Func<CancellationToken, Task<DaemonRuntimeStatus.Response?>> readDaemonStatus,
        CancellationToken cancellationToken)
    {
        switch (args.Length > 1 ? args[1] : null)
        {
            case "join":
                return await JoinAsync(cli, args, cancellationToken);
            case "leave" when args.Length == 2:
                return Leave(cli);
            case "status" when args.Length == 2:
                return await StatusAsync(cli, readDaemonStatus, cancellationToken);
            default:
                WriteHelp(cli.Error);
                return 1;
        }
    }

    public static void WriteHelp(TextWriter output)
    {
        output.WriteLine("Usage: netclaw web <subcommand>");
        output.WriteLine();
        output.WriteLine("Subcommands:");
        output.WriteLine("  join <https-url> --fingerprint <sha256>  Join this daemon to a web chat server");
        output.WriteLine("  leave                                    Close the link and delete its token");
        output.WriteLine("  status                                   Show the link to the web chat server");
        output.WriteLine();
        output.WriteLine("To join, select \"Add a daemon\" in the web chat page. The page shows the complete");
        output.WriteLine("command and a one-time code. The command asks for the code.");
    }

    private static async Task<int> JoinAsync(CliContext cli, string[] args, CancellationToken cancellationToken)
    {
        if (args is not [_, _, var urlText, "--fingerprint", var fingerprint])
        {
            cli.Error.WriteLine("Usage: netclaw web join <https-url> --fingerprint <sha256>");
            return 1;
        }

        if (!WebChannelConfigValidator.TryParseUrl(urlText, out var url))
            return Fail(cli, "The web server address must be an HTTPS URL without a path, for example https://10.0.0.5:5443.");
        if (!WebChannelConfigValidator.IsFingerprint(fingerprint))
            return Fail(cli, "The fingerprint must have 64 hexadecimal digits. Copy the command from the web chat page.");

        // Read the file before the code is used, so a file that cannot be changed does not waste it.
        var config = ConfigFileHelper.LoadJsonDict(cli.Paths.NetclawConfigPath);

        cli.Output.Write("Join code (XXXX-XXXX): ");
        var code = await ReadAsync(cli, cancellationToken);
        if (code.Length == 0)
            return Fail(cli, "The join code is required.");

        cli.Output.Write($"Name of this daemon in the page [{Environment.MachineName}]: ");
        var name = await ReadAsync(cli, cancellationToken);
        if (name.Length == 0)
            name = Environment.MachineName;

        cli.Output.WriteLine("The page can also answer approval prompts. A person who can open the page, or who");
        cli.Output.WriteLine("controls the web server, can then permit tools on this host.");
        cli.Output.Write("Permit approvals from the page? [y/N]: ");
        bool allowApprovals;
        switch ((await ReadAsync(cli, cancellationToken)).ToLowerInvariant())
        {
            case "y" or "yes":
                allowApprovals = true;
                break;
            case "" or "n" or "no":
                allowApprovals = false;
                break;
            default:
                return Fail(cli, "Answer y or n.");
        }

        var token = await EnrollAsync(cli, url, fingerprint, new WebLinkEnrollRequest(code, name), cancellationToken);
        if (token is null)
            return 1;

        // The daemon reloads after a change of netclaw.json, so the token must be in place first.
        ConfigFileHelper.UpdateSecretsFile(cli.Paths, (secrets, _) =>
        {
            Set(Section(secrets), nameof(WebChannelConfig.Token), token);
            return true;
        }, cancellationToken: cancellationToken);
        var section = Section(config);
        Set(section, nameof(WebChannelConfig.Enabled), true);
        Set(section, nameof(WebChannelConfig.Url), url.GetLeftPart(UriPartial.Authority));
        Set(section, nameof(WebChannelConfig.CertificateFingerprint), fingerprint);
        Set(section, nameof(WebChannelConfig.AllowApprovals), allowApprovals);
        ConfigFileHelper.WriteConfigFile(cli.Paths.NetclawConfigPath, config);

        if (WebChannelConfigValidator.Check(ReadEffective(cli.Paths)) is { } problem)
            return Fail(cli, $"The daemon does not accept the saved link. {problem}");

        cli.Output.WriteLine();
        cli.Output.WriteLine($"Joined {url.GetLeftPart(UriPartial.Authority)} as '{name}'.");
        cli.Output.WriteLine($"Approvals from the page: {(allowApprovals ? "permitted" : "denied")}");
        cli.Output.WriteLine($"{ConfigFileHelper.DaemonAppliesChange} Run `netclaw web status` to see the link.");
        WarnAboutEnvironment(cli);
        return 0;
    }

    private static async Task<string?> EnrollAsync(
        CliContext cli, Uri url, string fingerprint, WebLinkEnrollRequest body, CancellationToken cancellationToken)
    {
        string? refusedCertificate = null;
        using var handler = WebLinkTls.CreateHandler(WebLinkTls.Pin(fingerprint, reason => refusedCertificate = reason));
        using var client = new HttpClient(handler)
        {
            Timeout = RequestTimeout,
            MaxResponseContentBufferSize = MaximumResponseBytes
        };

        try
        {
            using var response = await client.PostAsJsonAsync(new Uri(url, WebLinkContract.EnrollPath), body, cancellationToken);
            if (response.StatusCode == HttpStatusCode.OK)
            {
                var result = await response.Content.ReadFromJsonAsync<WebLinkEnrollResponse>(cancellationToken);
                if (!string.IsNullOrWhiteSpace(result?.Token))
                    return result.Token;

                Fail(cli, "The web server sent no token.");
                return null;
            }

            Fail(cli, response.StatusCode switch
            {
                HttpStatusCode.BadRequest =>
                    "The web server refused the name. Use 1 to 64 letters, digits, '.', '_', or '-'. Start with a letter or a digit. The code is still valid.",
                HttpStatusCode.Unauthorized =>
                    "The code is wrong, expired, or already used. Select \"Add a daemon\" in the page for a new code.",
                HttpStatusCode.Conflict =>
                    $"The web server already has a daemon with the name '{body.Name}'. Use a different name, or remove that daemon in the page. The code is still valid.",
                HttpStatusCode.TooManyRequests =>
                    "The web server refuses this address after too many wrong codes. Try again in 10 minutes.",
                _ => $"The web server answered with HTTP {(int)response.StatusCode}. Make sure that the address is its daemon listener."
            });
        }
        catch (HttpRequestException ex)
        {
            Fail(cli, refusedCertificate is null
                ? $"Could not connect to {url.GetLeftPart(UriPartial.Authority)}: {ex.Message}"
                : $"{refusedCertificate} The code was not sent.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Fail(cli, $"{url.GetLeftPart(UriPartial.Authority)} did not answer in {RequestTimeout.TotalSeconds:0} seconds.");
        }
        catch (JsonException)
        {
            Fail(cli, "The web server sent an answer that is not valid JSON.");
        }

        return null;
    }

    private static int Leave(CliContext cli)
    {
        var config = ConfigFileHelper.LoadJsonDict(cli.Paths.NetclawConfigPath);
        var hasLink = ConfigFileHelper.GetSectionOrNull(config, ConfigFileHelper.ResolveName(config.Keys, WebChannelConfig.SectionName)) is not null;
        if (hasLink)
        {
            // Disable first. An enabled link without a token would stop the next start of the daemon.
            Set(Section(config), nameof(WebChannelConfig.Enabled), false);
            ConfigFileHelper.WriteConfigFile(cli.Paths.NetclawConfigPath, config);
        }

        var hadToken = File.Exists(cli.Paths.SecretsPath) && ConfigFileHelper.UpdateSecretsFile(cli.Paths, (secrets, _) =>
        {
            var section = Section(secrets);
            var removed = section.Remove(ConfigFileHelper.ResolveName(section.Keys, nameof(WebChannelConfig.Token)));
            if (section.Count == 0)
                secrets.Remove(ConfigFileHelper.ResolveName(secrets.Keys, WebChannelConfig.SectionName));
            return (removed, removed);
        });

        if (!hasLink && !hadToken)
            cli.Output.WriteLine("This daemon has no link to a web chat server.");
        else
        {
            cli.Output.WriteLine($"The link is off, and its token is deleted. {ConfigFileHelper.DaemonAppliesChange}");
            cli.Output.WriteLine("The web chat page still lists this daemon. Select \"Remove\" there to delete the entry.");
        }

        if (!WebChannelConfigValidator.Bind(ReadEffective(cli.Paths)).Enabled)
            return 0;

        WarnAboutEnvironment(cli);
        return Fail(cli, "The link is still on, because an environment variable enables it.");
    }

    private static async Task<int> StatusAsync(
        CliContext cli,
        Func<CancellationToken, Task<DaemonRuntimeStatus.Response?>> readDaemonStatus,
        CancellationToken cancellationToken)
    {
        var configuration = ReadEffective(cli.Paths);
        var config = WebChannelConfigValidator.Bind(configuration);
        if (!config.Enabled)
        {
            cli.Output.WriteLine("This daemon has no link to a web chat server. To join one, select \"Add a daemon\" in the web chat page.");
            return 0;
        }

        cli.Output.WriteLine($"server:      {config.Url}");
        cli.Output.WriteLine($"fingerprint: {config.CertificateFingerprint}");
        cli.Output.WriteLine($"approvals:   {(config.AllowApprovals ? "permitted" : "denied")}");
        if (WebChannelConfigValidator.Check(configuration) is { } problem)
            return Fail(cli, problem);

        DaemonRuntimeStatus.Response? status;
        try
        {
            status = await readDaemonStatus(cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            cli.Output.WriteLine("link:        unknown");
            return Fail(cli, $"The daemon did not answer: {ex.Message}");
        }

        var link = status?.Connectors.Find(connector => connector.Key == DaemonRuntimeStatus.WebLinkKey);
        cli.Output.WriteLine($"link:        {link?.Status ?? "unknown"}");
        if (link is null)
            return Fail(cli, "The daemon does not report a web chat link. Update the daemon.");
        if (link.Message is { } message)
            cli.Output.WriteLine($"reason:      {message}");
        return link.Status == "healthy" ? 0 : 1;
    }

    private static async Task<string> ReadAsync(CliContext cli, CancellationToken cancellationToken)
        => (await cli.Input.ReadLineAsync(cancellationToken))?.Trim() ?? string.Empty;

    private static Dictionary<string, object> Section(Dictionary<string, object> root)
        => ConfigFileHelper.GetOrCreateSection(root, ConfigFileHelper.ResolveName(root.Keys, WebChannelConfig.SectionName));

    private static void Set(Dictionary<string, object> section, string key, object value)
        => section[ConfigFileHelper.ResolveName(section.Keys, key)] = value;

    /// <summary>The values that the daemon gets: both files and the environment.</summary>
    private static IConfiguration ReadEffective(NetclawPaths paths)
        => new ConfigurationBuilder().AddNetclawDaemonSources(paths).Build();

    private static void WarnAboutEnvironment(CliContext cli)
    {
        foreach (var name in Environment.GetEnvironmentVariables().Keys.OfType<string>()
                     .Where(name => name.StartsWith(EnvironmentPrefix, StringComparison.OrdinalIgnoreCase)))
            cli.Error.WriteLine($"warning: The environment variable {name} replaces the saved value.");
    }

    private static int Fail(CliContext cli, string message)
    {
        cli.Error.WriteLine($"error: {message}");
        return 1;
    }
}
