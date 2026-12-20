using System.Net;
using Microsoft.Extensions.DependencyInjection;
using TrueNasAdminMcp.Security;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class KeysAccessPageTests : IClassFixture<McpApplicationFactory>
{
    private readonly McpApplicationFactory _factory;

    public KeysAccessPageTests(McpApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AdministratorCanToggleHttpAndAnonymousAccessFromKeysPage()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = _factory.CreateClient();
        var login = await client.GetStringAsync("/Admin/Login", cancellationToken);
        using var loginResponse = await client.PostAsync("/Admin/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Token"] = McpApplicationFactory.BearerToken,
            ["__RequestVerificationToken"] = WebAdminIntegrationTests.GetAntiforgeryToken(login)
        }), cancellationToken);
        var page = await loginResponse.Content.ReadAsStringAsync(cancellationToken);

        page = await PostToggleAsync(client, page, "SetHttpAccess", true, cancellationToken);
        Assert.Contains("HTTP MCP access enabled", page, StringComparison.Ordinal);
        Assert.True(_factory.Services.GetRequiredService<IMcpAccessPolicy>().AllowHttpMcp);

        page = await PostToggleAsync(client, page, "SetHttpAccess", false, cancellationToken);
        Assert.Contains("HTTP MCP access disabled", page, StringComparison.Ordinal);
        Assert.False(_factory.Services.GetRequiredService<IMcpAccessPolicy>().AllowHttpMcp);

        page = await PostToggleAsync(client, page, "SetAnonymousAccess", true, cancellationToken);
        Assert.Contains("Anonymous MCP access enabled", page, StringComparison.Ordinal);
        Assert.True(_factory.Services.GetRequiredService<IMcpAccessPolicy>().AllowAnonymousMcp);

        page = await PostToggleAsync(client, page, "SetAnonymousAccess", false, cancellationToken);
        Assert.Contains("Anonymous MCP access disabled", page, StringComparison.Ordinal);
        Assert.False(_factory.Services.GetRequiredService<IMcpAccessPolicy>().AllowAnonymousMcp);

        page = await PostToggleAsync(client, page, "SetLockdown", true, cancellationToken);
        Assert.Contains("MCP lockdown enabled", page, StringComparison.Ordinal);
        Assert.Contains("MCP lockdown is active", page, StringComparison.Ordinal);
        Assert.True(_factory.Services.GetRequiredService<IMcpAccessPolicy>().Lockdown);

        page = await PostToggleAsync(client, page, "SetLockdown", false, cancellationToken);
        Assert.Contains("MCP lockdown lifted", page, StringComparison.Ordinal);
        Assert.False(_factory.Services.GetRequiredService<IMcpAccessPolicy>().Lockdown);
    }

    private static async Task<string> PostToggleAsync(HttpClient client, string page, string handler, bool enabled, CancellationToken cancellationToken)
    {
        using var response = await client.PostAsync($"/Admin/Keys?handler={handler}", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["enabled"] = enabled.ToString().ToLowerInvariant(),
            ["__RequestVerificationToken"] = WebAdminIntegrationTests.GetAntiforgeryToken(page)
        }), cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }
}
