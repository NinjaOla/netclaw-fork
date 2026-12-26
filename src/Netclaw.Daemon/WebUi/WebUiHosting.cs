// -----------------------------------------------------------------------
// <copyright file="WebUiHosting.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Netclaw.Actors.Protocol;
using Netclaw.Configuration;
using Netclaw.Daemon.WebUi.Components;

namespace Netclaw.Daemon.WebUi;

/// <summary>Registers the web chat. When <c>WebUi.Enabled</c> is false, no route of it exists.</summary>
internal static class WebUiHosting
{
    public const string PolicyName = "WebUi";

    // Blazor sets styles through the DOM API, which this policy permits. Nothing inline and nothing remote loads.
    private const string ContentSecurityPolicy =
        "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self' data:; " +
        "media-src 'self' blob:; form-action 'self'; base-uri 'self'; frame-ancestors 'none'";

    private static readonly Dictionary<string, string> AssetTypes = new(StringComparer.Ordinal)
    {
        ["app.css"] = "text/css; charset=utf-8",
        ["app.js"] = "text/javascript; charset=utf-8",
        ["capture-worklet.js"] = "text/javascript; charset=utf-8",
        ["blazor.web.js"] = "text/javascript; charset=utf-8",
        ["icon.svg"] = "image/svg+xml",
    };

    public static IServiceCollection AddWebUi(
        this IServiceCollection services, IConfiguration configuration, DaemonConfig daemonConfig)
    {
        if (WebUiConfigValidator.Check(configuration) is { } error)
            throw new OptionsValidationException(Options.DefaultName, typeof(WebUiConfig), [error]);

        var config = configuration.GetSection("WebUi").Get<WebUiConfig>() ?? new WebUiConfig();
        services.AddSingleton(config);
        services.AddSingleton(configuration.GetSection("Voice").Get<VoiceConfig>() ?? new VoiceConfig());
        if (!config.Enabled)
            return services;

        services.AddSingleton<SpeechClients>();
        services.AddSingleton<ChatInstances>();
        services.AddSingleton<WebUiAccess>();
        services.AddHttpClient(ChatInstances.HttpClientName).RemoveAllLoggers()
            .ConfigureHttpClient(client => client.Timeout = TimeSpan.FromSeconds(10));

        var remote = daemonConfig.ExposureMode.RequiresRemoteAuthentication();
        if (remote)
        {
            services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, WebUiCookieAuthenticationHandler>(
                WebUiCookieAuthenticationHandler.SchemeName, _ => { });
        }

        services.AddAuthorizationBuilder().AddPolicy(PolicyName, policy =>
        {
            policy.AuthenticationSchemes.Add("AuthSelector");
            if (remote)
                policy.AuthenticationSchemes.Add(WebUiCookieAuthenticationHandler.SchemeName);
            policy.RequireClaim(NetclawClaimTypes.PrincipalClassification, nameof(PrincipalClassification.Operator));
        });

        services.AddRazorComponents()
            .AddInteractiveServerComponents()
            // The composer sends its text in one frame. The Blazor default of 32 KB would drop the circuit.
            .AddHubOptions(options => options.MaximumReceiveMessageSize = SessionHubLimits.MaxReceiveMessageBytes);
        return services;
    }

    public static void MapWebUi(this WebApplication app)
    {
        if (!app.Services.GetRequiredService<WebUiConfig>().Enabled)
            return;

        app.Use(async (context, next) =>
        {
            if (context.Request.Path == "/" || context.Request.Path == WebUiSignInEndpoints.Path)
            {
                var headers = context.Response.Headers;
                headers.ContentSecurityPolicy = ContentSecurityPolicy;
                headers.XContentTypeOptions = "nosniff";
                headers.CacheControl = "no-store";
                // Not "no-referrer": that value makes the browser send "Origin: null" with the sign-in form.
                headers["Referrer-Policy"] = "same-origin";
            }

            await next(context);
        });
        app.UseAntiforgery();

        // The assets are public code without data. The sign-in page needs the style sheet before sign-in.
        foreach (var (name, contentType) in AssetTypes)
            MapAsset(app, name, contentType);

        app.MapRazorComponents<App>()
            .AddInteractiveServerRenderMode(options => options.ContentSecurityFrameAncestorsPolicy = null)
            .RequireAuthorization(PolicyName);
        app.MapVoiceEndpoints();
        if (app.Services.GetRequiredService<DaemonConfig>().ExposureMode.RequiresRemoteAuthentication())
            app.MapWebUiSignIn();
    }

    // The release is one file, so each asset is an embedded resource with a fixed name.
    private static void MapAsset(IEndpointRouteBuilder app, string name, string contentType)
    {
        using var stream = typeof(WebUiHosting).Assembly.GetManifestResourceStream($"Netclaw.WebUi/{name}")
                           ?? throw new InvalidOperationException($"The web chat asset '{name}' is missing from the build.");
        var content = new byte[stream.Length];
        stream.ReadExactly(content);
        var etag = new EntityTagHeaderValue($"\"{Convert.ToHexString(SHA256.HashData(content))[..32]}\"");
        app.MapGet($"/webui/{name}", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-cache";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.Bytes(content, contentType, entityTag: etag);
        }).AllowAnonymous().ExcludeFromDescription();
    }
}
