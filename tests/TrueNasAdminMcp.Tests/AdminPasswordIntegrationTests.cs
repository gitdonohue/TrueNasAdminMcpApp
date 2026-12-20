using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TrueNasAdminMcp.Security;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class AdminPasswordIntegrationTests : IClassFixture<ConfiguredAdminApplicationFactory>
{
    private readonly ConfiguredAdminApplicationFactory _factory;

    public AdminPasswordIntegrationTests(ConfiguredAdminApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ConfiguredAdmin_CanSignInWithUsernameAndPassword()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
        var loginPage = await client.GetStringAsync("/Admin/Login", cancellationToken);
        Assert.Contains("name=\"Username\"", loginPage, StringComparison.Ordinal);
        Assert.Contains("name=\"Password\"", loginPage, StringComparison.Ordinal);
        Assert.DoesNotContain("Local password sign-in is not configured yet", loginPage, StringComparison.Ordinal);

        using var loginResponse = await PostLoginAsync(client, ConfiguredAdminApplicationFactory.AdminUsername, ConfiguredAdminApplicationFactory.AdminPassword, loginPage, cancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, loginResponse.StatusCode);
        Assert.Contains("/Admin/Keys", loginResponse.Headers.Location?.ToString(), StringComparison.OrdinalIgnoreCase);

        using var keysResponse = await client.GetAsync("/Admin/Keys", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, keysResponse.StatusCode);
        var keysPage = await keysResponse.Content.ReadAsStringAsync(cancellationToken);
        Assert.Contains("API keys", keysPage, StringComparison.Ordinal);
        Assert.Contains(ConfiguredAdminApplicationFactory.AdminUsername, keysPage, StringComparison.Ordinal);
        Assert.Contains("managed by configuration", keysPage, StringComparison.Ordinal);

        var activityPage = await client.GetStringAsync("/Admin/Activity", cancellationToken);
        Assert.Contains("Administrator login", activityPage, StringComparison.Ordinal);
        Assert.Contains(ConfiguredAdminApplicationFactory.AdminUsername, activityPage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WrongPassword_IsRejectedWithoutSigningIn()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
        var loginPage = await client.GetStringAsync("/Admin/Login", cancellationToken);

        using var response = await PostLoginAsync(client, ConfiguredAdminApplicationFactory.AdminUsername, "wrong-password", loginPage, cancellationToken);
        var page = await response.Content.ReadAsStringAsync(cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("The username or password is incorrect.", page, StringComparison.Ordinal);
        using var keys = await client.GetAsync("/Admin/Keys", cancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, keys.StatusCode);
    }

    internal static Task<HttpResponseMessage> PostLoginAsync(
        HttpClient client,
        string username,
        string password,
        string loginPage,
        CancellationToken cancellationToken)
    {
        return client.PostAsync("/Admin/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Username"] = username,
            ["Password"] = password,
            ["__RequestVerificationToken"] = WebAdminIntegrationTests.GetAntiforgeryToken(loginPage)
        }), cancellationToken);
    }
}

public sealed class ConfiguredAdminApplicationFactory : McpApplicationFactory
{
    public const string AdminUsername = "localadmin";
    public const string AdminPassword = "configured-test-password";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Mcp:AdminUsername"] = AdminUsername,
                ["Mcp:AdminPassword"] = AdminPassword
            });
        });
    }
}

public sealed class StoredLocalAdminIntegrationTests : IClassFixture<McpApplicationFactory>
{
    private readonly McpApplicationFactory _factory;

