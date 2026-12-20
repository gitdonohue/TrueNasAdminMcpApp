using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using TrueNasAdminMcp.LetsEncrypt;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class PlaintextWebUiTests : IClassFixture<SecureWebApplicationFactory>
{
    private readonly SecureWebApplicationFactory _factory;

    public PlaintextWebUiTests(SecureWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ProductionHttpListener_RejectsAdminAndDisabledMcpRequests()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var httpsClient = _factory.CreateClient();
        using var httpClient = _factory.CreateHttpClient();

        using var adminOverHttp = await httpClient.GetAsync("/Admin/Login", cancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, adminOverHttp.StatusCode);

        using var setupOverHttpAfterSetup = await httpClient.GetAsync("/Setup", cancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, setupOverHttpAfterSetup.StatusCode);

        using var mcpPost = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        };
        using var mcpOverHttp = await httpClient.SendAsync(mcpPost, cancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, mcpOverHttp.StatusCode);

        using var healthOverHttps = await httpsClient.GetAsync("/health/live", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, healthOverHttps.StatusCode);

        var challenges = _factory.Services.GetRequiredService<LetsEncryptChallengeStore>();
        challenges.Publish("test-token", "test-key-authorization");
        try
        {
            using var challengeResponse = await httpClient.GetAsync("/.well-known/acme-challenge/test-token", cancellationToken);
            Assert.Equal(HttpStatusCode.OK, challengeResponse.StatusCode);
            Assert.Equal("test-key-authorization", await challengeResponse.Content.ReadAsStringAsync(cancellationToken));
        }
        finally
        {
            challenges.Remove("test-token");
        }

        using var missingChallenge = await httpClient.GetAsync("/.well-known/acme-challenge/missing-token", cancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, missingChallenge.StatusCode);
    }
}
