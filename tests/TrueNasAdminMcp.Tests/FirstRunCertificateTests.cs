using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Configuration;
using TrueNasAdminMcp.Configuration;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class FirstRunCertificateTests
{
    [Fact]
    public void EnsureConfigured_GeneratesSelfSignedPfxForHttpsWithoutConfiguredCertificate()
    {
        using var directory = new TemporaryDirectory();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ASPNETCORE_URLS"] = "https://+:8443",
                ["AllowedHosts"] = "192.168.1.10;nas.local;localhost;127.0.0.1",
                ["Mcp:DataDirectory"] = directory.Path
            })
            .Build();

        FirstRunCertificate.EnsureConfigured(configuration);

        var certificatePath = configuration["Kestrel:Certificates:Default:Path"];
        Assert.Equal(Path.Combine(directory.Path, "untrusted-setup.pfx"), certificatePath);
        Assert.Equal(string.Empty, configuration["Kestrel:Certificates:Default:Password"]);
        Assert.True(File.Exists(certificatePath));
        using var certificate = X509CertificateLoader.LoadPkcs12FromFile(certificatePath!, string.Empty);
        Assert.True(certificate.HasPrivateKey);
        var alternativeNames = certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>().Single().Format(false);
        Assert.Contains("192.168.1.10", alternativeNames, StringComparison.Ordinal);
        Assert.Contains("nas.local", alternativeNames, StringComparison.Ordinal);
    }

    [Fact]
    public void EnsureConfigured_WildcardHostsIncludeLocalMdnsName()
    {
        using var directory = new TemporaryDirectory();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ASPNETCORE_URLS"] = "https://+:8443",
                ["AllowedHosts"] = "*",
                ["Mcp:DataDirectory"] = directory.Path
            })
            .Build();

        FirstRunCertificate.EnsureConfigured(configuration);

        using var certificate = X509CertificateLoader.LoadPkcs12FromFile(configuration["Kestrel:Certificates:Default:Path"]!, string.Empty);
        var alternativeNames = certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>().Single().Format(false);
        Assert.Contains("*.local", alternativeNames, StringComparison.Ordinal);
    }

    [Fact]
    public void EnsureConfigured_DoesNotOverrideExplicitCertificateOrPlainHttp()
    {
        using var directory = new TemporaryDirectory();
        var explicitCertificate = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ASPNETCORE_URLS"] = "https://+:8443",
                ["Kestrel:Certificates:Default:Path"] = "/tls/server.pfx",
                ["Mcp:DataDirectory"] = directory.Path
            })
            .Build();
        FirstRunCertificate.EnsureConfigured(explicitCertificate);
        Assert.Equal("/tls/server.pfx", explicitCertificate["Kestrel:Certificates:Default:Path"]);

        var plainHttp = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ASPNETCORE_URLS"] = "http://+:8080",
                ["Mcp:DataDirectory"] = directory.Path
            })
            .Build();
        FirstRunCertificate.EnsureConfigured(plainHttp);
        Assert.Null(plainHttp["Kestrel:Certificates:Default:Path"]);
        Assert.Empty(Directory.GetFiles(directory.Path));
    }
}
