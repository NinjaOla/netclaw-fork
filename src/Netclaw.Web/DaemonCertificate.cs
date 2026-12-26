// -----------------------------------------------------------------------
// <copyright file="DaemonCertificate.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Netclaw.Configuration;

namespace Netclaw.Web;

/// <summary>
/// The self-signed certificate of the daemon listener. Each daemon stores its fingerprint, so a new certificate
/// would disconnect all daemons. Startup therefore never replaces a file that exists.
/// </summary>
internal sealed class DaemonCertificate : IDisposable
{
    public const string FileName = "daemon-listener.pem";

    private DaemonCertificate(X509Certificate2 certificate)
    {
        Certificate = certificate;
        Fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
    }

    public X509Certificate2 Certificate { get; }

    /// <summary>SHA-256, the value of <c>WebChannel.CertificateFingerprint</c>.</summary>
    public string Fingerprint { get; }

    public static DaemonCertificate LoadOrCreate(string home, TimeProvider timeProvider)
    {
        var path = Path.Combine(home, FileName);
        if (!File.Exists(path))
            AtomicFile.WriteAllText(path, CreatePem(timeProvider.GetUtcNow()), AtomicFile.HardenOwnerOnly);

        try
        {
            using var pem = X509Certificate2.CreateFromPemFile(path);
            // Windows TLS cannot use the key of a certificate that came directly from PEM text.
            return new DaemonCertificate(X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pkcs12), password: null));
        }
        catch (CryptographicException ex)
        {
            throw new InvalidDataException($"The certificate file {path} is not valid. Restore it from a backup. {ex.Message}", ex);
        }
    }

    public void Dispose() => Certificate.Dispose();

    private static string CreatePem(DateTimeOffset now)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=netclaw-web", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("netclaw-web");
        request.CertificateExtensions.Add(names.Build());
        // The daemons check the fingerprint and not the dates, so an expiry would have no use.
        using var certificate = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(50));
        return $"{certificate.ExportCertificatePem()}\n{key.ExportPkcs8PrivateKeyPem()}\n";
    }
}
