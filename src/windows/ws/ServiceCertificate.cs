// SPDX-License-Identifier: LGPL-2.1-or-later
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

internal static class ServiceCertificate
{
    private const string Label = "Cockpit Windows service (localhost)";

    // CurrentUser here is the service identity. Never modify a browser's trusted roots.
    public static X509Certificate2 LoadOrCreate(LanAccess[] lan)
    {
        var label = lan.Length == 0 ? Label : "Cockpit Windows service (LAN)";
        var machine = Environment.MachineName;
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadWrite);
        var now = DateTimeOffset.UtcNow;
        var existing = store.Certificates.Cast<X509Certificate2>()
            .Where(c => c.FriendlyName == label && c.HasPrivateKey &&
                c.NotBefore <= DateTime.Now && c.NotAfter > DateTime.Now.AddDays(30) &&
                c.MatchesHostname("localhost") && (lan.Length == 0 ||
                    (c.MatchesHostname(machine) && lan.All(n => c.MatchesHostname(n.Address.ToString())))))
            .OrderByDescending(c => c.NotAfter).FirstOrDefault();
        if (existing != null)
            return existing;

        using var key = RSA.Create(3072);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddIpAddress(IPAddress.Loopback);
        names.AddIpAddress(IPAddress.IPv6Loopback);
        if (lan.Length > 0)
        {
            names.AddDnsName(machine);
            foreach (var network in lan)
                names.AddIpAddress(network.Address);
        }
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        using var temporary = request.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(1));
        var bytes = temporary.Export(X509ContentType.Pkcs12);
        try
        {
            var cert = X509CertificateLoader.LoadPkcs12(bytes, null,
                X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.PersistKeySet);
            cert.FriendlyName = label;
            store.Add(cert);
            return cert;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }
}
