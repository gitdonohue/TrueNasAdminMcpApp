using System.Net;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class McpAdminPathBaseTests : IClassFixture<McpApplicationFactory>
{
    private readonly McpApplicationFactory _factory;

    public McpAdminPathBaseTests(McpApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task McpAdminRoot_RedirectsToAdminKeys()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = _factory.CreateClient(new() { AllowAutoRedirect = false });

        using var response = await client.GetAsync("/mcp-admin", cancellationToken);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/mcp-admin/Admin/Keys", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task McpAdminPrefix_ServesAdminPagesFormsAssetsAndSessions()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = _factory.CreateClient(new() { AllowAutoRedirect = false });

        using var unauthenticated = await client.GetAsync("/mcp-admin/Admin/Keys", cancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, unauthenticated.StatusCode);
        Assert.Contains("/mcp-admin/Admin/Login", unauthenticated.Headers.Location?.ToString(), StringComparison.OrdinalIgnoreCase);

        var loginPage = await client.GetStringAsync("/mcp-admin/Admin/Login", cancellationToken);
        Assert.Contains("name=\"__RequestVerificationToken\"", loginPage, StringComparison.Ordinal);
        Assert.Contains("name=\"Username\"", loginPage, StringComparison.Ordinal);

        using var loginResponse = await client.PostAsync("/mcp-admin/Admin/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Token"] = McpApplicationFactory.BearerToken,
            ["__RequestVerificationToken"] = WebAdminIntegrationTests.GetAntiforgeryToken(loginPage)
        }), cancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, loginResponse.StatusCode);
        Assert.Equal("/mcp-admin/Admin/Keys", loginResponse.Headers.Location?.OriginalString);

        var keysPage = await client.GetStringAsync("/mcp-admin/Admin/Keys", cancellationToken);
        Assert.Contains("API keys", keysPage, StringComparison.Ordinal);
        Assert.Contains("action=\"/mcp-admin/Admin/Keys?handler=Create\"", keysPage, StringComparison.Ordinal);
        Assert.Contains("href=\"/mcp-admin/Admin/Activity\"", keysPage, StringComparison.Ordinal);
        Assert.Contains("href=\"/mcp-admin/css/admin.css", keysPage, StringComparison.Ordinal);
        Assert.Contains("src=\"/mcp-admin/js/admin.js", keysPage, StringComparison.Ordinal);

        using var css = await client.GetAsync("/mcp-admin/css/admin.css", cancellationToken);
        using var javascript = await client.GetAsync("/mcp-admin/js/admin.js", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, css.StatusCode);
        Assert.Equal("text/css", css.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.OK, javascript.StatusCode);
        Assert.Equal("text/javascript", javascript.Content.Headers.ContentType?.MediaType);

        using var directKeys = await client.GetAsync("/Admin/Keys", cancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, directKeys.StatusCode);
        Assert.Contains("/Admin/Login", directKeys.Headers.Location?.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/mcp-admin", directKeys.Headers.Location?.ToString(), StringComparison.OrdinalIgnoreCase);
    }
}
