using Microsoft.Extensions.Configuration;
using TrueNasAdminMcp.LetsEncrypt;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class LetsEncryptCertificateRegistryTests
{
    [Fact]
    public void Registry_ServesIssuedCertificateBySniAndFallsBackToDefault()
    {
        using var directory = new TemporaryDirectory();
        var defaultPfxPath = Path.Combine(directory.Path, "default.pfx");
        File.WriteAllBytes(defaultPfxPath, TestCertificateFactory.CreatePfx("Default cert", "localhost"));
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Kestrel:Certificates:Default:Path"] = defaultPfxPath,
                ["Kestrel:Certificates:Default:Password"] = string.Empty
            })
            .Build();
        var store = new LetsEncryptStore(directory.Path);
        var issuedPfx = TestCertificateFactory.CreatePfx("Issued cert", "mcp.example.test");
        store.SaveSettings(new LetsEncryptSettings
        {
            RequestedDomain = "mcp.example.test",
            Email = "admin@example.test",
            ActiveDomain = "mcp.example.test"
        });
        store.SaveCertificatePfx(issuedPfx);

        using var registry = new LetsEncryptCertificateRegistry(configuration, store);

        var active = registry.GetActiveCertificateInfo();
        Assert.NotNull(active);
        Assert.Equal("mcp.example.test", active!.Domain);

        using var defaultCertificate = registry.SelectCertificate("truenas.local")!;
        using var issuedCertificate = registry.SelectCertificate("MCP.EXAMPLE.TEST.")!;
        Assert.Equal("Default cert", defaultCertificate.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.SimpleName, false));
        Assert.Equal("Issued cert", issuedCertificate.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.SimpleName, false));
        Assert.Equal(active.Thumbprint, issuedCertificate.Thumbprint);
    }

    [Fact]
    public void Registry_RejectsCertificateForDifferentDomain()
    {
        using var directory = new TemporaryDirectory();
        var store = new LetsEncryptStore(directory.Path);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();
        using var registry = new LetsEncryptCertificateRegistry(configuration, store);
        using var certificate = TestCertificateFactory.CreateSelfSigned("Wrong domain", "other.example.test");

        Assert.False(registry.UpdateIssuedCertificate("mcp.example.test", certificate));
        Assert.Null(registry.GetActiveCertificateInfo());
    }
}
