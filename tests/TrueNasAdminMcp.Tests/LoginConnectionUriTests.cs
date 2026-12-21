using System.Net;
using Microsoft.Extensions.DependencyInjection;
using TrueNasAdminMcp.Configuration;
using TrueNasAdminMcp.Security;
using TrueNasAdminMcp.TrueNas;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class LoginConnectionUriTests : IClassFixture<McpApplicationFactory>
{
    private readonly McpApplicationFactory _factory;

    public LoginConnectionUriTests(McpApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task LoginPage_AllowsChangingTrueNasUriBeforeSignIn()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
        var provider = _factory.Services.GetRequiredService<TrueNasOptionsProvider>();

        var loginPage = await client.GetStringAsync("/Admin/Login", cancellationToken);
        Assert.Contains("name=\"TrueNasUri\"", loginPage, StringComparison.Ordinal);
        Assert.Contains("value=\"wss://localhost/api/current\"", loginPage, StringComparison.Ordinal);
        Assert.Contains("Save connection URI", loginPage, StringComparison.Ordinal);

        var savedPage = await PostUriAsync(client, loginPage, "wss://192.168.1.99/api/current", cancellationToken);
        Assert.Contains("TrueNAS connection URI saved", savedPage, StringComparison.Ordinal);
        Assert.Contains("value=\"wss://192.168.1.99/api/current\"", savedPage, StringComparison.Ordinal);
        Assert.Equal("wss://192.168.1.99/api/current", provider.Current.Uri);
        Assert.Equal("1-integration-test-key", provider.Current.ApiKey);

        var settings = await File.ReadAllTextAsync(FirstRunSettings.SettingsPath(_factory.DataDirectory), cancellationToken);
        Assert.Contains("wss://192.168.1.99/api/current", settings, StringComparison.Ordinal);
        Assert.DoesNotContain("1-integration-test-key", settings, StringComparison.Ordinal);
        Assert.Equal(
            "1-integration-test-key",
            await File.ReadAllTextAsync(FirstRunSettings.ApiKeyPath(_factory.DataDirectory), cancellationToken));

        var invalidPage = await PostUriAsync(client, savedPage, "https://not-a-websocket", cancellationToken);
        Assert.Contains("TrueNas:Uri must be an absolute ws:// or wss:// URI", invalidPage, StringComparison.Ordinal);
        Assert.Equal("wss://192.168.1.99/api/current", provider.Current.Uri);

        _factory.TrueNasAdminAuth.PasswordHandler = (username, password) =>
            username == "truenas-admin" && password == "nas-password"
                ? TrueNasAdminAuthResult.Success("truenas-admin")
                : TrueNasAdminAuthResult.Failure(TrueNasAdminAuthOutcome.InvalidCredentials);
        try
        {
            using var loginResponse = await AdminPasswordIntegrationTests.PostLoginAsync(
                client, "truenas-admin", "nas-password", invalidPage, cancellationToken);
            Assert.Equal(HttpStatusCode.Redirect, loginResponse.StatusCode);
            Assert.Contains("/Admin/Keys", loginResponse.Headers.Location?.ToString(), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            _factory.TrueNasAdminAuth.PasswordHandler = null;
        }
    }

    private static async Task<string> PostUriAsync(
        HttpClient client,
        string page,
        string uri,
        CancellationToken cancellationToken)
    {
        using var response = await client.PostAsync(
            "/Admin/Login?handler=SaveTrueNasUri",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["TrueNasUri"] = uri,
                ["__RequestVerificationToken"] = WebAdminIntegrationTests.GetAntiforgeryToken(page)
            }),
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }
}
