// -----------------------------------------------------------------------
// <copyright file="WebChannelConfig.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Configuration;

namespace Netclaw.Configuration;

/// <summary>
/// The outbound links to standalone web chat servers. Bound from the <c>WebChannel</c> section.
/// <c>netclaw web join</c> writes them.
/// </summary>
public sealed class WebChannelConfig
{
    public const string SectionName = "WebChannel";

    /// <summary>The links by name. The name is a part of the sender and of the chat IDs of the link.</summary>
    public Dictionary<string, WebLinkConfig> Links { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<NamedWebLink> EnabledLinks()
        => Links.Where(link => link.Value is { Enabled: true })
            .Select(link => new NamedWebLink(link.Key, link.Value))
            .OrderBy(link => link.Name, StringComparer.Ordinal)
            .ToList();
}

/// <summary>One link with its name.</summary>
public sealed record NamedWebLink(string Name, WebLinkConfig Config)
{
    /// <summary>The full name of a setting of this link, for a message to the operator.</summary>
    public string Setting(string property)
        => $"{WebChannelConfig.SectionName}.{nameof(WebChannelConfig.Links)}.{Name}.{property}";
}

/// <summary>The link to one web chat server.</summary>
public sealed class WebLinkConfig
{
    /// <summary>The web server gets Operator authority through the link, so the default is off.</summary>
    public bool Enabled { get; set; }

    /// <summary>The daemon listener of the web server, for example <c>https://10.0.0.5:5443</c>.</summary>
    public string? Url { get; set; }

    /// <summary>SHA-256 of the web server certificate, as 64 hexadecimal digits. No other certificate is accepted.</summary>
    public string? CertificateFingerprint { get; set; }

    /// <summary>The credential of this daemon. Stored in <c>secrets.json</c>.</summary>
    public SensitiveString? Token { get; set; }

    /// <summary>Permits the web server to answer approval prompts of its own chats.</summary>
    public bool AllowApprovals { get; set; }

    /// <summary>Permits the web server to read and change the settings that the schema opens with <c>x-web-editable</c>.</summary>
    public bool AllowConfiguration { get; set; }

    /// <summary>
    /// Permits the web server to change the model providers and to set their API keys. It also needs
    /// <see cref="AllowConfiguration"/>. The server can then send all chats of this daemon to another model server.
    /// </summary>
    public bool AllowProviders { get; set; }

    /// <summary>
    /// Permits the web server to change the settings that can give control of this host, for example MCP servers and tool
    /// permissions. It also needs <see cref="AllowConfiguration"/>. No permission opens the links themselves.
    /// </summary>
    public bool AllowHostSettings { get; set; }

    /// <summary>
    /// Permits the web server to list and open all local chats: those of the terminal and of the other links.
    /// Without it, the server has only the chats that started through this link.
    /// </summary>
    public bool AllowLocalChats { get; set; }

    /// <summary>
    /// Permits the page to send files to its chats, and to read files that the agent attached there. This is the only
    /// permission that is on by default. The attachment policy of the Personal audience still applies.
    /// </summary>
    public bool AllowAttachments { get; set; } = true;
}

/// <summary>Daemon startup, the config watcher, and the CLI use these rules, so no caller can save a value that startup refuses.</summary>
public static class WebChannelConfigValidator
{
    private const int FingerprintLength = 64;
    private const int MaximumNameLength = 32;

    public const string NameRule = "Use 1 to 32 lowercase letters, digits, or '-'. Start with a letter or a digit.";

    /// <summary>Returns the error text, or null when the section is valid.</summary>
    public static string? Check(IConfiguration configuration)
    {
        if (FindSettingOutsideLinks(configuration) is { } setting)
        {
            return $"{WebChannelConfig.SectionName}.{setting} is not a setting. Each link has a name: WebChannel.Links.<name>.{setting}. "
                   + "Remove WebChannel from netclaw.json and secrets.json, then run `netclaw web join`.";
        }

        try
        {
            var errors = Validate(Bind(configuration));
            return errors.Count == 0 ? null : string.Join(' ', errors);
        }
        catch (InvalidOperationException ex)
        {
            return $"The {WebChannelConfig.SectionName} section is not valid: {ex.Message}";
        }
    }

    // The binder ignores an unknown key. A link in the shape without a name would then stop without a reason.
    private static string? FindSettingOutsideLinks(IConfiguration configuration)
        => configuration.GetSection(WebChannelConfig.SectionName).GetChildren()
            .Select(child => child.Key)
            .FirstOrDefault(key => !string.Equals(key, nameof(WebChannelConfig.Links), StringComparison.OrdinalIgnoreCase));

    /// <exception cref="InvalidOperationException">A value has the wrong type. <see cref="Check"/> gives this as text.</exception>
    public static WebChannelConfig Bind(IConfiguration configuration)
    {
        // The binder drops a dictionary entry that it cannot read. A bad value must not remove the link in silence,
        // so each link is bound by itself.
        var config = new WebChannelConfig();
        var links = configuration.GetSection(WebChannelConfig.SectionName).GetSection(nameof(WebChannelConfig.Links));
        foreach (var link in links.GetChildren())
            config.Links[link.Key] = link.Get<WebLinkConfig>() ?? new WebLinkConfig();
        return config;
    }

    public static IReadOnlyList<string> Validate(WebChannelConfig config)
    {
        var errors = new List<string>();
        foreach (var link in config.EnabledLinks())
            Validate(link, errors);
        return errors;
    }

    private static void Validate(NamedWebLink link, List<string> errors)
    {
        if (!IsLinkName(link.Name))
            errors.Add($"'{link.Name}' in WebChannel.Links is not a valid link name. {NameRule}");
        if (!TryParseUrl(link.Config.Url, out _))
            errors.Add($"{link.Setting(nameof(WebLinkConfig.Url))} must be an HTTPS URL without a path, for example 'https://10.0.0.5:5443'.");
        if (!IsFingerprint(link.Config.CertificateFingerprint))
            errors.Add($"{link.Setting(nameof(WebLinkConfig.CertificateFingerprint))} must be the SHA-256 fingerprint of the web server certificate, as 64 hexadecimal digits.");
        if (link.Config.Token.IsNullOrEmpty())
            errors.Add($"{link.Setting(nameof(WebLinkConfig.Token))} is missing from secrets.json. Run `netclaw web join`.");
    }

    // The configuration ignores letter case, but a sender and a chat ID do not. One spelling keeps them equal.
    public static bool IsLinkName(string value)
        => value.Length is > 0 and <= MaximumNameLength
           && value[0] != '-'
           && value.All(character => char.IsAsciiLetterLower(character) || char.IsAsciiDigit(character) || character == '-');

    // The token gives Operator access to this daemon, so it never travels in clear text, also not on a local network.
    public static bool TryParseUrl(string? value, [NotNullWhen(true)] out Uri? url)
        => Uri.TryCreate(value, UriKind.Absolute, out url)
           && url.Scheme == Uri.UriSchemeHttps
           && url.UserInfo.Length == 0
           && url.PathAndQuery == "/"
           && url.Fragment.Length == 0;

    public static bool IsFingerprint([NotNullWhen(true)] string? value)
        => value is { Length: FingerprintLength } && value.All(char.IsAsciiHexDigit);
}
