// -----------------------------------------------------------------------
// <copyright file="WebUiAccess.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Globalization;
using System.Security.Claims;
using Netclaw.Configuration;
using Netclaw.Daemon.Security;

namespace Netclaw.Daemon.WebUi;

/// <summary>
/// Checks the identity of an open page again. HTTP authentication runs once, when the circuit starts, so
/// without this check a revoked browser could use its open page until it reloads.
/// </summary>
internal sealed class WebUiAccess(DeviceRegistry devices)
{
    public static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(30);

    public async Task<bool> IsValidAsync(ClaimsPrincipal principal, CancellationToken cancellationToken)
    {
        if (principal.HasClaim(NetclawClaimTypes.TransportAuthenticity, nameof(TransportAuthenticity.LocalProcess)))
            return true;

        var name = principal.FindFirst(NetclawClaimTypes.DeviceId)?.Value;
        var created = principal.FindFirst(WebUiCookieAuthenticationHandler.DeviceCreatedClaim)?.Value;
        if (name is null || created is null)
            return false;

        return (await devices.ListAsync(cancellationToken)).Any(device =>
            string.Equals(device.Name, name, StringComparison.OrdinalIgnoreCase)
            && device.CreatedAt.UtcTicks.ToString(CultureInfo.InvariantCulture) == created);
    }
}
