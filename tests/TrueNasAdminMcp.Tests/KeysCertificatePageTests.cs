using System.Net;
using TrueNasAdminMcp.LetsEncrypt;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class KeysCertificatePageTests : IClassFixture<FakeAcmeApplicationFactory>
{
    private readonly FakeAcmeApplicationFactory _factory;

    public KeysCertificatePageTests(FakeAcmeApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AdministratorCanRequestCertificateAndUrlsSwitchToDomain()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = _factory.CreateClient();
        var login = await client.GetStringAsync("/Admin/Login", cancellationToken);
        using var loginResponse = await client.PostAsync("/Admin/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Token"] = McpApplicationFactory.BearerToken,
            ["__RequestVerificationToken"] = WebAdminIntegrationTests.GetAntiforgeryToken(login)
        }), cancellationToken);
        var keysPage = await loginResponse.Content.ReadAsStringAsync(cancellationToken);
        Assert.Contains("Let's Encrypt HTTPS certificate", keysPage, StringComparison.Ordinal);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Keys?handler=RequestCertificate")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["CertificateDomain"] = "mcp.example.test",
                ["CertificateEmail"] = "admin@example.test",
                ["AgreeToLetsEncryptTerms"] = "true",
                ["__RequestVerificationToken"] = WebAdminIntegrationTests.GetAntiforgeryToken(keysPage)
            })
        };
        request.Headers.Host = "truenas.local:8443";
        using var response = await client.SendAsync(request, cancellationToken);
        var completedPage = await response.Content.ReadAsStringAsync(cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Encrypt certificate issued for mcp.example.test", completedPage, StringComparison.Ordinal);
        Assert.Contains("value=\"https://mcp.example.test:8443/mcp\"", completedPage, StringComparison.Ordinal);
        Assert.Contains("value=\"https://mcp.example.test:8443/Admin/Keys\"", completedPage, StringComparison.Ordinal);
        Assert.Contains("Trusted TLS active", completedPage, StringComparison.Ordinal);
        Assert.Equal("mcp.example.test", _factory.Issuer.LastDomain);
        Assert.Equal("admin@example.test", _factory.Issuer.LastEmail);
    }
}
