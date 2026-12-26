// -----------------------------------------------------------------------
// <copyright file="WebUiSignInEndpoints.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Net;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using Akka.Actor;
using Akka.Hosting;
using Netclaw.Actors.Hosting;
using Netclaw.Configuration;
using Netclaw.Daemon.Security;

namespace Netclaw.Daemon.WebUi;

/// <summary>
/// Browser sign-in for reverse-proxy mode. It exchanges a pairing code through the same actor, rate limit,
/// and lockout as <c>/api/pair/exchange</c>, and stores the token in the cookie and not in the response body.
/// </summary>
internal static class WebUiSignInEndpoints
{
    public const string Path = "/sign-in";
    private const string SignOutPath = "/sign-out";
    private const int MaxFieldLength = 64;

    public static void MapWebUiSignIn(this IEndpointRouteBuilder app)
    {
        app.MapGet(Path, () => Page(error: null, StatusCodes.Status200OK)).AllowAnonymous().ExcludeFromDescription();
        app.MapPost(Path, SignInAsync).AllowAnonymous().RequireRateLimiting("pairing-exchange").ExcludeFromDescription();
        app.MapPost(SignOutPath, SignOutAsync).RequireAuthorization(WebUiHosting.PolicyName).ExcludeFromDescription();
    }

    private static async Task<IResult> SignInAsync(
        HttpContext context,
        WebUiConfig config,
        PairingExchangeGuard guard,
        IRequiredActor<PairingActor> pairingActor,
        CancellationToken cancellationToken)
    {
        // A foreign page must not sign the operator in to a device that it controls.
        if (!WebUiOrigin.IsAllowed(context.Request, config) || !context.Request.HasFormContentType)
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        var remoteIp = context.Connection.RemoteIpAddress;
        if (guard.IsBlocked(remoteIp))
        {
            context.Response.Headers.RetryAfter = guard.GetRetryAfterSeconds(remoteIp)?.ToString() ?? "900";
            return Page("Too many failed attempts. Try again later.", StatusCodes.Status429TooManyRequests);
        }

        var form = await context.Request.ReadFormAsync(cancellationToken);
        var code = form["code"].ToString().Trim();
        var name = form["name"].ToString().Trim();
        if (code.Length is 0 or > MaxFieldLength || name.Length is 0 or > MaxFieldLength)
            return Page("Enter the pairing code and a browser name.", StatusCodes.Status400BadRequest);

        var actor = await pairingActor.GetAsync(cancellationToken);
        var result = await actor.Ask<PairingExchangeResult>(
            new PairingActor.ExchangeCode(code, name, cancellationToken), Timeout.InfiniteTimeSpan, cancellationToken);
        switch (result.Status)
        {
            case PairingExchangeStatus.Success when result.Token is { } token:
                context.Response.Cookies.Append(WebUiCookieAuthenticationHandler.CookieName, token, CookieOptions());
                return Results.Redirect("/");
            case PairingExchangeStatus.NoCode:
                return Page("No pairing code is active. Run `netclaw daemon pair` on the daemon host.", StatusCodes.Status401Unauthorized);
            case PairingExchangeStatus.InvalidCode:
                guard.RecordFailure(remoteIp);
                return Page("The code is wrong, expired, or already used.", StatusCodes.Status401Unauthorized);
            case PairingExchangeStatus.DuplicateName:
                return Page("Another device has this name. Enter a different name.", StatusCodes.Status409Conflict);
            default:
                throw new InvalidOperationException("The pairing exchange returned an invalid result state.");
        }
    }

    private static async Task<IResult> SignOutAsync(HttpContext context, DeviceRegistry devices, CancellationToken cancellationToken)
    {
        // The token belongs to this browser only, so the device has no use after sign-out.
        if (context.Request.Cookies[WebUiCookieAuthenticationHandler.CookieName] is { Length: > 0 } token
            && await devices.LookupByTokenAsync(token, cancellationToken) is { } device)
            await devices.RemoveAsync(device.Name, cancellationToken);

        context.Response.Cookies.Delete(WebUiCookieAuthenticationHandler.CookieName, CookieOptions());
        return Results.Redirect(Path);
    }

    private static CookieOptions CookieOptions() => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Strict,
        Path = "/",
        MaxAge = TimeSpan.FromDays(90),
        IsEssential = true
    };

    private static IResult Page(string? error, int status)
    {
        var suggestedName = $"web-{RandomNumberGenerator.GetHexString(4, lowercase: true)}";
        var errorHtml = error is null ? string.Empty : $"""<p class="error" role="alert">{HtmlEncoder.Default.Encode(error)}</p>""";
        var html = $"""
            <!DOCTYPE html>
            <html lang="en"><head><meta charset="utf-8"><title>Sign in - Netclaw</title>
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <link rel="stylesheet" href="/webui/app.css"></head>
            <body class="sign-in"><main><h1>Netclaw</h1>
            <p>Run <code>netclaw daemon pair</code> on the daemon host. Then enter the code.</p>{errorHtml}
            <form method="post" action="{Path}">
            <label>Pairing code<input name="code" autocomplete="one-time-code" autofocus required maxlength="{MaxFieldLength}"></label>
            <label>Browser name<input name="name" value="{suggestedName}" required maxlength="{MaxFieldLength}"></label>
            <button type="submit">Sign in</button></form></main></body></html>
            """;
        return Results.Content(html, "text/html; charset=utf-8", statusCode: status);
    }
}
