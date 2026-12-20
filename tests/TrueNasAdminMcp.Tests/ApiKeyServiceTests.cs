using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;
using TrueNasAdminMcp.Security;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class ApiKeyServiceTests
{
    [Fact]
    public async Task CreatedKey_ValidatesWithoutStoringPlaintext()
    {
        using var directory = new TemporaryDirectory();
        using var service = CreateService(directory.Path);

        var created = await service.CreateAsync("Test client", ApiKeyRoles.McpClient, 90, TestContext.Current.CancellationToken);
        var validated = await service.ValidateAsync(created.Token, TestContext.Current.CancellationToken);

        Assert.StartsWith("tmcp_", created.Token, StringComparison.Ordinal);
        Assert.Equal(ApiKeyRoles.McpClient, validated?.Role);
        Assert.Equal("Test client", validated?.Name);
        Assert.DoesNotContain(created.Token, await File.ReadAllTextAsync(Path.Combine(directory.Path, "keys.json"), TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RevokedKey_IsRejectedImmediately()
    {
        using var directory = new TemporaryDirectory();
        using var service = CreateService(directory.Path);
        var created = await service.CreateAsync("Temporary", ApiKeyRoles.McpClient, null, TestContext.Current.CancellationToken);

        Assert.True(await service.RevokeAsync(created.Record.Id, TestContext.Current.CancellationToken));
        Assert.Null(await service.ValidateAsync(created.Token, TestContext.Current.CancellationToken));
        Assert.False(await service.RevokeAsync(created.Record.Id, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task OneDayExpiration_IsSupported()
    {
        using var directory = new TemporaryDirectory();
        using var service = CreateService(directory.Path);
        var before = DateTimeOffset.UtcNow;

        var created = await service.CreateAsync("Short lived", ApiKeyRoles.McpClient, 1, TestContext.Current.CancellationToken);

        Assert.NotNull(created.Record.ExpiresUtc);
        Assert.InRange(created.Record.ExpiresUtc!.Value, before.AddDays(1).AddSeconds(-1), DateTimeOffset.UtcNow.AddDays(1).AddSeconds(1));
    }

    [Fact]
    public async Task ManagedKey_SurvivesServiceRestart()
    {
        using var directory = new TemporaryDirectory();
        CreatedApiKey created;
        using (var service = CreateService(directory.Path))
        {
            created = await service.CreateAsync("Persistent", ApiKeyRoles.Administrator, 30, TestContext.Current.CancellationToken);
        }

        using var reloaded = CreateService(directory.Path);
        var validated = await reloaded.ValidateAsync(created.Token, TestContext.Current.CancellationToken);
        Assert.Equal(ApiKeyRoles.Administrator, validated?.Role);
    }

    [Fact]
    public async Task BootstrapKey_IsAdministrator()
    {
        using var directory = new TemporaryDirectory();
        using var service = CreateService(directory.Path);

        var validated = await service.ValidateAsync("integration-test-token-0123456789abcdef", TestContext.Current.CancellationToken);

        Assert.Equal("bootstrap", validated?.Id);
        Assert.Equal(ApiKeyRoles.Administrator, validated?.Role);
    }

    [Fact]
    public async Task DuplicateActiveNames_AreRejected()
    {
        using var directory = new TemporaryDirectory();
        using var service = CreateService(directory.Path);
        await service.CreateAsync("Duplicate", ApiKeyRoles.McpClient, null, TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateAsync("duplicate", ApiKeyRoles.McpClient, null, TestContext.Current.CancellationToken));
    }

    private static ApiKeyService CreateService(string dataDirectory)
    {
        return new ApiKeyService(Options.Create(new McpOptions
        {
            BearerToken = "integration-test-token-0123456789abcdef",
            DataDirectory = dataDirectory
        }));
    }
}