    public StoredLocalAdminIntegrationTests(McpApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task LocalAdmin_CanBeConfiguredFromKeysPageAndUsedToSignIn()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var tokenClient = _factory.CreateClient();
        var keysPage = await SignInWithTokenAsync(tokenClient, cancellationToken);
        Assert.Contains("Enable password sign-in", keysPage, StringComparison.Ordinal);
        Assert.Contains("Not configured", keysPage, StringComparison.Ordinal);

        keysPage = await PostLocalAdminAsync(tokenClient, keysPage, "admin-user", "first-local-password", cancellationToken);
        Assert.Contains("Local administrator sign-in updated for", keysPage, StringComparison.Ordinal);
        Assert.Contains("admin-user", keysPage, StringComparison.Ordinal);
        Assert.Contains("Update local administrator", keysPage, StringComparison.Ordinal);
        var credentialFile = Path.Combine(_factory.DataDirectory, "admin-credentials.json");
        Assert.True(File.Exists(credentialFile));
        var stored = await File.ReadAllTextAsync(credentialFile, cancellationToken);
        Assert.DoesNotContain("first-local-password", stored, StringComparison.Ordinal);

        using var localClient = _factory.CreateClient(new() { AllowAutoRedirect = false });
        var loginPage = await localClient.GetStringAsync("/Admin/Login", cancellationToken);
        using var loginResponse = await AdminPasswordIntegrationTests.PostLoginAsync(localClient, "admin-user", "first-local-password", loginPage, cancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, loginResponse.StatusCode);
        using var signedIn = await localClient.GetAsync("/Admin/Keys", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);

        var keysForUpdate = await signedIn.Content.ReadAsStringAsync(cancellationToken);
        keysForUpdate = await PostLocalAdminAsync(tokenClient, keysPage, "admin-user", "second-local-password", cancellationToken);
        Assert.Contains("Update local administrator", keysForUpdate, StringComparison.Ordinal);

        using var invalidated = await localClient.GetAsync("/Admin/Keys", cancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, invalidated.StatusCode);
        Assert.Contains("/Admin/Login", invalidated.Headers.Location?.ToString(), StringComparison.OrdinalIgnoreCase);

        using var newClient = _factory.CreateClient(new() { AllowAutoRedirect = false });
        var newLoginPage = await newClient.GetStringAsync("/Admin/Login", cancellationToken);
        using var oldPassword = await AdminPasswordIntegrationTests.PostLoginAsync(newClient, "admin-user", "first-local-password", newLoginPage, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, oldPassword.StatusCode);
        using var newPassword = await AdminPasswordIntegrationTests.PostLoginAsync(newClient, "admin-user", "second-local-password", newLoginPage, cancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, newPassword.StatusCode);
    }

    [Fact]
    public async Task LocalAdmin_CanRotateOwnPasswordWithoutLosingCurrentSession()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var factory = new McpApplicationFactory();
        using var tokenClient = factory.CreateClient();
        var keysPage = await SignInWithTokenAsync(tokenClient, cancellationToken);
        _ = await PostLocalAdminAsync(tokenClient, keysPage, "self-admin", "initial-self-password", cancellationToken);

        using var localClient = factory.CreateClient(new() { AllowAutoRedirect = false });
        var loginPage = await localClient.GetStringAsync("/Admin/Login", cancellationToken);
        using var loginResponse = await AdminPasswordIntegrationTests.PostLoginAsync(localClient, "self-admin", "initial-self-password", loginPage, cancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, loginResponse.StatusCode);

        using var keysResponse = await localClient.GetAsync("/Admin/Keys", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, keysResponse.StatusCode);
        var localKeysPage = await keysResponse.Content.ReadAsStringAsync(cancellationToken);
        localKeysPage = await PostLocalAdminAsync(localClient, localKeysPage, "self-admin", "rotated-self-password", cancellationToken);
        Assert.Contains("Local administrator sign-in updated for", localKeysPage, StringComparison.Ordinal);

        using var refreshedSession = await localClient.GetAsync("/Admin/Keys", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, refreshedSession.StatusCode);
        Assert.Contains("self-admin", await refreshedSession.Content.ReadAsStringAsync(cancellationToken), StringComparison.Ordinal);

