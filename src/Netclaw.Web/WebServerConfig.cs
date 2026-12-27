// -----------------------------------------------------------------------
// <copyright file="WebServerConfig.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Diagnostics.CodeAnalysis;
using System.Net;
using Netclaw.Configuration;

namespace Netclaw.Web;

/// <summary>
/// Settings of the web chat server, from <c>netclaw-web.json</c> in its data folder. An environment variable
/// with the prefix <c>NETCLAW_WEB_</c> replaces a value, for example <c>NETCLAW_WEB_Access__Mode</c>.
/// </summary>
internal sealed class WebServerConfig
{
    public const string FileName = "netclaw-web.json";
    public const string EnvironmentPrefix = "NETCLAW_WEB_";
    private const int MaxTitleCharacters = 60;

    /// <summary>The data folder. Only <c>NETCLAW_WEB_HOME</c> sets it, because the settings file is in it.</summary>
    public string Home { get; set; } = string.Empty;

    /// <summary>The name in the browser tab and at the top of the sidebar.</summary>
    public string Title { get; set; } = "Netclaw";

    /// <summary>The page listener. It uses HTTP: a proxy in front of it can add HTTPS.</summary>
    public string Listen { get; set; } = "http://127.0.0.1:5280";

    /// <summary>The daemon listener, for example <c>https://0.0.0.0:5443</c>. Without it, no daemon can connect.</summary>
    public string? DaemonListen { get; set; }

    /// <summary>
    /// The address that the join command shows, for example <c>https://10.0.0.5:5443</c>. Useful when
    /// <see cref="DaemonListen"/> is <c>0.0.0.0</c>, or when a container maps the port.
    /// </summary>
    public string? DaemonUrl { get; set; }

    public PageAccessConfig Access { get; set; } = new();

    public VoiceConfig Voice { get; set; } = new();

    /// <summary>Reads and checks the settings. Throws <see cref="InvalidDataException"/> with each invalid setting.</summary>
    public static WebServerConfig Load(string home)
    {
        var file = Path.Combine(home, FileName);
        WebServerConfig config;
        try
        {
            var settings = new ConfigurationBuilder()
                .AddJsonFile(file, optional: true)
                .AddEnvironmentVariables(EnvironmentPrefix)
                .Build();
            // An unknown key fails. A typing error in the Access section must not leave a default in effect.
            config = settings.Get<WebServerConfig>(options => options.ErrorOnUnknownConfiguration = true) ?? new WebServerConfig();
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or InvalidDataException)
        {
            throw new InvalidDataException($"The settings in {file} or in {EnvironmentPrefix} variables are not valid. {ex.GetBaseException().Message}", ex);
        }

        if (config.Home.Length > 0 && Path.GetFullPath(config.Home) != Path.GetFullPath(home))
            throw new InvalidDataException($"Home cannot be set in {file}. Use the {EnvironmentPrefix}HOME environment variable.");
        config.Home = home;

        var errors = config.Validate();
        return errors.Count == 0 ? config : throw new InvalidDataException(string.Join(Environment.NewLine, errors));
    }

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(Title) || Title.Length > MaxTitleCharacters || Title.Any(char.IsControl))
            errors.Add($"Title must have 1 to {MaxTitleCharacters} characters on one line.");
        if (!TryParseListener(Listen, Uri.UriSchemeHttp, out var page))
            errors.Add("Listen must be an HTTP address with an IP address and a port, for example 'http://127.0.0.1:5280'.");
        if (DaemonListen is not null)
        {
            // The daemons send a token, so this listener never uses clear text, also not on a local network.
            if (!TryParseListener(DaemonListen, Uri.UriSchemeHttps, out var daemons))
                errors.Add("DaemonListen must be an HTTPS address with an IP address and a port, for example 'https://0.0.0.0:5443'.");
            else if (page is not null && page.Port == daemons.Port && page.Port != 0)
                errors.Add("DaemonListen and Listen must use different ports.");
        }

        if (DaemonUrl is not null && !WebChannelConfigValidator.TryParseUrl(DaemonUrl, out _))
            errors.Add("DaemonUrl must be an HTTPS URL without a path, for example 'https://10.0.0.5:5443'.");

        Access.Validate(page, errors);
        Voice.Validate(errors);
        return errors;
    }

    public static bool TryParseListener(string? value, string scheme, [NotNullWhen(true)] out IPEndPoint? endpoint)
    {
        endpoint = null;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var url)
            || url.Scheme != scheme
            || url.UserInfo.Length > 0
            || url.PathAndQuery != "/"
            || url.Fragment.Length > 0
            || !IPAddress.TryParse(url.DnsSafeHost, out var address))
            return false;

        endpoint = new IPEndPoint(address, url.Port);
        return true;
    }
}

/// <summary>Wire values of <see cref="PageAccessConfig.Mode"/>.</summary>
internal static class PageAccessModes
{
    public const string Loopback = "loopback";
    public const string Proxy = "proxy";
    public const string TrustedNetwork = "trusted-network";
}

/// <summary>
/// States why a page request is trusted. The page has Operator authority on each joined daemon and has no
/// sign-in of its own.
/// </summary>
internal sealed class PageAccessConfig
{
    public string Mode { get; set; } = PageAccessModes.Loopback;

    /// <summary>
    /// The origin that the browser shows, for example <c>https://chat.example.com</c>. A direct client can always
    /// use the IP address of this server, so <c>trusted-network</c> mode needs it only for a name.
    /// </summary>
    public string? PublicOrigin { get; set; }

    /// <summary>IP addresses or CIDR ranges of the authenticated proxy.</summary>
    public List<string> TrustedProxies { get; set; } = [];

