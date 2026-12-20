using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;
using TrueNasAdminMcp.Security;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class AdminCredentialServiceTests
{
    [Fact]
    public async Task StoredCredential_ValidatesAndPersistsWithoutPlaintext()
    {
        using var directory = new TemporaryDirectory();
        string sessionStamp;
        using (var service = CreateService(directory.Path))
        {
            Assert.False(service.IsPasswordSignInEnabled);
            var snapshot = await service.SetAsync("local-admin", "correct-horse-battery", TestContext.Current.CancellationToken);
            Assert.Equal("local-admin", snapshot.Username);
            Assert.True(service.IsPasswordSignInEnabled);
            Assert.False(service.IsManagedByConfiguration);

            var validated = await service.ValidateAsync("LOCAL-ADMIN", "correct-horse-battery", TestContext.Current.CancellationToken);
            Assert.NotNull(validated);
            Assert.Equal("local-admin", validated.Username);
            Assert.Null(await service.ValidateAsync("local-admin", "wrong-password", TestContext.Current.CancellationToken));
            Assert.Null(await service.ValidateAsync("other-admin", "correct-horse-battery", TestContext.Current.CancellationToken));
            sessionStamp = service.GetSessionStamp()!;
            Assert.True(service.ValidateSessionStamp(sessionStamp));

            var stored = await File.ReadAllTextAsync(Path.Combine(directory.Path, "admin-credentials.json"), TestContext.Current.CancellationToken);
            Assert.DoesNotContain("correct-horse-battery", stored, StringComparison.Ordinal);
        }

        using var reloaded = CreateService(directory.Path);
        Assert.True(reloaded.IsPasswordSignInEnabled);
        Assert.True(reloaded.ValidateSessionStamp(sessionStamp));
        Assert.NotNull(await reloaded.ValidateAsync("local-admin", "correct-horse-battery", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task UpdatingPassword_InvalidatesPreviousSessionStamp()
    {
        using var directory = new TemporaryDirectory();
        using var service = CreateService(directory.Path);
        await service.SetAsync("admin", "first-password", TestContext.Current.CancellationToken);
        var oldStamp = service.GetSessionStamp();

        await service.SetAsync("renamed-admin", "second-password", TestContext.Current.CancellationToken);
        var newStamp = service.GetSessionStamp();

        Assert.NotEqual(oldStamp, newStamp);
        Assert.False(service.ValidateSessionStamp(oldStamp));
        Assert.True(service.ValidateSessionStamp(newStamp));
        Assert.Null(await service.ValidateAsync("admin", "first-password", TestContext.Current.CancellationToken));
        Assert.NotNull(await service.ValidateAsync("renamed-admin", "second-password", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ConfiguredCredentials_AreAuthoritativeAndNotWrittenToDisk()
    {
        using var directory = new TemporaryDirectory();
        using var service = CreateService(directory.Path, "config-admin", "configured-password");

        Assert.True(service.IsPasswordSignInEnabled);
        Assert.True(service.IsManagedByConfiguration);
        Assert.NotNull(await service.ValidateAsync("config-admin", "configured-password", TestContext.Current.CancellationToken));
        Assert.Null(await service.ValidateAsync("config-admin", "configured-password-wrong", TestContext.Current.CancellationToken));
        Assert.False(File.Exists(Path.Combine(directory.Path, "admin-credentials.json")));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SetAsync("other-admin", "another-password", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("", "valid-password")]
    [InlineData("admin", "short")]
    [InlineData("admin", "        ")]
    public async Task InvalidCredentials_AreRejected(string username, string password)
    {
        using var directory = new TemporaryDirectory();
        using var service = CreateService(directory.Path);

        await Assert.ThrowsAsync<ArgumentException>(() => service.SetAsync(username, password, TestContext.Current.CancellationToken));
        Assert.False(service.IsPasswordSignInEnabled);
    }

    private static AdminCredentialService CreateService(string dataDirectory, string adminUsername = "", string adminPassword = "")
    {
        return new AdminCredentialService(
            Options.Create(new McpOptions
            {
                DataDirectory = dataDirectory,
                AdminUsername = adminUsername,
                AdminPassword = adminPassword
            }),
            NullLogger<AdminCredentialService>.Instance);
    }
}
