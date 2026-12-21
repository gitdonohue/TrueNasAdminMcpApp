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
    public async Task LoginPage_AllowsChangingTrueNasIpBeforeSignIn()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
        var provider = _factory.Services.GetRequiredService<TrueNasOptionsProvider>();

        var loginPage = await client.GetStringAsync("/Admin/Login", cancellationToken);
        Assert.Contains("name=\"TrueNasHost\"", loginPage, StringComparison.Ordinal);
        Assert.Contains("value=\"localhost\"", loginPage, StringComparison.Ordinal);
        Assert.Contains("Save TrueNAS IP", loginPage, StringComparison.Ordinal);

        var savedPage = await PostHostAsync(client, loginPage, "192.168.1.99", cancellationToken);
        Assert.Contains("TrueNAS IP address saved", savedPage, StringComparison.Ordinal);
        Assert.Contains("value=\"192.168.1.99\"", savedPage, StringComparison.Ordinal);
        Assert.Contains("action=\"/Admin/Login\"", savedPage, StringComparison.Ordinal);
        var primaryForm = System.Text.RegularExpressions.Regex.Match(
            savedPage,
            "<form[^>]*\"login-card\"[^>]*>").Value;
        Assert.NotEqual(string.Empty, primaryForm);
        Assert.Contains("action=\"/Admin/Login\"", primaryForm, StringComparison.Ordinal);
        Assert.DoesNotContain("handler=", primaryForm, StringComparison.Ordinal);
        Assert.True(
            System.Text.RegularExpressions.Regex.Count(savedPage, "action=\"/Admin/Login\"") >= 3,
            "All three sign-in forms should post to the default login handler.");
        var signInForms = System.Text.RegularExpressions.Regex.Matches(
            savedPage,
            "<form[^>]*action=\"/Admin/Login\"[^>]*>.*?</form>",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        Assert.Equal(3, signInForms.Count);
        foreach (System.Text.RegularExpressions.Match form in signInForms)
        {
            Assert.Contains("__RequestVerificationToken", form.Value, StringComparison.Ordinal);
        }
        Assert.Equal("wss://192.168.1.99/api/current", provider.Current.Uri);
        Assert.Equal("1-integration-test-key", provider.Current.ApiKey);

        var settings = await File.ReadAllTextAsync(FirstRunSettings.SettingsPath(_factory.DataDirectory), cancellationToken);
        Assert.Contains("wss://192.168.1.99/api/current", settings, StringComparison.Ordinal);
        Assert.DoesNotContain("1-integration-test-key", settings, StringComparison.Ordinal);
        Assert.Equal(
            "1-integration-test-key",
            await File.ReadAllTextAsync(FirstRunSettings.ApiKeyPath(_factory.DataDirectory), cancellationToken));

        var invalidPage = await PostHostAsync(client, savedPage, "ftp://not-a-websocket", cancellationToken);
        Assert.Contains("Enter a valid IP address, hostname, or wss:// URI.", invalidPage, StringComparison.Ordinal);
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

        _factory.TrueNasAdminAuth.PasswordHandler = (_, _) => TrueNasAdminAuthResult.Failure(
            TrueNasAdminAuthOutcome.Unavailable,
            "Timed out connecting to TrueNAS at wss://192.168.0.10/api/current after 15 seconds.");
        try
        {
            using var failedClient = _factory.CreateClient(new() { AllowAutoRedirect = false });
            var failedLoginPage = await failedClient.GetStringAsync("/Admin/Login", cancellationToken);
            using var failedLogin = await AdminPasswordIntegrationTests.PostLoginAsync(
                failedClient, "truenas-admin", "nas-password", failedLoginPage, cancellationToken);
            var failedPage = await failedLogin.Content.ReadAsStringAsync(cancellationToken);
            Assert.Contains(
                "Timed out connecting to TrueNAS at wss://192.168.0.10/api/current after 15 seconds.",
                failedPage,
                StringComparison.Ordinal);
        }
        finally
        {
            _factory.TrueNasAdminAuth.PasswordHandler = null;
        }
    }

    private static async Task<string> PostHostAsync(
        HttpClient client,
        string page,
        string host,
        CancellationToken cancellationToken)
    {
        using var response = await client.PostAsync(
            "/Admin/Login?handler=SaveTrueNasHost",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["TrueNasHost"] = host,
                ["__RequestVerificationToken"] = WebAdminIntegrationTests.GetAntiforgeryToken(page)
            }),
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }
}
