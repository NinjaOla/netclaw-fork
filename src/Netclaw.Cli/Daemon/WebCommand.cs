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
/// Handles <c>netclaw web</c>: joins this daemon to standalone web chat servers, leaves one, and shows the
/// links. Join and leave change only the files; the config watcher of a running daemon applies them.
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
            case "leave" when args.Length is 2 or 3:
                return Leave(cli, args.Length == 3 ? args[2] : null);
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
        output.WriteLine("  leave [name]                             Close a link and delete its token");
        output.WriteLine("  status                                   Show the links to the web chat servers");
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
        var before = ReadEffective(cli.Paths);
        if (WebChannelConfigValidator.Check(before) is { } broken)
            return Fail(cli, $"The present web chat links are not valid. {broken}");
        var links = WebChannelConfigValidator.Bind(before).EnabledLinks();
        var address = url.GetLeftPart(UriPartial.Authority);

        cli.Output.Write("Join code (XXXX-XXXX): ");
        var code = await ReadAsync(cli, cancellationToken);
        if (code.Length == 0)
            return Fail(cli, "The join code is required.");

        cli.Output.Write($"Name of this daemon in the page [{Environment.MachineName}]: ");
        var name = await ReadAsync(cli, cancellationToken);
        if (name.Length == 0)
            name = Environment.MachineName;

        var defaultLinkName = DefaultLinkName(links, address);
        cli.Output.Write($"Name of this web server on the daemon, for example home or work [{defaultLinkName}]: ");
        var linkName = await ReadAsync(cli, cancellationToken);
        if (linkName.Length == 0)
            linkName = defaultLinkName;
        if (!WebChannelConfigValidator.IsLinkName(linkName))
            return Fail(cli, $"'{linkName}' is not a valid name. {WebChannelConfigValidator.NameRule}");
        if (links.FirstOrDefault(link => link.Name == linkName) is { } used && !IsSameServer(used, address))
            return Fail(cli, $"The link '{linkName}' goes to {used.Config.Url}. Use a different name, or run `netclaw web leave {linkName}` first. The code is still valid.");

        cli.Output.WriteLine("The page can also answer approval prompts. A person who can open the page, or who");
        cli.Output.WriteLine("controls the web server, can then permit tools on this host.");
        cli.Output.Write("Permit approvals from the page? [y/N]: ");
        if (await ReadConsentAsync(cli, cancellationToken) is not { } allowApprovals)
            return Fail(cli, "Answer y or n.");

        cli.Output.WriteLine("The page can also change settings of this daemon, for example its models and limits, and");
        cli.Output.WriteLine("the prompt files of the agent. It cannot read secrets or change tool permissions or this link.");
        cli.Output.Write("Permit configuration from the page? [y/N]: ");
        if (await ReadConsentAsync(cli, cancellationToken) is not { } allowConfiguration)
            return Fail(cli, "Answer y or n.");

        cli.Output.WriteLine("The page shows the chats that start in it. It can also show all other local chats of this");
        cli.Output.WriteLine("daemon, for example those of the terminal and of other web servers.");
        cli.Output.Write("Show all local chats in the page? [y/N]: ");
        if (await ReadConsentAsync(cli, cancellationToken) is not { } allowLocalChats)
            return Fail(cli, "Answer y or n.");

        var allowProviders = false;
        var allowHostSettings = false;
        if (allowConfiguration)
        {
            cli.Output.WriteLine("The configuration page can also change the model providers and set their API keys. It cannot");
            cli.Output.WriteLine("read a stored key. A person who controls the web server can then send your chats to another model.");
            cli.Output.Write("Permit provider changes from the page? [y/N]: ");
            if (await ReadConsentAsync(cli, cancellationToken) is not { } providers)
                return Fail(cli, "Answer y or n.");
            allowProviders = providers;

            cli.Output.WriteLine("The configuration page can also change the security, the tools, the MCP servers, and the access of");
            cli.Output.WriteLine("the channels. A person who controls the web server can then run commands on this host.");
            cli.Output.Write("Permit host settings from the page? [y/N]: ");
            if (await ReadConsentAsync(cli, cancellationToken) is not { } hostSettings)
                return Fail(cli, "Answer y or n.");
            allowHostSettings = hostSettings;
        }

        var token = await EnrollAsync(cli, url, fingerprint, new WebLinkEnrollRequest(code, name), cancellationToken);
        if (token is null)
            return 1;

        // The daemon reloads after a change of netclaw.json, so the token must be in place first.
        ConfigFileHelper.UpdateSecretsFile(cli.Paths, (secrets, _) =>
        {
            Set(LinkSection(secrets, linkName), nameof(WebLinkConfig.Token), token);
            return true;
        }, cancellationToken: cancellationToken);
        var section = LinkSection(config, linkName);
        Set(section, nameof(WebLinkConfig.Enabled), true);
        Set(section, nameof(WebLinkConfig.Url), address);
        Set(section, nameof(WebLinkConfig.CertificateFingerprint), fingerprint);
        Set(section, nameof(WebLinkConfig.AllowApprovals), allowApprovals);
        Set(section, nameof(WebLinkConfig.AllowConfiguration), allowConfiguration);
        Set(section, nameof(WebLinkConfig.AllowProviders), allowProviders);
        Set(section, nameof(WebLinkConfig.AllowHostSettings), allowHostSettings);
        Set(section, nameof(WebLinkConfig.AllowLocalChats), allowLocalChats);
        ConfigFileHelper.WriteConfigFile(cli.Paths.NetclawConfigPath, config);

        if (WebChannelConfigValidator.Check(ReadEffective(cli.Paths)) is { } problem)
            return Fail(cli, $"The daemon does not accept the saved link. {problem}");

        cli.Output.WriteLine();
        cli.Output.WriteLine($"Joined {address} as '{name}'. The link has the name '{linkName}'.");
        cli.Output.WriteLine($"Approvals from the page: {Describe(allowApprovals)}");
        cli.Output.WriteLine($"Configuration from the page: {Describe(allowConfiguration)}");
        cli.Output.WriteLine($"Provider changes from the page: {Describe(allowProviders)}");
        cli.Output.WriteLine($"Host settings from the page: {Describe(allowHostSettings)}");
        cli.Output.WriteLine($"All local chats in the page: {Describe(allowLocalChats)}");
        // The join does not ask, because the default is on. It keeps the value of a link that it replaces.
        var allowAttachments = WebChannelConfigValidator.Bind(ReadEffective(cli.Paths)).Links[linkName].AllowAttachments;
        cli.Output.WriteLine($"Files to and from the page: {Describe(allowAttachments)}");
        cli.Output.WriteLine($"{ConfigFileHelper.DaemonAppliesChange} Run `netclaw web status` to see the links.");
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

    private static int Leave(CliContext cli, string? name)
    {
        var config = ConfigFileHelper.LoadJsonDict(cli.Paths.NetclawConfigPath);
        // A token can remain without a link when an earlier leave stopped in the middle.
        var names = LinkNames(config)
            .Union(LinkNames(ConfigFileHelper.LoadJsonDict(cli.Paths.SecretsPath, readOnly: true)), StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.Ordinal)
            .ToList();
        if (names.Count == 0 && name is null)
        {
            cli.Output.WriteLine("This daemon has no link to a web chat server.");
            return FailIfStillOn(cli, name);
        }

        if (name is null && names.Count > 1)
            return Fail(cli, $"This daemon has several links: {string.Join(", ", names)}. Run `netclaw web leave <name>`.");
        name ??= names[0];
        if (!names.Contains(name, StringComparer.OrdinalIgnoreCase))
            return Fail(cli, $"This daemon has no link '{name}'. Its links: {(names.Count == 0 ? "none" : string.Join(", ", names))}.");

        // Remove the link first. An enabled link without a token would stop the next start of the daemon.
        if (RemoveLink(config, name))
            ConfigFileHelper.WriteConfigFile(cli.Paths.NetclawConfigPath, config);
        if (File.Exists(cli.Paths.SecretsPath))
            ConfigFileHelper.UpdateSecretsFile(cli.Paths, (secrets, _) => RemoveLink(secrets, name));

        cli.Output.WriteLine($"The link '{name}' is off, and its token is deleted. {ConfigFileHelper.DaemonAppliesChange}");
        cli.Output.WriteLine("The web chat page still lists this daemon. Select \"Remove\" there to delete the entry.");
        return FailIfStillOn(cli, name);
    }

    /// <param name="cli">The command context.</param>
    /// <param name="name">The link that must be off, or null for each link.</param>
    private static int FailIfStillOn(CliContext cli, string? name)
    {
        var configuration = ReadEffective(cli.Paths);
        if (WebChannelConfigValidator.Check(configuration) is { } problem)
            return Fail(cli, $"The remaining web chat links are not valid. {problem}");
        if (!WebChannelConfigValidator.Bind(configuration).EnabledLinks()
                .Any(link => name is null || string.Equals(link.Name, name, StringComparison.OrdinalIgnoreCase)))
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
        if (WebChannelConfigValidator.Check(configuration) is { } problem)
            return Fail(cli, problem);
        var links = WebChannelConfigValidator.Bind(configuration).EnabledLinks();
        if (links.Count == 0)
        {
            cli.Output.WriteLine("This daemon has no link to a web chat server. To join one, select \"Add a daemon\" in the web chat page.");
            return 0;
        }

        DaemonRuntimeStatus.Response? status = null;
        string? failure = null;
        try
        {
            status = await readDaemonStatus(cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            failure = $"The daemon did not answer: {ex.Message}";
        }

        var healthy = true;
        foreach (var link in links)
        {
            var connector = status?.Connectors.Find(connector => connector.Key == DaemonRuntimeStatus.WebLinkKey(link.Name));
            healthy &= connector?.Status == "healthy";
            cli.Output.WriteLine($"{link.Name}:");
            cli.Output.WriteLine($"  server:      {link.Config.Url}");
            cli.Output.WriteLine($"  fingerprint: {link.Config.CertificateFingerprint}");
            cli.Output.WriteLine($"  approvals:   {Describe(link.Config.AllowApprovals)}");
            cli.Output.WriteLine($"  settings:    {Describe(link.Config.AllowConfiguration)}");
            cli.Output.WriteLine($"  providers:   {Describe(link.Config is { AllowConfiguration: true, AllowProviders: true })}");
            cli.Output.WriteLine($"  host:        {Describe(link.Config is { AllowConfiguration: true, AllowHostSettings: true })}");
            cli.Output.WriteLine($"  local chats: {Describe(link.Config.AllowLocalChats)}");
            cli.Output.WriteLine($"  attachments: {Describe(link.Config.AllowAttachments)}");
            cli.Output.WriteLine($"  link:        {connector?.Status ?? "unknown"}");
            if (connector?.Message is { } message)
                cli.Output.WriteLine($"  reason:      {message}");
            else if (connector is null && failure is null)
                cli.Output.WriteLine("  reason:      The running daemon does not report this link. Restart or update the daemon.");
        }

        if (failure is not null)
            return Fail(cli, failure);
        return healthy ? 0 : 1;
    }

    /// <summary>A second join to the same server replaces its link. Each other server gets a new link.</summary>
    private static string DefaultLinkName(IReadOnlyList<NamedWebLink> links, string address)
    {
        if (links.FirstOrDefault(link => IsSameServer(link, address)) is { } same)
            return same.Name;

        const string first = "web";
        return Enumerable.Range(1, links.Count + 1)
            .Select(number => number == 1 ? first : $"{first}-{number}")
            .First(candidate => links.All(link => link.Name != candidate));
    }

    private static bool IsSameServer(NamedWebLink link, string address)
        => WebChannelConfigValidator.TryParseUrl(link.Config.Url, out var url)
           && string.Equals(url.GetLeftPart(UriPartial.Authority), address, StringComparison.OrdinalIgnoreCase);

    private static string Describe(bool permitted) => permitted ? "permitted" : "denied";

    /// <summary>Returns null for an answer that is not yes or no. An empty answer is no.</summary>
    private static async Task<bool?> ReadConsentAsync(CliContext cli, CancellationToken cancellationToken)
        => (await ReadAsync(cli, cancellationToken)).ToLowerInvariant() switch
        {
            "y" or "yes" => true,
            "" or "n" or "no" => false,
            _ => null
        };

    private static async Task<string> ReadAsync(CliContext cli, CancellationToken cancellationToken)
        => (await cli.Input.ReadLineAsync(cancellationToken))?.Trim() ?? string.Empty;

    private static Dictionary<string, object> LinkSection(Dictionary<string, object> root, string name)
        => GetOrCreate(GetOrCreate(GetOrCreate(root, WebChannelConfig.SectionName), nameof(WebChannelConfig.Links)), name);

    private static Dictionary<string, object> GetOrCreate(Dictionary<string, object> parent, string name)
        => ConfigFileHelper.GetOrCreateSection(parent, ConfigFileHelper.ResolveName(parent.Keys, name));

    private static Dictionary<string, object>? GetOrNull(Dictionary<string, object>? parent, string name)
        => parent is null ? null : ConfigFileHelper.GetSectionOrNull(parent, ConfigFileHelper.ResolveName(parent.Keys, name));

    private static IEnumerable<string> LinkNames(Dictionary<string, object> root)
        => GetOrNull(GetOrNull(root, WebChannelConfig.SectionName), nameof(WebChannelConfig.Links))?.Keys ?? Enumerable.Empty<string>();

    /// <summary>Removes the link, and each section that is then empty. Returns false when the file has no such link.</summary>
    private static bool RemoveLink(Dictionary<string, object> root, string name)
    {
        var channel = GetOrNull(root, WebChannelConfig.SectionName);
        var links = GetOrNull(channel, nameof(WebChannelConfig.Links));
        if (links?.Remove(ConfigFileHelper.ResolveName(links.Keys, name)) != true)
            return false;

        if (links.Count == 0)
            channel!.Remove(ConfigFileHelper.ResolveName(channel.Keys, nameof(WebChannelConfig.Links)));
        if (channel!.Count == 0)
            root.Remove(ConfigFileHelper.ResolveName(root.Keys, WebChannelConfig.SectionName));
        return true;
    }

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
