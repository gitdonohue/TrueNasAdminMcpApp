using TrueNasAdminMcp.TrueNas;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class TrueNasMethodTests
{
    [Theory]
    [InlineData("pool.query", true)]
    [InlineData("system.info", true)]
    [InlineData("update.status", true)]
    [InlineData("core.get_jobs", true)]
    [InlineData("filesystem.listdir", true)]
    [InlineData("pool.dataset.create", false)]
    [InlineData("service.stop", false)]
    [InlineData("system.reboot", false)]
    public void IsReadOnly_ClassifiesMethods(string method, bool expected)
    {
        Assert.Equal(expected, TrueNasMethod.IsReadOnly(method));
    }

    [Theory]
    [InlineData("pool.query", true)]
    [InlineData("pool.dataset.create", true)]
    [InlineData("Pool.Query", false)]
    [InlineData("pool", false)]
    [InlineData("pool..query", false)]
    [InlineData("pool.query;system.reboot", false)]
    public void Validate_EnforcesMethodNameSyntax(string method, bool valid)
    {
        if (valid)
        {
            TrueNasMethod.Validate(method);
        }
        else
        {
            Assert.Throws<ArgumentException>(() => TrueNasMethod.Validate(method));
        }
    }
}