    /// <summary>
    /// IP addresses or CIDR ranges of clients that connect directly, without a sign-in. Required for
    /// <c>trusted-network</c>, and optional next to a proxy.
    /// </summary>
    public List<string> AllowedNetworks { get; set; } = [];

    public void Validate(IPEndPoint? listener, List<string> errors)
    {
        switch (Mode)
        {
            case PageAccessModes.Loopback:
                if (listener is not null && !IPAddress.IsLoopback(listener.Address))
                    errors.Add("Listen must use a loopback address when Access.Mode is 'loopback'.");
                if (AllowedNetworks.Count > 0)
                    errors.Add("Access.AllowedNetworks has no effect when Access.Mode is 'loopback'. Set Access.Mode to 'trusted-network'.");
                return;
            case PageAccessModes.Proxy or PageAccessModes.TrustedNetwork:
                break;
            default:
                errors.Add(
                    $"Access.Mode has the unknown value '{Mode}'. Valid values: " +
                    $"{PageAccessModes.Loopback}, {PageAccessModes.Proxy}, {PageAccessModes.TrustedNetwork}.");
                return;
        }

        if ((Mode == PageAccessModes.Proxy || PublicOrigin is not null) && !IsOrigin(PublicOrigin))
        {
            errors.Add(
                "Access.PublicOrigin must be the origin that the browser shows, in lowercase and without a path, for example " +
                $"'https://chat.example.com', when Access.Mode is '{Mode}'.");
        }

        if (Mode == PageAccessModes.Proxy && TrustedProxies.Count == 0)
            errors.Add("Access.TrustedProxies must name the address of the proxy when Access.Mode is 'proxy'.");
        if (Mode == PageAccessModes.TrustedNetwork && TrustedProxies.Count > 0)
            errors.Add("Access.TrustedProxies has no effect when Access.Mode is 'trusted-network'. Set Access.Mode to 'proxy'.");
        if (Mode == PageAccessModes.TrustedNetwork && AllowedNetworks.Count == 0)
            errors.Add("Access.AllowedNetworks must name the permitted clients when Access.Mode is 'trusted-network', for example '192.168.0.0/24'.");
        CheckNetworks("Access.TrustedProxies", TrustedProxies, errors);
        CheckNetworks("Access.AllowedNetworks", AllowedNetworks, errors);
    }

    private static void CheckNetworks(string key, List<string> networks, List<string> errors)
    {
        foreach (var network in networks.Where(network => !TryParseNetwork(network, out _)))
            errors.Add($"{key} has the invalid value '{network}'. Use an IP address or a CIDR range.");
    }

    public static bool TryParseNetwork(string value, out IPNetwork network)
    {
        if (!IPAddress.TryParse(value, out var address))
            return IPNetwork.TryParse(value, out network);
        network = new IPNetwork(address, address.GetAddressBytes().Length * 8);
        return true;
    }

    // The text must equal the origin that a browser sends, because the access check compares both exactly.
    private static bool IsOrigin([NotNullWhen(true)] string? value)
        => VoiceConfig.TryParseHttpUrl(value, out var url)
           && string.Equals(value, url.GetLeftPart(UriPartial.Authority), StringComparison.Ordinal);
}

/// <summary>Speech settings of the page.</summary>
internal sealed class VoiceConfig
{
    public SpeechProviderConfig SpeechToText { get; set; } = new();

    public SpeechProviderConfig TextToSpeech { get; set; } = new();

    public void Validate(List<string> errors)
    {
        CheckSpeech("Voice.SpeechToText", SpeechToText, errors);
        CheckSpeech("Voice.TextToSpeech", TextToSpeech, errors);
    }

    private static void CheckSpeech(string key, SpeechProviderConfig config, List<string> errors)
    {
        switch (config.Provider)
        {
            case SpeechProviders.None or SpeechProviders.Browser:
                return;
            case SpeechProviders.OpenAiCompatible:
                if (!TryParseHttpUrl(config.Endpoint, out _))
                    errors.Add($"{key}.Endpoint must be an HTTP or HTTPS URL when {key}.Provider is '{config.Provider}'.");
                if (string.IsNullOrWhiteSpace(config.ModelId))
                    errors.Add($"{key}.ModelId is required when {key}.Provider is '{config.Provider}'.");
                return;
            default:
                errors.Add(
                    $"{key}.Provider has the unknown value '{config.Provider}'. Valid values: " +
                    $"{SpeechProviders.None}, {SpeechProviders.Browser}, {SpeechProviders.OpenAiCompatible}.");
                return;
        }
    }

    internal static bool TryParseHttpUrl(string? value, [NotNullWhen(true)] out Uri? url)
        => Uri.TryCreate(value, UriKind.Absolute, out url)
           && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps)
           && url.UserInfo.Length == 0;
}

/// <summary>Wire values of <see cref="SpeechProviderConfig.Provider"/>.</summary>
internal static class SpeechProviders
{
    public const string None = "none";
    public const string Browser = "browser";
    public const string OpenAiCompatible = "openai-compatible";
}

/// <summary>One speech direction. The two directions select their provider independently.</summary>
internal sealed class SpeechProviderConfig
{
    public string Provider { get; set; } = SpeechProviders.None;

    /// <summary>Base URL of the server, with its version path, for example <c>http://127.0.0.1:8000/v1</c>.</summary>
    public string? Endpoint { get; set; }

    public string? ModelId { get; set; }

    /// <summary>A self-hosted server often needs none. The browser never gets it.</summary>
    public SensitiveString? ApiKey { get; set; }

    /// <summary>BCP 47 language of the speech, for example <c>en</c>. Null lets the provider decide.</summary>
    public string? Language { get; set; }

    /// <summary>Voice name. Text-to-speech only.</summary>
    public string? VoiceId { get; set; }
}
