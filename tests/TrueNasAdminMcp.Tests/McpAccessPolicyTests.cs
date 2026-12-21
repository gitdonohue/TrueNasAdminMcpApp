using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;
using TrueNasAdminMcp.Security;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class McpAccessPolicyTests
{
    [Fact]
    public async Task Toggles_DefaultOffAndPersistAcrossRestart()
    {
        using var directory = new TemporaryDirectory();
        var options = Options.Create(new McpOptions { DataDirectory = directory.Path });
        using (var policy = new McpAccessPolicy(options, NullLogger<McpAccessPolicy>.Instance))
        {
            Assert.False(policy.HostOnly);
            Assert.False(policy.AllowAnonymousMcp);
            Assert.False(policy.Lockdown);
            Assert.Equal(60, policy.AutoLockdownMinutes);
            Assert.NotNull(policy.AutoLockdownAtUtc);

            await policy.SetHostOnlyAsync(true, TestContext.Current.CancellationToken);
            Assert.True(policy.HostOnly);
            Assert.False(policy.AllowAnonymousMcp);

            await policy.SetAnonymousAsync(true, TestContext.Current.CancellationToken);
            Assert.True(policy.HostOnly);
            Assert.True(policy.AllowAnonymousMcp);

            await policy.SetLockdownAsync(true, TestContext.Current.CancellationToken);
            Assert.True(policy.Lockdown);
            Assert.Null(policy.AutoLockdownAtUtc);
        }

        using var reloaded = new McpAccessPolicy(options, NullLogger<McpAccessPolicy>.Instance);
        Assert.True(reloaded.HostOnly);
        Assert.True(reloaded.AllowAnonymousMcp);
        Assert.True(reloaded.Lockdown);
        Assert.Equal(60, reloaded.AutoLockdownMinutes);
        Assert.True(File.Exists(Path.Combine(directory.Path, "mcp-access.json")));
    }

    [Fact]
    public async Task DefaultTimer_IsOneHour_AndAutoLocksWhenExpired()
    {
        using var directory = new TemporaryDirectory();
        var start = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var time = new ManualTimeProvider(start);
        var options = Options.Create(new McpOptions { DataDirectory = directory.Path });
        using (var policy = new McpAccessPolicy(options, NullLogger<McpAccessPolicy>.Instance, time))
        {
            Assert.Equal(60, policy.AutoLockdownMinutes);
            Assert.Equal(start.AddHours(1), policy.AutoLockdownAtUtc);
            Assert.False(policy.Lockdown);

            time.Advance(TimeSpan.FromMinutes(59));
            Assert.False(await policy.EnforceAutoLockdownAsync(TestContext.Current.CancellationToken));
            Assert.False(policy.Lockdown);

            time.Advance(TimeSpan.FromMinutes(1));
            Assert.True(policy.Lockdown);
            Assert.Null(policy.AutoLockdownAtUtc);
            Assert.True(await policy.EnforceAutoLockdownAsync(TestContext.Current.CancellationToken));
            Assert.False(await policy.EnforceAutoLockdownAsync(TestContext.Current.CancellationToken));
        }

        using var reloaded = new McpAccessPolicy(options, NullLogger<McpAccessPolicy>.Instance, time);
        Assert.True(reloaded.Lockdown);
        Assert.Equal(60, reloaded.AutoLockdownMinutes);
        Assert.Null(reloaded.AutoLockdownAtUtc);
    }

    [Fact]
    public async Task IndefiniteOption_StaysUnlockedUntilManualLockdown()
    {
        using var directory = new TemporaryDirectory();
        var start = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var time = new ManualTimeProvider(start);
        var options = Options.Create(new McpOptions { DataDirectory = directory.Path });
        using (var policy = new McpAccessPolicy(options, NullLogger<McpAccessPolicy>.Instance, time))
        {
            await policy.SetAutoLockdownAsync(null, TestContext.Current.CancellationToken);
            Assert.Null(policy.AutoLockdownMinutes);
            Assert.Null(policy.AutoLockdownAtUtc);

            time.Advance(TimeSpan.FromDays(365));
            Assert.False(await policy.EnforceAutoLockdownAsync(TestContext.Current.CancellationToken));
            Assert.False(policy.Lockdown);

            await policy.SetLockdownAsync(true, TestContext.Current.CancellationToken);
            Assert.True(policy.Lockdown);
            time.Advance(TimeSpan.FromDays(365));
            Assert.False(await policy.EnforceAutoLockdownAsync(TestContext.Current.CancellationToken));
            Assert.True(policy.Lockdown);

            await policy.SetLockdownAsync(false, TestContext.Current.CancellationToken);
            Assert.False(policy.Lockdown);
            Assert.Null(policy.AutoLockdownAtUtc);
        }

        using var reloaded = new McpAccessPolicy(options, NullLogger<McpAccessPolicy>.Instance, time);
        Assert.Null(reloaded.AutoLockdownMinutes);
        Assert.Null(reloaded.AutoLockdownAtUtc);
        Assert.False(reloaded.Lockdown);
    }

    [Fact]
    public async Task LiftingLockdown_RestartsTimer_AndTimerChangesApplyFromNow()
    {
        using var directory = new TemporaryDirectory();
        var start = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var time = new ManualTimeProvider(start);
        var options = Options.Create(new McpOptions { DataDirectory = directory.Path });
        using var policy = new McpAccessPolicy(options, NullLogger<McpAccessPolicy>.Instance, time);

        await policy.SetLockdownAsync(true, TestContext.Current.CancellationToken);
        Assert.Null(policy.AutoLockdownAtUtc);
        time.Advance(TimeSpan.FromHours(5));
        Assert.False(await policy.EnforceAutoLockdownAsync(TestContext.Current.CancellationToken));

        await policy.SetLockdownAsync(false, TestContext.Current.CancellationToken);
        Assert.Equal(time.GetUtcNow().AddMinutes(60), policy.AutoLockdownAtUtc);

        time.Advance(TimeSpan.FromMinutes(30));
        await policy.SetAutoLockdownAsync(30, TestContext.Current.CancellationToken);
        Assert.Equal(time.GetUtcNow().AddMinutes(30), policy.AutoLockdownAtUtc);

        time.Advance(TimeSpan.FromMinutes(29));
        Assert.False(await policy.EnforceAutoLockdownAsync(TestContext.Current.CancellationToken));
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.True(await policy.EnforceAutoLockdownAsync(TestContext.Current.CancellationToken));
        Assert.True(policy.Lockdown);
    }

    [Fact]
    public async Task ExtendAutoLockdown_AddsTimeToCurrentDeadline_AndPersists()
    {
        using var directory = new TemporaryDirectory();
        var start = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var time = new ManualTimeProvider(start);
        var options = Options.Create(new McpOptions { DataDirectory = directory.Path });
        using (var policy = new McpAccessPolicy(options, NullLogger<McpAccessPolicy>.Instance, time))
        {
            await policy.SetAutoLockdownAsync(60, TestContext.Current.CancellationToken);
            time.Advance(TimeSpan.FromMinutes(20));
            Assert.Equal(start.AddMinutes(60), policy.AutoLockdownAtUtc);

            await policy.ExtendAutoLockdownAsync(15, TestContext.Current.CancellationToken);
            Assert.Equal(60, policy.AutoLockdownMinutes);
            Assert.Equal(start.AddMinutes(75), policy.AutoLockdownAtUtc);
            Assert.False(policy.Lockdown);
        }

        using (var reloaded = new McpAccessPolicy(options, NullLogger<McpAccessPolicy>.Instance, time))
        {
            Assert.Equal(60, reloaded.AutoLockdownMinutes);
            Assert.Equal(start.AddMinutes(75), reloaded.AutoLockdownAtUtc);
            time.Advance(TimeSpan.FromMinutes(54));
            Assert.False(await reloaded.EnforceAutoLockdownAsync(TestContext.Current.CancellationToken));
            time.Advance(TimeSpan.FromMinutes(1));
            Assert.True(await reloaded.EnforceAutoLockdownAsync(TestContext.Current.CancellationToken));
            Assert.True(reloaded.Lockdown);
        }
    }

    [Fact]
    public async Task ExtendAutoLockdown_RejectsLockedIndefiniteAndInvalidValues()
    {
        using var directory = new TemporaryDirectory();
        var start = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var time = new ManualTimeProvider(start);
        var options = Options.Create(new McpOptions { DataDirectory = directory.Path });
        using var policy = new McpAccessPolicy(options, NullLogger<McpAccessPolicy>.Instance, time);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            policy.ExtendAutoLockdownAsync(0, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            policy.ExtendAutoLockdownAsync(McpAccessPolicy.MaxAutoLockdownMinutes + 1, TestContext.Current.CancellationToken));

        await policy.SetLockdownAsync(true, TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            policy.ExtendAutoLockdownAsync(15, TestContext.Current.CancellationToken));
        Assert.Null(policy.AutoLockdownAtUtc);

        await policy.SetLockdownAsync(false, TestContext.Current.CancellationToken);
        await policy.SetAutoLockdownAsync(null, TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            policy.ExtendAutoLockdownAsync(15, TestContext.Current.CancellationToken));
        Assert.Null(policy.AutoLockdownAtUtc);

        await policy.SetAutoLockdownAsync(60, TestContext.Current.CancellationToken);
        time.Advance(TimeSpan.FromMinutes(61));
        var expired = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            policy.ExtendAutoLockdownAsync(15, TestContext.Current.CancellationToken));
        Assert.Contains("expired", expired.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(policy.Lockdown);
        Assert.Null(policy.AutoLockdownAtUtc);
    }

    [Fact]
    public async Task TimerValidation_RejectsOutOfRangeValues()
    {
        using var directory = new TemporaryDirectory();
        var options = Options.Create(new McpOptions { DataDirectory = directory.Path });
        using var policy = new McpAccessPolicy(options, NullLogger<McpAccessPolicy>.Instance);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            policy.SetAutoLockdownAsync(0, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            policy.SetAutoLockdownAsync(McpAccessPolicy.MaxAutoLockdownMinutes + 1, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void ExistingAccessFileWithoutTimer_DefaultsToOneHour_AndExplicitNullIsIndefinite()
    {
        using var directory = new TemporaryDirectory();
        var start = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var time = new ManualTimeProvider(start);
        var options = Options.Create(new McpOptions { DataDirectory = directory.Path });
        var path = Path.Combine(directory.Path, "mcp-access.json");

        File.WriteAllText(path, """{"hostOnly":true,"allowAnonymousMcp":false,"lockdown":false}""");
        using (var policy = new McpAccessPolicy(options, NullLogger<McpAccessPolicy>.Instance, time))
        {
            Assert.True(policy.HostOnly);
            Assert.Equal(60, policy.AutoLockdownMinutes);
            Assert.Equal(start.AddHours(1), policy.AutoLockdownAtUtc);
            Assert.False(policy.Lockdown);
        }

        File.WriteAllText(path, """{"hostOnly":false,"allowAnonymousMcp":false,"lockdown":false,"autoLockdownMinutes":null}""");
        using (var policy = new McpAccessPolicy(options, NullLogger<McpAccessPolicy>.Instance, time))
        {
            Assert.False(policy.HostOnly);
            Assert.Null(policy.AutoLockdownMinutes);
            Assert.Null(policy.AutoLockdownAtUtc);
            Assert.False(policy.Lockdown);
        }
    }

    [Fact]
    public void LegacyHttpSetting_IsIgnoredAndDefaultsHostOnlyOff()
    {
        using var directory = new TemporaryDirectory();
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        var options = Options.Create(new McpOptions { DataDirectory = directory.Path });
        var path = Path.Combine(directory.Path, "mcp-access.json");
        File.WriteAllText(path, """{"allowHttpMcp":true,"allowAnonymousMcp":false,"lockdown":false,"autoLockdownMinutes":60}""");

        using var policy = new McpAccessPolicy(options, NullLogger<McpAccessPolicy>.Instance, time);
        Assert.False(policy.HostOnly);
        Assert.False(policy.AllowAnonymousMcp);
    }

    [Fact]
    public void ExpiredPersistedTimer_LocksDownOnStartup()
    {
        using var directory = new TemporaryDirectory();
        var start = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var time = new ManualTimeProvider(start);
        var options = Options.Create(new McpOptions { DataDirectory = directory.Path });
        var path = Path.Combine(directory.Path, "mcp-access.json");
        var expired = start.AddMinutes(-1).ToString("O");
        File.WriteAllText(path, $$"""{"hostOnly":false,"allowAnonymousMcp":false,"lockdown":false,"autoLockdownMinutes":60,"autoLockdownAtUtc":"{{expired}}"}""");

        using var policy = new McpAccessPolicy(options, NullLogger<McpAccessPolicy>.Instance, time);
        Assert.True(policy.Lockdown);
        Assert.Null(policy.AutoLockdownAtUtc);
    }
}
