using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Certes;
using Certes.Acme;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class CertesPfxCompatibilityTests
{
    [Fact]
    public void CertesPasswordlessPfx_LoadsWithDotNetCertificateLoader()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=mcp.example.test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        var certKey = KeyFactory.FromPem(rsa.ExportPkcs8PrivateKeyPem());
        var certificateChain = new CertificateChain(generated.ExportCertificatePem());

        var pfx = certificateChain.ToPfx(certKey).Build("truenas-admin-mcp", string.Empty);
        using var loaded = X509CertificateLoader.LoadPkcs12(pfx, string.Empty);

        Assert.True(loaded.HasPrivateKey);
        Assert.Equal(generated.Thumbprint, loaded.Thumbprint);
    }
}
