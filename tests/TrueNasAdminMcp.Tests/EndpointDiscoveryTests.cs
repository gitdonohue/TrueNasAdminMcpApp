using System.Net;
using Microsoft.Extensions.DependencyInjection;
using TrueNasAdminMcp.Security;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class EndpointDiscoverySetupTests : IClassFixture<DiscoveredEndpointSetupFactory>
{
    private readonly DiscoveredEndpointSetupFactory _factory;

    public EndpointDiscoverySetupTests(DiscoveredEndpointSetupFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SetupPage_PrefillsAutoDetectedTrueNasAddress()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var setupCode = _factory.Services.GetRequiredService<IFirstRunService>().SetupCode!;
        using var client = _factory.CreateHttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/Setup?code={Uri.EscapeDataString(setupCode)}");
        request.Headers.Host = "192.168.0.10:8443";
        using var response = await client.SendAsync(request, cancellationToken);
        var page = await response.Content.ReadAsStringAsync(cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("value=\"192.168.0.10:4443\"", page, StringComparison.Ordinal);
    }
}

public sealed class EndpointDiscoveryLoginTests : IClassFixture<DiscoveredEndpointLoginFactory>
{
    private readonly DiscoveredEndpointLoginFactory _factory;

    public EndpointDiscoveryLoginTests(DiscoveredEndpointLoginFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task LoginPage_PrefillsAutoDetectedTrueNasAddress()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
        var page = await client.GetStringAsync("/Admin/Login", cancellationToken);

        Assert.Contains("value=\"192.168.0.10:4443\"", page, StringComparison.Ordinal);
    }
}

public sealed class DiscoveredEndpointSetupFactory : McpApplicationFactory
{
    public override bool UseFirstRunConfiguration => true;

    public override string? DiscoveredTrueNasAddress => "192.168.0.10:4443";
}

public sealed class DiscoveredEndpointLoginFactory : McpApplicationFactory
{
    public override string? DiscoveredTrueNasAddress => "192.168.0.10:4443";
}
