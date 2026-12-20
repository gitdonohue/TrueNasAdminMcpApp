using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;
using TrueNasAdminMcp.Security;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class ActivityLogTests
{
    [Fact]
    public async Task Events_PersistAndReturnNewestFirstWithinRetention()
    {
        using var directory = new TemporaryDirectory();
        var options = Options.Create(new McpOptions { DataDirectory = directory.Path, ActivityRetention = 2 });
        using (var log = new ActivityLog(options, NullLogger<ActivityLog>.Instance))
        {
            await log.RecordAsync(new ActivityEvent { McpMethod = "first" }, TestContext.Current.CancellationToken);
            await log.RecordAsync(new ActivityEvent { McpMethod = "second" }, TestContext.Current.CancellationToken);
            await log.RecordAsync(new ActivityEvent { McpMethod = "third" }, TestContext.Current.CancellationToken);
        }

        using var reloaded = new ActivityLog(options, NullLogger<ActivityLog>.Instance);
        var events = reloaded.GetRecent();
        Assert.Equal(2, events.Count);
        Assert.Equal("third", events[0].McpMethod);
        Assert.Equal("second", events[1].McpMethod);
    }
}
