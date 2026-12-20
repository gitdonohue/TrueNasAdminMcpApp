using System.Net;
using Microsoft.Extensions.DependencyInjection;
using TrueNasAdminMcp.Security;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class FirstRunHttpSetupTests : IClassFixture<FirstRunHttpApplicationFactory>
{
    private readonly FirstRunHttpApplicationFactory _factory;

    public FirstRunHttpSetupTests(FirstRunHttpApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SetupCanCompleteOverHttpOnlyWhileSetupIsPending()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var setupCode = _factory.Services.GetRequiredService<IFirstRunService>().SetupCode!;
        using var httpClient = _factory.CreateHttpClient();

        using var setupRequest = new HttpRequestMessage(HttpMethod.Get, $"/Setup?code={Uri.EscapeDataString(setupCode)}");
        setupRequest.Headers.Host = "truenas.local:8081";
        using var setupResponse = await httpClient.SendAsync(setupRequest, cancellationToken);
        var setupPage = await setupResponse.Content.ReadAsStringAsync(cancellationToken);
        Assert.Equal(HttpStatusCode.OK, setupResponse.StatusCode);
        Assert.Contains("Unencrypted HTTP setup", setupPage, StringComparison.Ordinal);
        Assert.Contains($"value=\"{setupCode}\"", setupPage, StringComparison.Ordinal);
        Assert.Contains("value=\"wss://truenas.local/api/current\"", setupPage, StringComparison.Ordinal);

        using var postRequest = new HttpRequestMessage(HttpMethod.Post, "/Setup");
        postRequest.Headers.Host = "truenas.local:8081";
        postRequest.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["SetupCode"] = setupCode,
            ["TrueNasUri"] = "wss://truenas.local/api/current",
            ["Username"] = "admin",
            ["ApiKey"] = "1-first-run-secret",
            ["AllowInsecureCertificate"] = "true",
            ["ReadOnly"] = "false",
            ["__RequestVerificationToken"] = WebAdminIntegrationTests.GetAntiforgeryToken(setupPage)
        });
        using var postResponse = await httpClient.SendAsync(postRequest, cancellationToken);
        var completedPage = await postResponse.Content.ReadAsStringAsync(cancellationToken);
        Assert.Equal(HttpStatusCode.OK, postResponse.StatusCode);
        Assert.Contains("SETUP COMPLETE", completedPage, StringComparison.Ordinal);
        Assert.Contains("href=\"https://truenas.local:8443/Admin/Login\"", completedPage, StringComparison.Ordinal);
        Assert.StartsWith("tmcp_", WebAdminIntegrationTests.CreatedTokenExpression.Match(completedPage).Groups[1].Value, StringComparison.Ordinal);

        using var setupAfter = await httpClient.GetAsync("/Setup", cancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, setupAfter.StatusCode);

        using var adminAfter = await httpClient.GetAsync("/Admin/Login", cancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, adminAfter.StatusCode);

        using var httpsClient = _factory.CreateClient();
        using var loginRequest = new HttpRequestMessage(HttpMethod.Get, "/Admin/Login");
        loginRequest.Headers.Host = "truenas.local:8443";
        using var loginResponse = await httpsClient.SendAsync(loginRequest, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);
    }
}
