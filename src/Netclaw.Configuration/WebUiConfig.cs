// -----------------------------------------------------------------------
// <copyright file="WebUiConfig.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using Microsoft.Extensions.Configuration;

namespace Netclaw.Configuration;

/// <summary>Browser chat page settings. Bound from the <c>WebUi</c> section.</summary>
public sealed class WebUiConfig
{
    /// <summary>The name of the daemon that serves the page. <see cref="Instances"/> cannot use it.</summary>
    public const string HomeInstanceName = "home";

    /// <summary>Serves the page at <c>/</c>. The page holds Operator authority, so the default is off.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// The HTTPS origin that the browser uses, for example <c>https://chat.example.com</c>.
    /// Required in reverse-proxy mode, where the sign-in cookie is valid for this origin only.
    /// </summary>
    public string? PublicOrigin { get; set; }

    /// <summary>
    /// Other daemons that the page can use, keyed by display name. It is a map so that
    /// <c>secrets.json</c> can add <see cref="WebUiInstanceConfig.DeviceToken"/> under the same key.
    /// </summary>
    public Dictionary<string, WebUiInstanceConfig> Instances { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>One daemon that the home daemon reaches for the web chat.</summary>
public sealed class WebUiInstanceConfig
{
    public string? Url { get; set; }

    /// <summary>Device token from a pairing exchange with that daemon. Stored in <c>secrets.json</c>.</summary>
    public SensitiveString? DeviceToken { get; set; }
}

/// <summary>Speech settings of the web chat. Bound from the <c>Voice</c> section.</summary>
public sealed class VoiceConfig
{
    public SpeechProviderConfig SpeechToText { get; set; } = new();

    public SpeechProviderConfig TextToSpeech { get; set; } = new();
}

/// <summary>Wire values of <see cref="SpeechProviderConfig.Provider"/>.</summary>
public static class SpeechProviders
{
    public const string None = "none";
    public const string Browser = "browser";
    public const string OpenAiCompatible = "openai-compatible";
}

/// <summary>One speech direction. The two directions select their provider independently.</summary>
public sealed class SpeechProviderConfig
{
    public string Provider { get; set; } = SpeechProviders.None;

    /// <summary>Base URL of the server, with its version path, for example <c>http://127.0.0.1:8000/v1</c>.</summary>
    public string? Endpoint { get; set; }

    public string? ModelId { get; set; }

    /// <summary>Stored in <c>secrets.json</c>. A self-hosted server often needs none.</summary>
    public SensitiveString? ApiKey { get; set; }

    /// <summary>BCP 47 language of the speech, for example <c>en</c>. Null lets the provider decide.</summary>
    public string? Language { get; set; }

    /// <summary>Voice name. Text-to-speech only.</summary>
    public string? VoiceId { get; set; }
}

/// <summary>
/// Rejects web chat and voice settings that the runtime cannot use safely. Daemon startup and the
/// config watcher both call it, so a reload cannot stop a daemon that runs.
/// </summary>
public static class WebUiConfigValidator
{
    /// <summary>Returns the error text, or null when both sections are valid.</summary>
    public static string? Check(IConfiguration configuration)
    {
        var webUi = configuration.GetSection("WebUi").Get<WebUiConfig>() ?? new WebUiConfig();
        var voice = configuration.GetSection("Voice").Get<VoiceConfig>() ?? new VoiceConfig();
        var daemon = DaemonConfig.BindFromConfiguration(configuration.GetSection("Daemon"));
        var errors = Validate(webUi, voice, daemon.ExposureMode);
        return errors.Count == 0 ? null : string.Join(' ', errors);
    }

    public static IReadOnlyList<string> Validate(WebUiConfig webUi, VoiceConfig voice, ExposureMode exposureMode)
    {
        var errors = new List<string>();
        CheckSpeech("Voice.SpeechToText", voice.SpeechToText, errors);
        CheckSpeech("Voice.TextToSpeech", voice.TextToSpeech, errors);

        if (!webUi.Enabled)
            return errors;

        if (exposureMode is not (ExposureMode.Local or ExposureMode.ReverseProxy))
        {
            errors.Add(
                $"WebUi.Enabled cannot be true when Daemon.ExposureMode is '{exposureMode.ToWireValue()}'. " +
                "Use 'local' or 'reverse-proxy'.");
        }

        if (exposureMode is ExposureMode.ReverseProxy && !IsHttpsOrigin(webUi.PublicOrigin))
        {
            errors.Add(
                "WebUi.PublicOrigin must be the HTTPS origin of the page without a path, for example " +
                "'https://chat.example.com', when Daemon.ExposureMode is 'reverse-proxy'.");
        }

        foreach (var (name, instance) in webUi.Instances)
            CheckInstance(name, instance, errors);

        return errors;
    }

    private static void CheckInstance(string name, WebUiInstanceConfig instance, List<string> errors)
    {
        if (string.Equals(name, WebUiConfig.HomeInstanceName, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"WebUi.Instances cannot use the name '{WebUiConfig.HomeInstanceName}'. It names this daemon.");
            return;
        }

        if (!TryParseHttpUrl(instance.Url, out var url) || url.PathAndQuery != "/" || url.Fragment.Length > 0)
        {
            errors.Add($"WebUi.Instances.{name}.Url must be an HTTP or HTTPS URL without a path.");
            return;
        }

        // A device token gives Operator access to the other daemon, so it never travels in clear text
        // to another host. A loopback daemon in local mode accepts this process without a token.
        if (LoopbackHostName.IsStrictLoopback(url.DnsSafeHost))
            return;

        if (url.Scheme != Uri.UriSchemeHttps)
            errors.Add($"WebUi.Instances.{name}.Url must use HTTPS because it is not a loopback address.");

        if (instance.DeviceToken.IsNullOrEmpty())
        {
            errors.Add(
                $"WebUi.Instances.{name}.DeviceToken is required. Pair with that daemon, then set the token in " +
                $"secrets.json (`netclaw secrets set WebUi:Instances:{name}:DeviceToken <token>`).");
        }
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

    // The text must equal the origin that a browser sends, because the cookie scheme compares both exactly.
    private static bool IsHttpsOrigin(string? value)
        => TryParseHttpUrl(value, out var url)
           && url.Scheme == Uri.UriSchemeHttps
           && string.Equals(value, url.GetLeftPart(UriPartial.Authority), StringComparison.Ordinal);

    private static bool TryParseHttpUrl(string? value, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Uri? url)
        => Uri.TryCreate(value, UriKind.Absolute, out url)
           && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps)
           && url.UserInfo.Length == 0;
}
