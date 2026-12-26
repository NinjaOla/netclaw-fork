// -----------------------------------------------------------------------
// <copyright file="WebChannelConfig.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Configuration;

namespace Netclaw.Configuration;

/// <summary>
/// The outbound link to a standalone web chat server. Bound from the <c>WebChannel</c> section.
/// <c>netclaw web join</c> writes it.
/// </summary>
public sealed class WebChannelConfig
{
    public const string SectionName = "WebChannel";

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
}

/// <summary>Daemon startup, the config watcher, and the CLI use these rules, so no caller can save a value that startup refuses.</summary>
public static class WebChannelConfigValidator
{
    private const int FingerprintLength = 64;

    /// <summary>Returns the error text, or null when the section is valid.</summary>
    public static string? Check(IConfiguration configuration)
    {
        var errors = Validate(Bind(configuration));
        return errors.Count == 0 ? null : string.Join(' ', errors);
    }

    public static WebChannelConfig Bind(IConfiguration configuration)
        => configuration.GetSection(WebChannelConfig.SectionName).Get<WebChannelConfig>() ?? new WebChannelConfig();

    public static IReadOnlyList<string> Validate(WebChannelConfig config)
    {
        var errors = new List<string>();
        if (!config.Enabled)
            return errors;

        if (!TryParseUrl(config.Url, out _))
            errors.Add("WebChannel.Url must be an HTTPS URL without a path, for example 'https://10.0.0.5:5443'.");
        if (!IsFingerprint(config.CertificateFingerprint))
            errors.Add("WebChannel.CertificateFingerprint must be the SHA-256 fingerprint of the web server certificate, as 64 hexadecimal digits.");
        if (config.Token.IsNullOrEmpty())
            errors.Add("WebChannel.Token is missing from secrets.json. Join the web server again.");
        return errors;
    }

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
