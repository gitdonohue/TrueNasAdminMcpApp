using Microsoft.Extensions.Configuration;
using TrueNasAdminMcp.Configuration;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class SetupUrlBuilderTests
{
    [Fact]
    public void Build_PrefersConfiguredPublicBaseUrlAndIncludesCodeQueryParameter()
    {
        var configuration = Build(new Dictionary<string, string?>
        {
            ["Mcp:PublicBaseUrl"] = "https://truenas.example.com/",
            ["AllowedHosts"] = "nas.local;localhost"
        });

        var url = SetupUrlBuilder.Build(configuration, "setup-abc_123");

        Assert.Equal("https://truenas.example.com/Setup?code=setup-abc_123", url);
    }

    [Fact]
    public void Build_UsesHttpPortAndCodeOnAllowedHost()
    {
        var configuration = Build(new Dictionary<string, string?>
        {
            ["Mcp:HttpPort"] = "8081",
            ["AllowedHosts"] = "nas.local;localhost"
        });

        Assert.Equal("http://nas.local:8081/Setup?code=setup-abc_123", SetupUrlBuilder.Build(configuration, "setup-abc_123"));
    }

    [Fact]
    public void Build_SkipsPlaceholderHostsAndFallsBackToLocalhost()
    {
        var withAllowedHost = Build(new Dictionary<string, string?>
        {
            ["AllowedHosts"] = "CHANGE_ME_DNS_NAME;192.168.1.10;localhost",
            ["Mcp:HttpPort"] = "9081"
        });
        Assert.Equal("http://192.168.1.10:9081/Setup?code=setup-test", SetupUrlBuilder.Build(withAllowedHost, "setup-test"));

        var wildcardHost = Build(new Dictionary<string, string?>
        {
            ["AllowedHosts"] = "*",
            ["Mcp:HttpPort"] = "8081"
        });
        Assert.Equal("http://localhost:8081/Setup?code=setup-test", SetupUrlBuilder.Build(wildcardHost, "setup-test"));
    }

    [Fact]
    public void Build_PrefersAdditionalAllowedHostsBeforeLocalHosts()
    {
        var configuration = Build(new Dictionary<string, string?>
        {
            ["Mcp:HttpPort"] = "8081",
            ["AllowedHosts"] = "localhost;127.0.0.1",
            ["AllowedHostsAdditional:0"] = "192.168.1.10",
            ["AllowedHostsAdditional:1"] = "truenas.local"
        });

        Assert.Equal("http://192.168.1.10:8081/Setup?code=setup-test", SetupUrlBuilder.Build(configuration, "setup-test"));
    }

    private static IConfiguration Build(Dictionary<string, string?> values)
    {
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }
}
