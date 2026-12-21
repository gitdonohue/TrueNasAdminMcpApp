using System.Net;
using System.Text;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class ProductionHttpApplicationFactory : McpApplicationFactory
{
    public override string EnvironmentName => "Production";
}

public sealed class HttpOnlyHostingTests : IClassFixture<ProductionHttpApplicationFactory>
{
    private readonly ProductionHttpApplicationFactory _factory;

    public HttpOnlyHostingTests(ProductionHttpApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ProductionHttpListener_ServesAdminAndMcpWithoutHttpsRedirect()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = _factory.CreateClient(new() { AllowAutoRedirect = false });

        using var admin = await client.GetAsync("/Admin/Login", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, admin.StatusCode);
        Assert.False(admin.Headers.Contains("Strict-Transport-Security"));

        using var setup = await client.GetAsync("/Setup", cancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, setup.StatusCode);
        Assert.Contains("/Admin/Login", setup.Headers.Location?.ToString(), StringComparison.OrdinalIgnoreCase);

        using var mcpPost = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        };
        using var mcp = await client.SendAsync(mcpPost, cancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, mcp.StatusCode);

        using var health = await client.GetAsync("/health/live", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }

    [Fact]
    public async Task RootGet_RedirectsToAdminLogin()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = _factory.CreateClient(new() { AllowAutoRedirect = false });

        using var root = await client.GetAsync("/", cancellationToken);

        Assert.Equal(HttpStatusCode.Redirect, root.StatusCode);
        Assert.Equal("/Admin/Login", root.Headers.Location?.OriginalString);
    }
}
