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
    public async Task AdministratorCanToggleHostOnlyAndAnonymousAccessFromKeysPage()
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
        var policy = _factory.Services.GetRequiredService<IMcpAccessPolicy>();

        Assert.Contains("Protect remote MCP access with HTTPS", page, StringComparison.Ordinal);
        Assert.Contains("Host-only access", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Non-HTTPS MCP access", page, StringComparison.Ordinal);

        page = await PostToggleAsync(client, page, "SetHostOnlyAccess", true, cancellationToken);
        Assert.Contains("Host-only access enabled", page, StringComparison.Ordinal);
        Assert.Contains("Host-only access is enabled", page, StringComparison.Ordinal);
        Assert.True(policy.HostOnly);

        page = await PostToggleAsync(client, page, "SetHostOnlyAccess", false, cancellationToken);
        Assert.Contains("Host-only access disabled", page, StringComparison.Ordinal);
        Assert.False(policy.HostOnly);

        page = await PostToggleAsync(client, page, "SetAnonymousAccess", true, cancellationToken);
        Assert.Contains("Anonymous MCP access enabled", page, StringComparison.Ordinal);
        Assert.True(_factory.Services.GetRequiredService<IMcpAccessPolicy>().AllowAnonymousMcp);

        page = await PostToggleAsync(client, page, "SetAnonymousAccess", false, cancellationToken);
        Assert.Contains("Anonymous MCP access disabled", page, StringComparison.Ordinal);
        Assert.False(_factory.Services.GetRequiredService<IMcpAccessPolicy>().AllowAnonymousMcp);

        page = await PostToggleAsync(client, page, "SetLockdown", true, cancellationToken);
        Assert.Contains("MCP lockdown enabled", page, StringComparison.Ordinal);
        Assert.Contains("MCP lockdown is active", page, StringComparison.Ordinal);
        Assert.True(policy.Lockdown);
        Assert.Null(policy.AutoLockdownAtUtc);

        page = await PostToggleAsync(client, page, "SetLockdown", false, cancellationToken);
        Assert.Contains("MCP lockdown lifted", page, StringComparison.Ordinal);
        Assert.False(policy.Lockdown);
        Assert.NotNull(policy.AutoLockdownAtUtc);
    }

    [Fact]
    public async Task AdministratorCanSetAutoLockdownTimerOrStayOnIndefinitely()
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
        Assert.Contains("Auto-lockdown timer", page, StringComparison.Ordinal);
        Assert.Contains("Infinite (stay on)", page, StringComparison.Ordinal);
        var policy = _factory.Services.GetRequiredService<IMcpAccessPolicy>();

        page = await PostFormAsync(client, page, "SetAutoLockdown", new Dictionary<string, string>
        {
            ["autoLockdownMinutes"] = "30"
        }, cancellationToken);
        Assert.Contains("Auto-lockdown timer set to 30 minutes", page, StringComparison.Ordinal);
        Assert.Equal(30, policy.AutoLockdownMinutes);
        Assert.NotNull(policy.AutoLockdownAtUtc);
        Assert.False(policy.Lockdown);

        page = await PostFormAsync(client, page, "SetAutoLockdown", new Dictionary<string, string>
        {
            ["autoLockdownMinutes"] = ""
        }, cancellationToken);
        Assert.Contains("Auto-lockdown timer disabled", page, StringComparison.Ordinal);
        Assert.Contains("stay on indefinitely", page, StringComparison.OrdinalIgnoreCase);
        Assert.Null(policy.AutoLockdownMinutes);
        Assert.Null(policy.AutoLockdownAtUtc);

        page = await PostFormAsync(client, page, "SetAutoLockdown", new Dictionary<string, string>
        {
            ["autoLockdownMinutes"] = "60"
        }, cancellationToken);
        Assert.Contains("Auto-lockdown timer set to 1 hour", page, StringComparison.Ordinal);
        Assert.Equal(60, policy.AutoLockdownMinutes);
        Assert.NotNull(policy.AutoLockdownAtUtc);
    }

    [Fact]
    public async Task TopBarShowsAutoLockdownTimerWithLockDownNowAndAddTimeActions()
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
        var policy = _factory.Services.GetRequiredService<IMcpAccessPolicy>();

        Assert.Contains("auto-lockdown-bar", page, StringComparison.Ordinal);
        Assert.Contains("AUTO-LOCKDOWN TIMER", page, StringComparison.Ordinal);
        Assert.Contains("Lock down now", page, StringComparison.Ordinal);
        Assert.Contains("Add time", page, StringComparison.Ordinal);
        Assert.NotNull(policy.AutoLockdownAtUtc);
        var configuredMinutes = policy.AutoLockdownMinutes;
        var originalDeadline = policy.AutoLockdownAtUtc!.Value;

        page = await PostFormAsync(client, page, "AddAutoLockdownTime", new Dictionary<string, string>
        {
            ["minutes"] = "15"
        }, cancellationToken);
        Assert.Contains("Added 15 minutes to the auto-lockdown timer", page, StringComparison.Ordinal);
        Assert.Equal(configuredMinutes, policy.AutoLockdownMinutes);
        Assert.Equal(originalDeadline.AddMinutes(15), policy.AutoLockdownAtUtc);

        page = await PostToggleAsync(client, page, "SetLockdown", true, cancellationToken);
        Assert.Contains("Lift lockdown", page, StringComparison.Ordinal);
        Assert.Null(policy.AutoLockdownAtUtc);

        page = await PostFormAsync(client, page, "AddAutoLockdownTime", new Dictionary<string, string>
        {
            ["minutes"] = "15"
        }, cancellationToken);
        Assert.Contains("Lift lockdown before adding time", page, StringComparison.Ordinal);
        Assert.Null(policy.AutoLockdownAtUtc);

        page = await PostToggleAsync(client, page, "SetLockdown", false, cancellationToken);
        Assert.Contains("Lock down now", page, StringComparison.Ordinal);
        Assert.NotNull(policy.AutoLockdownAtUtc);
    }

    private static async Task<string> PostToggleAsync(HttpClient client, string page, string handler, bool enabled, CancellationToken cancellationToken)
    {
        return await PostFormAsync(client, page, handler, new Dictionary<string, string>
        {
            ["enabled"] = enabled.ToString().ToLowerInvariant()
        }, cancellationToken);
    }

    private static async Task<string> PostFormAsync(HttpClient client, string page, string handler, Dictionary<string, string> fields, CancellationToken cancellationToken)
    {
        fields["__RequestVerificationToken"] = WebAdminIntegrationTests.GetAntiforgeryToken(page);
        using var response = await client.PostAsync($"/Admin/Keys?handler={handler}", new FormUrlEncodedContent(fields), cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }
}
