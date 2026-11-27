using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Cyrix.Infrastructure;

namespace Cyrix.Server.Security;

public static class CertificateManager
{
    private const string ServerAuthOid = "1.3.6.1.5.5.7.3.1";

    public static X509Certificate2 Ensure(ServerConfig config)
    {
        if (!string.IsNullOrWhiteSpace(config.CertificateThumbprint))
        {
            var existing = Find(config.CertificateThumbprint!);
            if (existing is not null)
            {
                return existing;
            }
        }

        var certificate = Create(config);
        config.CertificateThumbprint = certificate.Thumbprint;
        Log.Info($"Generated self-signed certificate {Fingerprint(certificate)}");
        return certificate;
    }

    public static X509Certificate2? Load(ServerConfig config) =>
        string.IsNullOrWhiteSpace(config.CertificateThumbprint) ? null : Find(config.CertificateThumbprint);

    public static string Fingerprint(X509Certificate2 certificate) =>
        string.Join(":", Convert.ToHexString(certificate.GetCertHash(HashAlgorithmName.SHA256)).Chunk(2).Select(chunk => new string(chunk)));

    private static X509Certificate2? Find(string thumbprint)
    {
        try
        {
            using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadOnly);
            return store.Certificates
                .Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false)
                .Cast<X509Certificate2>()
                .FirstOrDefault(certificate => certificate.HasPrivateKey);
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not read the certificate store: {ex.Message}");
            return null;
        }
    }

    private static X509Certificate2 Create(ServerConfig config)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            $"CN=Cyrix ({Environment.MachineName})",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        var names = new SubjectAlternativeNameBuilder();

        try
        {
            names.AddDnsName(Environment.MachineName);
        }
        catch
        {
            // Non-ASCII machine names cannot be used as a DNS SAN.
        }

        names.AddIpAddress(IPAddress.Loopback);

        foreach (var address in SystemProbe.LocalAddresses())
        {
            names.AddIpAddress(address);
        }

        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
            critical: false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid(ServerAuthOid) },
            critical: false));

        using var generated = request.CreateSelfSigned(
            DateTimeOffset.Now.AddHours(-1),
            DateTimeOffset.Now.AddYears(5));

        var persisted = X509CertificateLoader.LoadPkcs12(
            generated.Export(X509ContentType.Pfx),
            password: null,
            X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.PersistKeySet | X509KeyStorageFlags.Exportable);

        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        store.Add(persisted);

        return persisted;
    }
}
