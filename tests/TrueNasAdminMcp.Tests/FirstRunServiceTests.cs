using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;
using TrueNasAdminMcp.Security;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class FirstRunServiceTests
{
    [Fact]
    public async Task Setup_CreatesAdministratorAndPersistsConfiguration()
    {
        using var directory = new TemporaryDirectory();
        var mcpOptions = Options.Create(new McpOptions { DataDirectory = directory.Path });
        var trueNasOptions = Options.Create(new TrueNasOptions());
        using var apiKeys = new ApiKeyService(mcpOptions);
        var firstRun = new FirstRunService(mcpOptions, trueNasOptions, apiKeys);

        Assert.True(firstRun.IsSetupRequired());
        Assert.NotNull(firstRun.SetupCode);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => firstRun.CompleteAsync(new FirstRunSetupInput
        {
            SetupCode = "wrong-code",
            TrueNasUri = "wss://nas.local/api/current",
            Username = "admin",
            ApiKey = "1-secret"
        }, TestContext.Current.CancellationToken));

        var created = await firstRun.CompleteAsync(new FirstRunSetupInput
        {
            SetupCode = firstRun.SetupCode!,
            TrueNasUri = "wss://nas.local/api/current",
            Username = "admin",
            ApiKey = "1-secret",
            AllowInsecureCertificate = true
        }, TestContext.Current.CancellationToken);

        Assert.False(firstRun.IsSetupRequired());
        Assert.Equal("1-secret", trueNasOptions.Value.ApiKey);
        Assert.NotNull(await apiKeys.ValidateAsync(created.Token, TestContext.Current.CancellationToken));
        Assert.DoesNotContain("1-secret", await File.ReadAllTextAsync(FirstRunSettings.SettingsPath(directory.Path), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal("1-secret", await File.ReadAllTextAsync(FirstRunSettings.ApiKeyPath(directory.Path), TestContext.Current.CancellationToken));

        var restartedOptions = Options.Create(new TrueNasOptions());
        FirstRunSettings.ApplySavedSettings(restartedOptions.Value, directory.Path);
        OptionsValidation.ValidateTrueNas(restartedOptions.Value);
        Assert.Equal("1-secret", restartedOptions.Value.ApiKey);
        Assert.Equal("nas.local", new Uri(restartedOptions.Value.Uri).Host);
        using var restartedKeys = new ApiKeyService(mcpOptions);
        var restarted = new FirstRunService(mcpOptions, restartedOptions, restartedKeys);
        Assert.False(restarted.IsSetupRequired());
        Assert.Null(restarted.SetupCode);
    }
}
