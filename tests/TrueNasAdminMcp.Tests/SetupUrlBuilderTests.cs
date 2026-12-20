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
            ["Mcp:PublicBaseUrl"] = "https://truenas.local:8443/",
            ["Mcp:HttpsPort"] = "9443",
            ["AllowedHosts"] = "nas.local;localhost"
        });

        var url = SetupUrlBuilder.Build(configuration, "setup-abc_123");

        Assert.Equal("https://truenas.local:8443/Setup?code=setup-abc_123", url);
    }

    [Fact]
    public void Build_UsesConcreteAllowedHostThenLocalhostFallback()
    {
        var withAllowedHost = Build(new Dictionary<string, string?>
        {
            ["AllowedHosts"] = "CHANGE_ME_DNS_NAME;nas.local;localhost",
            ["Mcp:HttpsPort"] = "9443"
        });
        Assert.Equal("https://nas.local:9443/Setup?code=setup-test", SetupUrlBuilder.Build(withAllowedHost, "setup-test"));

        var wildcardHost = Build(new Dictionary<string, string?>
        {
            ["AllowedHosts"] = "*",
            ["Mcp:HttpsPort"] = "8443"
        });
        Assert.Equal("https://localhost:8443/Setup?code=setup-test", SetupUrlBuilder.Build(wildcardHost, "setup-test"));
    }

    private static IConfiguration Build(Dictionary<string, string?> values)
    {
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }
}
