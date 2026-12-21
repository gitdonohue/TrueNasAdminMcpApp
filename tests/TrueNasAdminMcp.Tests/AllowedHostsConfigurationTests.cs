using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TrueNasAdminMcp.Configuration;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class AdditionalAllowedHostsApplicationFactory : McpApplicationFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AllowedHosts"] = "localhost;127.0.0.1",
                ["AllowedHostsAdditional:0"] = "192.168.1.50",
                ["AllowedHostsAdditional:1"] = "truenas.local",
                ["AllowedHostsAdditional:2"] = "*.example.com"
            });
        });
    }
}

public sealed class AllowedHostsConfigurationTests : IClassFixture<AdditionalAllowedHostsApplicationFactory>
{
    private readonly AdditionalAllowedHostsApplicationFactory _factory;

    public AllowedHostsConfigurationTests(AdditionalAllowedHostsApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AdditionalAllowedHosts_AreAcceptedByHostFiltering()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = _factory.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.Host = "192.168.1.50:8081";
        using var accepted = await client.SendAsync(request, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);

        using var wildcardRequest = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        wildcardRequest.Headers.Host = "truenas-mcp.example.com";
        using var wildcardAccepted = await client.SendAsync(wildcardRequest, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, wildcardAccepted.StatusCode);

        using var rejectedRequest = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        rejectedRequest.Headers.Host = "not-allowed.example";
        using var rejected = await client.SendAsync(rejectedRequest, cancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
    }

    [Fact]
    public void GetCombinedHosts_PrependsAdditionalHostsAndKeepsConfiguredHosts()
    {
        var configuration = BuildConfiguration(new Dictionary<string, string?>
        {
            ["AllowedHosts"] = "localhost;127.0.0.1",
            ["AllowedHostsAdditional:0"] = "192.168.1.10",
            ["AllowedHostsAdditional:1"] = "truenas.local"
        });

        Assert.Equal(
            new[] { "192.168.1.10", "truenas.local", "localhost", "127.0.0.1" },
            AllowedHostsConfiguration.GetCombinedHosts(configuration));
    }

    [Fact]
    public void GetCombinedHosts_DeduplicatesAndIgnoresBlankValues()
    {
        var configuration = BuildConfiguration(new Dictionary<string, string?>
        {
            ["AllowedHosts"] = "localhost;192.168.1.10",
            ["AllowedHostsAdditional:0"] = "192.168.1.10",
            ["AllowedHostsAdditional:1"] = " ",
            ["AllowedHostsAdditional:2"] = "truenas.local"
        });

        Assert.Equal(
            new[] { "192.168.1.10", "truenas.local", "localhost" },
            AllowedHostsConfiguration.GetCombinedHosts(configuration));
    }

    [Fact]
    public void GetCombinedHosts_KeepsConfiguredHostsWhenNoAdditionalConfigured()
    {
        var configuration = BuildConfiguration(new Dictionary<string, string?>
        {
            ["AllowedHosts"] = "localhost;127.0.0.1"
        });

        Assert.Equal(
            new[] { "localhost", "127.0.0.1" },
            AllowedHostsConfiguration.GetCombinedHosts(configuration));
    }

    private static IConfiguration BuildConfiguration(Dictionary<string, string?> values)
    {
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }
}
