using System.Net;
using Microsoft.Extensions.DependencyInjection;
using TrueNasAdminMcp.Security;
using TrueNasAdminMcp.TrueNas;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class FirstRunIntegrationTests : IClassFixture<FirstRunApplicationFactory>
{
    private readonly FirstRunApplicationFactory _factory;

    public FirstRunIntegrationTests(FirstRunApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task FirstRunWizard_CreatesWorkingAdministratorKey()
    {
        using var client = _factory.CreateClient();
        using var mcpBeforeSetup = await client.PostAsync("/mcp", new StringContent("{}", System.Text.Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, mcpBeforeSetup.StatusCode);

        using var setupRequest = new HttpRequestMessage(HttpMethod.Get, "/Setup?code=setup-query-prefill");
        setupRequest.Headers.Host = "192.168.1.50:8443";
        using var setupResponse = await client.SendAsync(setupRequest, TestContext.Current.CancellationToken);
        var setupPage = await setupResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("name=\"TrueNasHost\"", setupPage, StringComparison.Ordinal);
        Assert.Contains("value=\"192.168.1.50\"", setupPage, StringComparison.Ordinal);
        Assert.Contains("value=\"setup-query-prefill\"", setupPage, StringComparison.Ordinal);
        Assert.Contains("name=\"AutoLockdownMinutes\"", setupPage, StringComparison.Ordinal);
        Assert.Contains("Indefinitely", setupPage, StringComparison.Ordinal);
        var antiforgery = WebAdminIntegrationTests.GetAntiforgeryToken(setupPage);
        var setupCode = _factory.Services.GetRequiredService<IFirstRunService>().SetupCode;
        using var response = await client.PostAsync("/Setup", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["SetupCode"] = setupCode!,
            ["TrueNasHost"] = "nas.local",
            ["ApiKey"] = "1-first-run-secret",
            ["AllowInsecureCertificate"] = "true",
            ["ReadOnly"] = "false",
            ["__RequestVerificationToken"] = antiforgery
        }), TestContext.Current.CancellationToken);
        var completedPage = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Contains("SETUP COMPLETE", completedPage, StringComparison.Ordinal);
        Assert.Contains("1 hour", completedPage, StringComparison.Ordinal);
        var token = WebAdminIntegrationTests.CreatedTokenExpression.Match(completedPage).Groups[1].Value;
        Assert.StartsWith("tmcp_", token, StringComparison.Ordinal);
        Assert.Equal(
            "wss://nas.local/api/current",
            _factory.Services.GetRequiredService<TrueNasOptionsProvider>().Current.Uri);
        var accessPolicy = _factory.Services.GetRequiredService<IMcpAccessPolicy>();
        Assert.Equal(60, accessPolicy.AutoLockdownMinutes);
        Assert.NotNull(accessPolicy.AutoLockdownAtUtc);
        Assert.False(accessPolicy.Lockdown);

        var loginPage = await client.GetStringAsync("/Admin/Login", TestContext.Current.CancellationToken);
        using var loginResponse = await client.PostAsync("/Admin/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Token"] = token,
            ["__RequestVerificationToken"] = WebAdminIntegrationTests.GetAntiforgeryToken(loginPage)
        }), TestContext.Current.CancellationToken);
        var adminPage = await loginResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("API keys", adminPage, StringComparison.Ordinal);
    }
}
