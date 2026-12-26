// -----------------------------------------------------------------------
// <copyright file="WebLinkTls.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Net.Http;
using System.Net.Security;
using System.Security.Cryptography;

namespace Netclaw.Actors.Protocol;

/// <summary>
/// The connection rules for the web chat server. The join command and the daemon link share them, so the
/// join cannot accept a server that the link refuses.
/// </summary>
public static class WebLinkTls
{
    /// <summary>
    /// The pin replaces the name, issuer, and expiry checks, because the web server signs its own certificate.
    /// TLS runs before HTTP, so a different server never sees the code or the token.
    /// </summary>
    /// <param name="fingerprint">SHA-256 of the only accepted certificate, as hexadecimal digits.</param>
    /// <param name="onRefused">Gets the reason, which says more than the TLS exception.</param>
    public static RemoteCertificateValidationCallback Pin(string fingerprint, Action<string> onRefused)
        => (_, certificate, _, _) =>
        {
            var actual = certificate?.GetCertHashString(HashAlgorithmName.SHA256);
            if (string.Equals(actual, fingerprint, StringComparison.OrdinalIgnoreCase))
                return true;

            onRefused($"The web server certificate has the fingerprint {actual ?? "(none)"}, not {fingerprint}.");
            return false;
        };

    /// <summary>The daemon connects directly. A system proxy or a redirect could move the credential to another host.</summary>
    public static SocketsHttpHandler CreateHandler(RemoteCertificateValidationCallback pin) => new()
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = pin }
    };
}
