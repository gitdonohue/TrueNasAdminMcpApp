using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;
using TrueNasAdminMcp.LetsEncrypt;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class LetsEncryptCertificateServiceTests
{
    [Fact]
    public async Task RequestCertificate_RequiresSubscriberAgreement()
    {
        using var directory = new TemporaryDirectory();
        var issuer = new FakeLetsEncryptAcmeIssuer();
        using var service = CreateService(directory.Path, issuer, out _);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RequestCertificateAsync("mcp.example.test", "admin@example.test", agreedToTerms: false, TestContext.Current.CancellationToken));
        Assert.Equal(0, issuer.Calls);
    }

    [Fact]
    public async Task RequestCertificate_SavesCertificateAndActivatesIt()
    {
        using var directory = new TemporaryDirectory();
        var issuer = new FakeLetsEncryptAcmeIssuer();
        using var service = CreateService(directory.Path, issuer, out var registry);

        var status = await service.RequestCertificateAsync("MCP.Example.Test.", "Admin@Example.Test", agreedToTerms: true, TestContext.Current.CancellationToken);

        Assert.True(status.HasActiveCertificate);
        Assert.Equal("mcp.example.test", status.ActiveDomain);
        Assert.Equal("mcp.example.test", issuer.LastDomain);
        Assert.Equal("admin@example.test", issuer.LastEmail);
        Assert.Equal(1, issuer.Calls);
        using var selected = registry.SelectCertificate("mcp.example.test")!;
        Assert.NotNull(selected);
        Assert.True(File.Exists(Path.Combine(directory.Path, "acme", "certificate.pfx")));
        var reloadedStore = new LetsEncryptStore(directory.Path);
        Assert.Equal("mcp.example.test", reloadedStore.GetSettings().ActiveDomain);
    }

    [Fact]
    public async Task FailedReplacement_KeepsExistingCertificateActive()
    {
        using var directory = new TemporaryDirectory();
        var issuer = new FakeLetsEncryptAcmeIssuer();
        using var service = CreateService(directory.Path, issuer, out _);
        await service.RequestCertificateAsync("first.example.test", "admin@example.test", agreedToTerms: true, TestContext.Current.CancellationToken);
        issuer.Failure = new InvalidOperationException("Let's Encrypt HTTP-01 validation failed.");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RequestCertificateAsync("second.example.test", "admin@example.test", agreedToTerms: true, TestContext.Current.CancellationToken));

        var status = service.GetStatus();
        Assert.True(status.HasActiveCertificate);
        Assert.Equal("first.example.test", status.ActiveDomain);
        Assert.Equal("second.example.test", status.RequestedDomain);
        Assert.Contains("HTTP-01 validation failed", status.LastError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RenewIfNeeded_RenewsCertificateInsideThreshold()
    {
        using var directory = new TemporaryDirectory();
        var issuer = new FakeLetsEncryptAcmeIssuer { ExpiresInDays = 5 };
        using var service = CreateService(directory.Path, issuer, out _);
        await service.RequestCertificateAsync("mcp.example.test", "admin@example.test", agreedToTerms: true, TestContext.Current.CancellationToken);

        await service.RenewIfNeededAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, issuer.Calls);
    }

    [Fact]
    public async Task RenewIfNeeded_RenewsExpiredCertificateEvenWhenItNoLongerServes()
    {
        using var directory = new TemporaryDirectory();
        var store = new LetsEncryptStore(directory.Path);
        store.SaveSettings(new LetsEncryptSettings
        {
            RequestedDomain = "mcp.example.test",
            Email = "admin@example.test",
            ActiveDomain = "mcp.example.test"
        });
        store.SaveCertificatePfx(TestCertificateFactory.CreatePfx(
            "mcp.example.test",
            "mcp.example.test",
            DateTimeOffset.UtcNow.AddDays(-60),
            DateTimeOffset.UtcNow.AddDays(-1)));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();
        using var registry = new LetsEncryptCertificateRegistry(configuration, store);
        var issuer = new FakeLetsEncryptAcmeIssuer { ExpiresInDays = 90 };
        using var service = new LetsEncryptCertificateService(
            store,
            registry,
            issuer,
            Options.Create(new LetsEncryptOptions { RenewalDaysBeforeExpiry = 30, RenewalCheckHours = 12 }),
            NullLogger<LetsEncryptCertificateService>.Instance);
        Assert.Null(registry.GetActiveCertificateInfo());

        await service.RenewIfNeededAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, issuer.Calls);
        Assert.True(service.GetStatus().HasActiveCertificate);
    }

    private static LetsEncryptCertificateService CreateService(
        string dataDirectory,
        FakeLetsEncryptAcmeIssuer issuer,
        out LetsEncryptCertificateRegistry registry)
    {
        var store = new LetsEncryptStore(dataDirectory);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();
        registry = new LetsEncryptCertificateRegistry(configuration, store);
        var options = Options.Create(new LetsEncryptOptions { RenewalDaysBeforeExpiry = 30, RenewalCheckHours = 12 });
        return new LetsEncryptCertificateService(
            store,
            registry,
            issuer,
            options,
            NullLogger<LetsEncryptCertificateService>.Instance);
    }
}
