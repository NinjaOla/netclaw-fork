// -----------------------------------------------------------------------
// <copyright file="WebUiCookieAuthenticationHandler.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Globalization;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Netclaw.Configuration;
using Netclaw.Daemon.Security;

namespace Netclaw.Daemon.WebUi;

/// <summary>
/// Authenticates a browser that signed in with a pairing code. The cookie holds the device token, so
/// <see cref="DeviceRegistry"/> stays the only store and a revoked device fails on its next request.
/// Only the web chat policy names this scheme. The cookie gives no access to any other daemon route.
/// </summary>
internal sealed class WebUiCookieAuthenticationHandler(
    DeviceRegistry devices,
    WebUiConfig config,
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "WebUiCookie";

    // The __Host- prefix makes the browser refuse the cookie without Secure, or for another host.
    public const string CookieName = "__Host-netclaw-web";

    /// <summary>Creation time of the device, so a later device with the same name does not match.</summary>
    public const string DeviceCreatedClaim = "netclaw:web-device-created";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Cookies.TryGetValue(CookieName, out var token) || string.IsNullOrEmpty(token))
            return AuthenticateResult.NoResult();

        if (!WebUiOrigin.IsAllowed(Request, config))
            return AuthenticateResult.Fail("Origin does not match WebUi.PublicOrigin.");

        var device = await devices.LookupAndUpdateLastUsedAsync(token, Context.RequestAborted);
        if (device is null)
            return AuthenticateResult.Fail("The browser is not a paired device.");

        var identity = new ClaimsIdentity(
        [
            new Claim(NetclawClaimTypes.PrincipalClassification, nameof(PrincipalClassification.Operator)),
            new Claim(NetclawClaimTypes.TransportAuthenticity, nameof(TransportAuthenticity.Verified)),
            new Claim(NetclawClaimTypes.DeviceId, device.Name),
            new Claim(DeviceCreatedClaim, device.CreatedAt.UtcTicks.ToString(CultureInfo.InvariantCulture)),
        ], SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        // Only a page load can show the sign-in form. A circuit or a voice call gets the plain 401.
        if (HttpMethods.IsGet(Request.Method) && Request.Path == "/" && !WebUiOrigin.IsUpgrade(Request))
        {
            Response.Redirect(WebUiSignInEndpoints.Path);
            return Task.CompletedTask;
        }

        return base.HandleChallengeAsync(properties);
    }
}

/// <summary>The cross-site rule of the sign-in cookie.</summary>
internal static class WebUiOrigin
{
    /// <summary>
    /// A present <c>Origin</c> must equal the public origin. It must be present on a request that can change
    /// state and on a WebSocket upgrade, because the browser does not apply CORS to an upgrade.
    /// </summary>
    public static bool IsAllowed(HttpRequest request, WebUiConfig config)
    {
        var origin = request.Headers.Origin;
        if (origin.Count == 0)
            return (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) && !IsUpgrade(request);

        return origin.Count == 1 && string.Equals(origin[0], config.PublicOrigin, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsUpgrade(HttpRequest request) => request.Headers.Upgrade.Count > 0;
}
