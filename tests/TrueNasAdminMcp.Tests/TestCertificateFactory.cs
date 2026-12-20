using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace TrueNasAdminMcp.Tests;

public static class TestCertificateFactory
{
    public static X509Certificate2 CreateSelfSigned(
        string commonName,
        string dnsName,
        DateTimeOffset? notBefore = null,
        DateTimeOffset? notAfter = null)
    {
        return X509CertificateLoader.LoadPkcs12(CreatePfx(commonName, dnsName, notBefore, notAfter), string.Empty);
    }

    public static byte[] CreatePfx(
        string commonName,
        string dnsName,
        DateTimeOffset? notBefore = null,
        DateTimeOffset? notAfter = null)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            $"CN={commonName}",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
            false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new("1.3.6.1.5.5.7.3.1") },
            false));
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(dnsName);
        request.CertificateExtensions.Add(names.Build());

        using var generated = request.CreateSelfSigned(
            notBefore ?? DateTimeOffset.UtcNow.AddDays(-1),
            notAfter ?? DateTimeOffset.UtcNow.AddDays(90));
        return generated.Export(X509ContentType.Pfx);
    }
}
