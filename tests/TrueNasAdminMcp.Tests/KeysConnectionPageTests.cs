using System.Net;
using Microsoft.Extensions.DependencyInjection;
using TrueNasAdminMcp.Configuration;
using TrueNasAdminMcp.TrueNas;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class KeysConnectionPageTests : IClassFixture<McpApplicationFactory>
{
    private readonly McpApplicationFactory _factory;

    public KeysConnectionPageTests(McpApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AdministratorCanUpdateTrueNasConnectionWithoutEchoingSecret()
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
        Assert.Contains("TrueNAS connection", page, StringComparison.Ordinal);
        Assert.DoesNotContain("1-integration-test-key", page, StringComparison.Ordinal);
        var provider = _factory.Services.GetRequiredService<TrueNasOptionsProvider>();

        page = await PostConnectionAsync(client, page, new Dictionary<string, string>
        {
            ["TrueNasUri"] = "wss://192.168.1.50/api/current",
            ["TrueNasUsername"] = "root",
            ["TrueNasAllowInsecureCertificate"] = "true",
            ["TrueNasReadOnly"] = "true"
        }, cancellationToken);
        Assert.Contains("TrueNAS connection settings saved", page, StringComparison.Ordinal);
        Assert.Contains("value=\"wss://192.168.1.50/api/current\"", page, StringComparison.Ordinal);
        Assert.Equal("wss://192.168.1.50/api/current", provider.Current.Uri);
        Assert.Equal("root", provider.Current.Username);
        Assert.Equal("1-integration-test-key", provider.Current.ApiKey);
        Assert.True(provider.Current.AllowInsecureCertificate);
        Assert.True(provider.Current.ReadOnly);
        var savedSettings = await File.ReadAllTextAsync(FirstRunSettings.SettingsPath(_factory.DataDirectory), cancellationToken);
        Assert.Contains("wss://192.168.1.50/api/current", savedSettings, StringComparison.Ordinal);
        Assert.DoesNotContain("1-integration-test-key", savedSettings, StringComparison.Ordinal);
        Assert.Equal(
            "1-integration-test-key",
            await File.ReadAllTextAsync(FirstRunSettings.ApiKeyPath(_factory.DataDirectory), cancellationToken));

        page = await PostConnectionAsync(client, page, new Dictionary<string, string>
        {
            ["TrueNasUri"] = "https://not-a-websocket",
            ["TrueNasUsername"] = "root",
            ["TrueNasApiKey"] = "1-new-secret-key",
            ["TrueNasAllowInsecureCertificate"] = "false",
            ["TrueNasReadOnly"] = "false"
        }, cancellationToken);
        Assert.Contains("TrueNas:Uri must be an absolute ws:// or wss:// URI", page, StringComparison.Ordinal);
        Assert.DoesNotContain("1-new-secret-key", page, StringComparison.Ordinal);
        Assert.Equal("wss://192.168.1.50/api/current", provider.Current.Uri);
        Assert.Equal("1-integration-test-key", provider.Current.ApiKey);

        page = await PostConnectionAsync(client, page, new Dictionary<string, string>
        {
            ["TrueNasUri"] = "wss://192.168.1.50/api/current",
            ["TrueNasUsername"] = "root",
            ["TrueNasApiKey"] = "1-new-secret-key",
            ["TrueNasAllowInsecureCertificate"] = "false",
            ["TrueNasReadOnly"] = "false"
        }, cancellationToken);
        Assert.Contains("TrueNAS connection settings saved", page, StringComparison.Ordinal);
        Assert.DoesNotContain("1-new-secret-key", page, StringComparison.Ordinal);
        Assert.Equal("1-new-secret-key", provider.Current.ApiKey);
        Assert.False(provider.Current.AllowInsecureCertificate);
        Assert.False(provider.Current.ReadOnly);
        Assert.Equal(
            "1-new-secret-key",
            await File.ReadAllTextAsync(FirstRunSettings.ApiKeyPath(_factory.DataDirectory), cancellationToken));
    }

    private static async Task<string> PostConnectionAsync(
        HttpClient client,
        string page,
        Dictionary<string, string> fields,
        CancellationToken cancellationToken)
    {
        fields["__RequestVerificationToken"] = WebAdminIntegrationTests.GetAntiforgeryToken(page);
        using var response = await client.PostAsync(
            "/Admin/Keys?handler=SaveTrueNasConnection",
            new FormUrlEncodedContent(fields),
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }
}