        using var freshClient = factory.CreateClient(new() { AllowAutoRedirect = false });
        var freshLoginPage = await freshClient.GetStringAsync("/Admin/Login", cancellationToken);
        using var oldPassword = await AdminPasswordIntegrationTests.PostLoginAsync(freshClient, "self-admin", "initial-self-password", freshLoginPage, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, oldPassword.StatusCode);
        using var newPassword = await AdminPasswordIntegrationTests.PostLoginAsync(freshClient, "self-admin", "rotated-self-password", freshLoginPage, cancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, newPassword.StatusCode);
    }

    private static async Task<string> SignInWithTokenAsync(HttpClient client, CancellationToken cancellationToken)
    {
        var login = await client.GetStringAsync("/Admin/Login", cancellationToken);
        using var response = await client.PostAsync("/Admin/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Token"] = McpApplicationFactory.BearerToken,
            ["__RequestVerificationToken"] = WebAdminIntegrationTests.GetAntiforgeryToken(login)
        }), cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    private static async Task<string> PostLocalAdminAsync(
        HttpClient client,
        string page,
        string username,
        string password,
        CancellationToken cancellationToken)
    {
        using var response = await client.PostAsync("/Admin/Keys?handler=SaveLocalAdmin", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["LocalAdminUsername"] = username,
            ["LocalAdminPassword"] = password,
            ["__RequestVerificationToken"] = WebAdminIntegrationTests.GetAntiforgeryToken(page)
        }), cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }
}

public sealed class FirstRunPasswordSetupApplicationFactory : McpApplicationFactory
{
    public override bool UseFirstRunConfiguration => true;
}

public sealed class FirstRunPasswordSetupTests : IClassFixture<FirstRunPasswordSetupApplicationFactory>
{
    private readonly FirstRunPasswordSetupApplicationFactory _factory;

    public FirstRunPasswordSetupTests(FirstRunPasswordSetupApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task FirstRunSetup_UsesApiKeyOnlyAndOffersTrueNasPasswordSignIn()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
        var setupCode = _factory.Services.GetRequiredService<IFirstRunService>().SetupCode!;
        var setupPage = await client.GetStringAsync($"/Setup?code={Uri.EscapeDataString(setupCode)}", cancellationToken);
        Assert.Contains("name=\"ApiKey\"", setupPage, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"Username\"", setupPage, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"AdminUsername\"", setupPage, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"AdminPassword\"", setupPage, StringComparison.Ordinal);
        Assert.DoesNotContain("Local fallback", setupPage, StringComparison.Ordinal);

        using var setupResponse = await client.PostAsync("/Setup", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["SetupCode"] = setupCode,
            ["TrueNasUri"] = "wss://nas.local/api/current",
            ["ApiKey"] = "1-first-run-secret",
            ["AllowInsecureCertificate"] = "true",
            ["ReadOnly"] = "false",
            ["__RequestVerificationToken"] = WebAdminIntegrationTests.GetAntiforgeryToken(setupPage)
        }), cancellationToken);
        var completedPage = await setupResponse.Content.ReadAsStringAsync(cancellationToken);
        Assert.Equal(HttpStatusCode.OK, setupResponse.StatusCode);
        Assert.Contains("SETUP COMPLETE", completedPage, StringComparison.Ordinal);
        Assert.StartsWith("tmcp_", WebAdminIntegrationTests.CreatedTokenExpression.Match(completedPage).Groups[1].Value, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_factory.DataDirectory, "admin-credentials.json")));

        _factory.TrueNasAdminAuth.PasswordHandler = (username, password) =>
            username == "truenas_admin" && password == "nas-password"
                ? TrueNasAdminAuthResult.Success("truenas_admin")
                : TrueNasAdminAuthResult.Failure(TrueNasAdminAuthOutcome.InvalidCredentials);
        try
        {
            using var loginClient = _factory.CreateClient(new() { AllowAutoRedirect = false });
            var loginPage = await loginClient.GetStringAsync("/Admin/Login", cancellationToken);
            using var loginResponse = await AdminPasswordIntegrationTests.PostLoginAsync(loginClient, "truenas_admin", "nas-password", loginPage, cancellationToken);
            Assert.Equal(HttpStatusCode.Redirect, loginResponse.StatusCode);
            using var keysResponse = await loginClient.GetAsync("/Admin/Keys", cancellationToken);
            Assert.Equal(HttpStatusCode.OK, keysResponse.StatusCode);
            Assert.Contains("API keys", await keysResponse.Content.ReadAsStringAsync(cancellationToken), StringComparison.Ordinal);
        }
        finally
        {
            _factory.TrueNasAdminAuth.PasswordHandler = null;
        }
    }
}
