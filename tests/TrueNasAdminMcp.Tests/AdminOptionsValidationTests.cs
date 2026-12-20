using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class AdminOptionsValidationTests
{
    [Fact]
    public void Mcp_AcceptsConfiguredAdminUsernameAndPassword()
    {
        var options = new McpOptions
        {
            AdminUsername = " admin ",
            AdminPassword = "a-strong-password"
        };

        OptionsValidation.ValidateMcp(options);

        Assert.Equal("admin", options.AdminUsername);
    }

    [Fact]
    public void Mcp_ResolvesAdminPasswordFromFile()
    {
        using var directory = new TemporaryDirectory();
        var passwordPath = Path.Combine(directory.Path, "admin_password");
        File.WriteAllText(passwordPath, "file-based-password\n");
        var options = new McpOptions
        {
            AdminUsername = "admin",
            AdminPasswordFile = passwordPath
        };

        OptionsValidation.ValidateMcp(options);

        Assert.Equal("file-based-password", options.AdminPassword);
    }

    [Fact]
    public void Mcp_RejectsIncompleteAdminCredentials()
    {
        Assert.Throws<OptionsValidationException>(() =>
            OptionsValidation.ValidateMcp(new McpOptions { AdminUsername = "admin" }));

        Assert.Throws<OptionsValidationException>(() =>
            OptionsValidation.ValidateMcp(new McpOptions { AdminPassword = "a-strong-password" }));
    }

    [Theory]
    [InlineData("admin", "short")]
    [InlineData("admin", "        ")]
    [InlineData("CHANGE_ME_USER", "a-strong-password")]
    [InlineData("admin", "REPLACE_WITH_PASSWORD")]
    public void Mcp_RejectsInvalidAdminCredentials(string username, string password)
    {
        Assert.Throws<OptionsValidationException>(() =>
            OptionsValidation.ValidateMcp(new McpOptions { AdminUsername = username, AdminPassword = password }));
    }
}
