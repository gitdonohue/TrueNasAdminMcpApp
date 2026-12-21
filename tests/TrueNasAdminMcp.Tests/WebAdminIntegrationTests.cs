using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using TrueNasAdminMcp.Security;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class WebAdminIntegrationTests : IClassFixture<McpApplicationFactory>
{
    private static readonly Regex AntiforgeryExpression = new("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    internal static readonly Regex CreatedTokenExpression = new("id=\"created-token\" value=\"([^\"]+)\"", RegexOptions.CultureInvariant);
    private readonly McpApplicationFactory _factory;

    public WebAdminIntegrationTests(McpApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AdminPages_RequireCookieAuthentication()
    {
        using var client = _factory.CreateClient(new() { AllowAutoRedirect = false });

        using var response = await client.GetAsync("/Admin/Keys", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Admin/Login", response.Headers.Location?.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Administrator_CanCreateClientKeyAndReviewActivity()
    {
        using var client = _factory.CreateClient();
        var login = await client.GetStringAsync("/Admin/Login", TestContext.Current.CancellationToken);
        var loginToken = GetAntiforgeryToken(login);

        using var loginResponse = await client.PostAsync("/Admin/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Token"] = McpApplicationFactory.BearerToken,
            ["__RequestVerificationToken"] = loginToken
        }), TestContext.Current.CancellationToken);
        var keysPage = await loginResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);
        Assert.Contains("API keys", keysPage, StringComparison.Ordinal);
        Assert.DoesNotContain("Local fallback sign-in", keysPage, StringComparison.Ordinal);
        Assert.DoesNotContain("Nginx reverse proxy", keysPage, StringComparison.Ordinal);
        Assert.DoesNotContain("TrueNAS connection", keysPage, StringComparison.Ordinal);
        Assert.DoesNotContain("Allowed hostnames", keysPage, StringComparison.Ordinal);
        Assert.Contains("value=\"http://localhost/mcp\"", keysPage, StringComparison.Ordinal);
        Assert.Contains("Protect remote MCP access with HTTPS", keysPage, StringComparison.Ordinal);
        Assert.Contains("Host-only access", keysPage, StringComparison.Ordinal);
        Assert.DoesNotContain("HTTPS ENDPOINT", keysPage, StringComparison.Ordinal);
        Assert.DoesNotContain("Non-HTTPS MCP access", keysPage, StringComparison.Ordinal);
        Assert.Contains("<option value=\"1\">1 day</option>", keysPage, StringComparison.Ordinal);

        using var createResponse = await client.PostAsync("/Admin/Keys?handler=Create", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Name"] = "Browser test client",
            ["Role"] = ApiKeyRoles.McpClient,
            ["ExpiresInDays"] = "30",
            ["__RequestVerificationToken"] = GetAntiforgeryToken(keysPage)
        }), TestContext.Current.CancellationToken);
        var createdPage = await createResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Contains("Browser test client", createdPage, StringComparison.Ordinal);
        Assert.Contains("This is the only time", createdPage, StringComparison.Ordinal);
        var createdToken = CreatedTokenExpression.Match(createdPage).Groups[1].Value;
        Assert.StartsWith("tmcp_", createdToken, StringComparison.Ordinal);

        using var mcpRequest = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
        };
        mcpRequest.Headers.Authorization = new("Bearer", createdToken);
        using var mcpResponse = await client.SendAsync(mcpRequest, TestContext.Current.CancellationToken);
        Assert.NotEqual(HttpStatusCode.Unauthorized, mcpResponse.StatusCode);

        var activityPage = await client.GetStringAsync("/Admin/Activity", TestContext.Current.CancellationToken);
        Assert.Contains("Browser test client", activityPage, StringComparison.Ordinal);
        Assert.Contains("KeyManagement", activityPage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AdminAssets_UseCorrectMimeTypes()
    {
        using var client = _factory.CreateClient();

        using var css = await client.GetAsync("/css/admin.css", TestContext.Current.CancellationToken);
        using var javascript = await client.GetAsync("/js/admin.js", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, css.StatusCode);
        Assert.Equal("text/css", css.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.OK, javascript.StatusCode);
        Assert.Equal("text/javascript", javascript.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task RevokingAdministratorKey_InvalidatesExistingWebSession()
    {
        var apiKeys = _factory.Services.GetRequiredService<IApiKeyService>();
        var created = await apiKeys.CreateAsync("Session revocation admin", ApiKeyRoles.Administrator, 30, TestContext.Current.CancellationToken);
        using var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
        var login = await client.GetStringAsync("/Admin/Login", TestContext.Current.CancellationToken);
        using var loginResponse = await client.PostAsync("/Admin/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Token"] = created.Token,
            ["__RequestVerificationToken"] = GetAntiforgeryToken(login)
        }), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, loginResponse.StatusCode);

        using var beforeRevocation = await client.GetAsync("/Admin/Keys", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, beforeRevocation.StatusCode);

        Assert.True(await apiKeys.RevokeAsync(created.Record.Id, TestContext.Current.CancellationToken));
        using var afterRevocation = await client.GetAsync("/Admin/Keys", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, afterRevocation.StatusCode);
        Assert.Contains("/Admin/Login", afterRevocation.Headers.Location?.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    internal static string GetAntiforgeryToken(string html)
    {
        var match = AntiforgeryExpression.Match(html);
        Assert.True(match.Success, "The page did not contain an antiforgery token.");
        return match.Groups[1].Value;
    }

}
