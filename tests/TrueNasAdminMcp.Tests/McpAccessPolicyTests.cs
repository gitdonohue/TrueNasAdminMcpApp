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
            Assert.False(policy.AllowHttpMcp);
            Assert.False(policy.AllowAnonymousMcp);
            Assert.False(policy.Lockdown);

            await policy.SetHttpAsync(true, TestContext.Current.CancellationToken);
            Assert.True(policy.AllowHttpMcp);
            Assert.False(policy.AllowAnonymousMcp);

            await policy.SetAnonymousAsync(true, TestContext.Current.CancellationToken);
            Assert.True(policy.AllowHttpMcp);
            Assert.True(policy.AllowAnonymousMcp);

            await policy.SetLockdownAsync(true, TestContext.Current.CancellationToken);
            Assert.True(policy.Lockdown);
        }

        using var reloaded = new McpAccessPolicy(options, NullLogger<McpAccessPolicy>.Instance);
        Assert.True(reloaded.AllowHttpMcp);
        Assert.True(reloaded.AllowAnonymousMcp);
        Assert.True(reloaded.Lockdown);
        Assert.True(File.Exists(Path.Combine(directory.Path, "mcp-access.json")));
    }
}
