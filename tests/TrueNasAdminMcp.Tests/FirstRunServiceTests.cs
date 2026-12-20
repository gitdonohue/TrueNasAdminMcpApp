using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;
using TrueNasAdminMcp.Security;
using TrueNasAdminMcp.TrueNas;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class FirstRunServiceTests
{
    [Fact]
    public async Task Setup_CreatesAdministratorAndPersistsConfiguration()
    {
        using var directory = new TemporaryDirectory();
        var mcpOptions = Options.Create(new McpOptions { DataDirectory = directory.Path });
        var trueNasOptions = new TrueNasOptionsProvider(Options.Create(new TrueNasOptions()));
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
        Assert.Equal("1-secret", trueNasOptions.Current.ApiKey);
        Assert.NotNull(await apiKeys.ValidateAsync(created.Token, TestContext.Current.CancellationToken));
        Assert.DoesNotContain("1-secret", await File.ReadAllTextAsync(FirstRunSettings.SettingsPath(directory.Path), TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal("1-secret", await File.ReadAllTextAsync(FirstRunSettings.ApiKeyPath(directory.Path), TestContext.Current.CancellationToken));

        var restartedOptions = Options.Create(new TrueNasOptions());
        FirstRunSettings.ApplySavedSettings(restartedOptions.Value, directory.Path);
        OptionsValidation.ValidateTrueNas(restartedOptions.Value);
        Assert.Equal("1-secret", restartedOptions.Value.ApiKey);
        Assert.Equal("nas.local", new Uri(restartedOptions.Value.Uri).Host);
        using var restartedKeys = new ApiKeyService(mcpOptions);
        var restarted = new FirstRunService(mcpOptions, new TrueNasOptionsProvider(restartedOptions), restartedKeys);
        Assert.False(restarted.IsSetupRequired());
        Assert.Null(restarted.SetupCode);
    }

    [Fact]
    public async Task Setup_DefaultsAutoLockdownToOneHour()
    {
        using var directory = new TemporaryDirectory();
        var start = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var time = new ManualTimeProvider(start);
        var mcpOptions = Options.Create(new McpOptions { DataDirectory = directory.Path });
        var trueNasOptions = new TrueNasOptionsProvider(Options.Create(new TrueNasOptions()));
        using var apiKeys = new ApiKeyService(mcpOptions);
        using var policy = new McpAccessPolicy(mcpOptions, NullLogger<McpAccessPolicy>.Instance, time);
        var firstRun = new FirstRunService(mcpOptions, trueNasOptions, apiKeys, accessPolicy: policy);

        await firstRun.CompleteAsync(new FirstRunSetupInput
        {
            SetupCode = firstRun.SetupCode!,
            TrueNasUri = "wss://nas.local/api/current",
            Username = "admin",
            ApiKey = "1-secret"
        }, TestContext.Current.CancellationToken);

        Assert.Equal(60, policy.AutoLockdownMinutes);
        Assert.Equal(start.AddHours(1), policy.AutoLockdownAtUtc);
        Assert.False(policy.Lockdown);
    }

    [Fact]
    public async Task Setup_CanKeepMcpOnIndefinitely()
    {
        using var directory = new TemporaryDirectory();
        var start = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var time = new ManualTimeProvider(start);
        var mcpOptions = Options.Create(new McpOptions { DataDirectory = directory.Path });
        var trueNasOptions = new TrueNasOptionsProvider(Options.Create(new TrueNasOptions()));
        using var apiKeys = new ApiKeyService(mcpOptions);
        using var policy = new McpAccessPolicy(mcpOptions, NullLogger<McpAccessPolicy>.Instance, time);
        var firstRun = new FirstRunService(mcpOptions, trueNasOptions, apiKeys, accessPolicy: policy);

        await firstRun.CompleteAsync(new FirstRunSetupInput
        {
            SetupCode = firstRun.SetupCode!,
            TrueNasUri = "wss://nas.local/api/current",
            Username = "admin",
            ApiKey = "1-secret",
            AutoLockdownMinutes = null
        }, TestContext.Current.CancellationToken);

        Assert.Null(policy.AutoLockdownMinutes);
        Assert.Null(policy.AutoLockdownAtUtc);
        time.Advance(TimeSpan.FromDays(30));
        Assert.False(await policy.EnforceAutoLockdownAsync(TestContext.Current.CancellationToken));
        Assert.False(policy.Lockdown);
    }

    [Fact]
    public void SavedSettings_OverrideConfiguredApiKeyAndMode()
    {
        using var directory = new TemporaryDirectory();
        FirstRunSettings.Save(
            directory.Path,
            new FirstRunSettings
            {
                Uri = "wss://nas.example.test/api/current",
                Username = "saved-admin",
                AllowInsecureCertificate = true,
                ReadOnly = true
            },
            "1-saved-key");

        var options = new TrueNasOptions
        {
            Uri = "wss://configured.example.test/api/current",
            Username = "configured-admin",
            ApiKey = "1-configured-key",
            ApiKeyFile = "/run/secrets/truenas_api_key"
        };
        FirstRunSettings.ApplySavedSettings(options, directory.Path);
        OptionsValidation.ValidateTrueNas(options);

        Assert.Equal("wss://nas.example.test/api/current", options.Uri);
        Assert.Equal("saved-admin", options.Username);
        Assert.Equal("1-saved-key", options.ApiKey);
        Assert.Equal(FirstRunSettings.ApiKeyPath(directory.Path), options.ApiKeyFile);
        Assert.True(options.AllowInsecureCertificate);
        Assert.True(options.ReadOnly);
    }
}
