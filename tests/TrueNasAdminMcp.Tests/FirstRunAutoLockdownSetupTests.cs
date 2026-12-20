using System.Net;
using Microsoft.Extensions.DependencyInjection;
using TrueNasAdminMcp.Security;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class FirstRunIndefiniteSetupApplicationFactory : McpApplicationFactory
{
    public override bool UseFirstRunConfiguration => true;
}

public sealed class FirstRunAutoLockdownSetupTests : IClassFixture<FirstRunIndefiniteSetupApplicationFactory>
{
    private readonly FirstRunIndefiniteSetupApplicationFactory _factory;

    public FirstRunAutoLockdownSetupTests(FirstRunIndefiniteSetupApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Setup_CanChooseIndefiniteAutoLockdown()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = _factory.CreateClient();
        var setupCode = _factory.Services.GetRequiredService<IFirstRunService>().SetupCode!;
        var setupPage = await client.GetStringAsync($"/Setup?code={Uri.EscapeDataString(setupCode)}", cancellationToken);
        Assert.Contains("name=\"AutoLockdownMinutes\"", setupPage, StringComparison.Ordinal);
        Assert.Contains("Indefinitely", setupPage, StringComparison.Ordinal);

        using var response = await client.PostAsync("/Setup", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["SetupCode"] = setupCode,
            ["TrueNasUri"] = "wss://nas.local/api/current",
            ["Username"] = "admin",
            ["ApiKey"] = "1-first-run-secret",
            ["AutoLockdownMinutes"] = string.Empty,
            ["AllowInsecureCertificate"] = "true",
            ["ReadOnly"] = "false",
            ["__RequestVerificationToken"] = WebAdminIntegrationTests.GetAntiforgeryToken(setupPage)
        }), cancellationToken);
        var completedPage = await response.Content.ReadAsStringAsync(cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("SETUP COMPLETE", completedPage, StringComparison.Ordinal);
        Assert.Contains("stay on indefinitely", completedPage, StringComparison.OrdinalIgnoreCase);
        var policy = _factory.Services.GetRequiredService<IMcpAccessPolicy>();
        Assert.Null(policy.AutoLockdownMinutes);
        Assert.Null(policy.AutoLockdownAtUtc);
        Assert.False(policy.Lockdown);
    }
}
