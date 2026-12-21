using System.Net;
using Microsoft.Extensions.DependencyInjection;
using TrueNasAdminMcp.Security;
using TrueNasAdminMcp.TrueNas;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class FirstRunHttpSetupTests : IClassFixture<FirstRunApplicationFactory>
{
    private readonly FirstRunApplicationFactory _factory;

    public FirstRunHttpSetupTests(FirstRunApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SetupCanCompleteOverHttpOnlyWhileSetupIsPending()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var setupCode = _factory.Services.GetRequiredService<IFirstRunService>().SetupCode!;
        using var httpClient = _factory.CreateClient();

        using var setupRequest = new HttpRequestMessage(HttpMethod.Get, $"/Setup?code={Uri.EscapeDataString(setupCode)}");
        setupRequest.Headers.Host = "truenas.local:8081";
        using var setupResponse = await httpClient.SendAsync(setupRequest, cancellationToken);
        var setupPage = await setupResponse.Content.ReadAsStringAsync(cancellationToken);
        Assert.Equal(HttpStatusCode.OK, setupResponse.StatusCode);
        Assert.DoesNotContain("Unencrypted HTTP setup", setupPage, StringComparison.Ordinal);
        Assert.Contains("Host-only access", setupPage, StringComparison.Ordinal);
        Assert.Contains($"value=\"{setupCode}\"", setupPage, StringComparison.Ordinal);
        Assert.Contains("TrueNAS IP address", setupPage, StringComparison.Ordinal);
        Assert.Contains("TrueNAS API key", setupPage, StringComparison.Ordinal);
        Assert.Contains("<details class=\"setup-advanced\">", setupPage, StringComparison.Ordinal);
        Assert.Contains("<summary>Advanced</summary>", setupPage, StringComparison.Ordinal);
        Assert.Contains("name=\"TrueNasHost\"", setupPage, StringComparison.Ordinal);
        Assert.Contains("placeholder=\"192.168.1.10\"", setupPage, StringComparison.Ordinal);
        Assert.DoesNotContain("wss://truenas.local/api/current", setupPage, StringComparison.Ordinal);
        Assert.DoesNotContain("alert-error", setupPage, StringComparison.Ordinal);

        using var setupCss = await httpClient.GetAsync("/css/admin.css", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, setupCss.StatusCode);

        using var postRequest = new HttpRequestMessage(HttpMethod.Post, "/Setup");
        postRequest.Headers.Host = "truenas.local:8081";
        postRequest.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["SetupCode"] = setupCode,
            ["TrueNasHost"] = "192.168.1.10",
            ["ApiKey"] = "1-first-run-secret",
            ["AllowInsecureCertificate"] = "true",
            ["ReadOnly"] = "false",
            ["__RequestVerificationToken"] = WebAdminIntegrationTests.GetAntiforgeryToken(setupPage)
        });
        using var postResponse = await httpClient.SendAsync(postRequest, cancellationToken);
        var completedPage = await postResponse.Content.ReadAsStringAsync(cancellationToken);
        Assert.Equal(HttpStatusCode.OK, postResponse.StatusCode);
        Assert.Contains("SETUP COMPLETE", completedPage, StringComparison.Ordinal);
        Assert.Contains("href=\"/Admin/Login\"", completedPage, StringComparison.Ordinal);
        Assert.Contains("Host-only access", completedPage, StringComparison.Ordinal);
        Assert.DoesNotContain("HTTPS-only", completedPage, StringComparison.Ordinal);
        Assert.StartsWith("tmcp_", WebAdminIntegrationTests.CreatedTokenExpression.Match(completedPage).Groups[1].Value, StringComparison.Ordinal);
        Assert.Equal(
            "wss://192.168.1.10/api/current",
            _factory.Services.GetRequiredService<TrueNasOptionsProvider>().Current.Uri);

        using var completedCss = await httpClient.GetAsync("/css/admin.css", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, completedCss.StatusCode);
        Assert.Equal("text/css", completedCss.Content.Headers.ContentType?.MediaType);

        using var completedJs = await httpClient.GetAsync("/js/admin.js", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, completedJs.StatusCode);

        using var noRedirect = _factory.CreateClient(new() { AllowAutoRedirect = false });
        using var setupAfter = await noRedirect.GetAsync("/Setup", cancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, setupAfter.StatusCode);
        Assert.Contains("/Admin/Login", setupAfter.Headers.Location?.ToString(), StringComparison.OrdinalIgnoreCase);

        using var adminAfter = await noRedirect.GetAsync("/Admin/Login", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, adminAfter.StatusCode);

        using var loginRequest = new HttpRequestMessage(HttpMethod.Get, "/Admin/Login");
        loginRequest.Headers.Host = "truenas.local:8081";
        using var loginResponse = await httpClient.SendAsync(loginRequest, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);
    }
}
