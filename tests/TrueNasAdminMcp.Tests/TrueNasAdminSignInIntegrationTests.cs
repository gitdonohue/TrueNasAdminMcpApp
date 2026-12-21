using System.Net;
using Microsoft.Extensions.DependencyInjection;
using TrueNasAdminMcp.Security;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class TrueNasAdminSignInIntegrationTests : IClassFixture<McpApplicationFactory>
{
    private readonly McpApplicationFactory _factory;

    public TrueNasAdminSignInIntegrationTests(McpApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task PasswordSignIn_WithTrueNasAdmin_CreatesSessionAndRecordsActivity()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        _factory.TrueNasAdminAuth.PasswordHandler = (username, password) =>
            username == "truenas-admin" && password == "nas-password"
                ? TrueNasAdminAuthResult.Success("truenas-admin")
                : TrueNasAdminAuthResult.Failure(TrueNasAdminAuthOutcome.InvalidCredentials);
        try
        {
            using var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
            var loginPage = await client.GetStringAsync("/Admin/Login", cancellationToken);
            Assert.Contains("Sign in with TrueNAS", loginPage, StringComparison.Ordinal);
            Assert.Contains("name=\"Username\"", loginPage, StringComparison.Ordinal);
            Assert.Contains("name=\"Password\"", loginPage, StringComparison.Ordinal);
            Assert.Contains("name=\"ApiKeyUsername\"", loginPage, StringComparison.Ordinal);
            Assert.Contains("name=\"ApiKey\"", loginPage, StringComparison.Ordinal);
            Assert.Contains("<details class=\"login-advanced\">", loginPage, StringComparison.Ordinal);
            Assert.Contains("<summary>Advanced</summary>", loginPage, StringComparison.Ordinal);

            using var loginResponse = await AdminPasswordIntegrationTests.PostLoginAsync(
                client, "truenas-admin", "nas-password", loginPage, cancellationToken);
            Assert.Equal(HttpStatusCode.Redirect, loginResponse.StatusCode);
            Assert.Contains("/Admin/Keys", loginResponse.Headers.Location?.ToString(), StringComparison.OrdinalIgnoreCase);

            using var keysResponse = await client.GetAsync("/Admin/Keys", cancellationToken);
            Assert.Equal(HttpStatusCode.OK, keysResponse.StatusCode);
            var keysPage = await keysResponse.Content.ReadAsStringAsync(cancellationToken);
            Assert.Contains("API keys", keysPage, StringComparison.Ordinal);
            Assert.Contains("truenas-admin", keysPage, StringComparison.Ordinal);

            var activityPage = await client.GetStringAsync("/Admin/Activity", cancellationToken);
            Assert.Contains("Administrator login", activityPage, StringComparison.Ordinal);
            Assert.Contains("truenas-admin", activityPage, StringComparison.Ordinal);
            Assert.Contains(_factory.TrueNasAdminAuth.PasswordAttempts, attempt =>
                attempt.Username == "truenas-admin" && attempt.Password == "nas-password");
        }
        finally
        {
            _factory.TrueNasAdminAuth.PasswordHandler = null;
        }
    }

    [Theory]
    [InlineData(TrueNasAdminAuthOutcome.InvalidCredentials, "The username or password is incorrect.")]
    [InlineData(TrueNasAdminAuthOutcome.NotAdministrator, "does not have full administrator privileges")]
    [InlineData(TrueNasAdminAuthOutcome.OtpRequired, "requires a one-time password")]
    [InlineData(TrueNasAdminAuthOutcome.CredentialExpired, "password is expired")]
    [InlineData(TrueNasAdminAuthOutcome.Unavailable, "TrueNAS could not be reached")]
    public async Task PasswordSignIn_WhenTrueNasRejects_ShowsErrorWithoutSession(
        TrueNasAdminAuthOutcome outcome,
        string expectedMessage)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        _factory.TrueNasAdminAuth.PasswordHandler = (_, _) => TrueNasAdminAuthResult.Failure(outcome, "test detail");
        try
        {
            using var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
            var loginPage = await client.GetStringAsync("/Admin/Login", cancellationToken);
            using var response = await AdminPasswordIntegrationTests.PostLoginAsync(
                client, "truenas-admin", "wrong-password", loginPage, cancellationToken);
            var page = await response.Content.ReadAsStringAsync(cancellationToken);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains(expectedMessage, page, StringComparison.Ordinal);
            using var keys = await client.GetAsync("/Admin/Keys", cancellationToken);
            Assert.Equal(HttpStatusCode.Redirect, keys.StatusCode);
        }
        finally
        {
            _factory.TrueNasAdminAuth.PasswordHandler = null;
        }
    }

    [Fact]
    public async Task ApiKeySignIn_WithTrueNasAdminKey_CreatesSession()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        _factory.TrueNasAdminAuth.ApiKeyHandler = (apiKey, username) =>
            apiKey == "1-truenas-api-key" && username == "truenas_admin"
                ? TrueNasAdminAuthResult.Success("truenas_admin")
                : TrueNasAdminAuthResult.Failure(TrueNasAdminAuthOutcome.InvalidCredentials);
        try
        {
            using var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
            var loginPage = await client.GetStringAsync("/Admin/Login", cancellationToken);
            using var response = await PostApiKeyLoginAsync(client, "truenas_admin", "1-truenas-api-key", loginPage, cancellationToken);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Contains("/Admin/Keys", response.Headers.Location?.ToString(), StringComparison.OrdinalIgnoreCase);

            using var keysResponse = await client.GetAsync("/Admin/Keys", cancellationToken);
            Assert.Equal(HttpStatusCode.OK, keysResponse.StatusCode);
            var keysPage = await keysResponse.Content.ReadAsStringAsync(cancellationToken);
            Assert.Contains("truenas_admin", keysPage, StringComparison.Ordinal);
            Assert.DoesNotContain("1-truenas-api-key", await client.GetStringAsync("/Admin/Keys", cancellationToken), StringComparison.Ordinal);
        }
        finally
        {
            _factory.TrueNasAdminAuth.ApiKeyHandler = null;
        }
    }

    [Fact]
    public async Task ApiKeySignIn_WithoutUsername_PassesNullOwnerToTrueNas()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        _factory.TrueNasAdminAuth.ApiKeyHandler = (apiKey, username) =>
            apiKey == "1-key-only" && username is null
                ? TrueNasAdminAuthResult.Success("truenas_admin")
                : TrueNasAdminAuthResult.Failure(TrueNasAdminAuthOutcome.InvalidCredentials);
        try
        {
            using var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
            var loginPage = await client.GetStringAsync("/Admin/Login", cancellationToken);
            using var response = await PostApiKeyLoginAsync(client, null, "1-key-only", loginPage, cancellationToken);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Contains(_factory.TrueNasAdminAuth.ApiKeyAttempts, attempt =>
                attempt.ApiKey == "1-key-only" && attempt.Username is null);
        }
        finally
        {
            _factory.TrueNasAdminAuth.ApiKeyHandler = null;
        }
    }

    [Theory]
    [InlineData(TrueNasAdminAuthOutcome.InvalidCredentials, "The TrueNAS API key is invalid, expired, or revoked.")]
    [InlineData(TrueNasAdminAuthOutcome.UsernameRequired, "Enter the TrueNAS username that owns this API key")]
    [InlineData(TrueNasAdminAuthOutcome.NotAdministrator, "does not have full administrator privileges")]
    [InlineData(TrueNasAdminAuthOutcome.CredentialExpired, "The TrueNAS API key is expired or revoked.")]
    [InlineData(TrueNasAdminAuthOutcome.Unavailable, "TrueNAS could not be reached")]
    public async Task ApiKeySignIn_WhenTrueNasRejects_ShowsErrorWithoutSession(
        TrueNasAdminAuthOutcome outcome,
        string expectedMessage)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        _factory.TrueNasAdminAuth.ApiKeyHandler = (_, _) => TrueNasAdminAuthResult.Failure(outcome, "test detail");
        try
        {
            using var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
            var loginPage = await client.GetStringAsync("/Admin/Login", cancellationToken);
            using var response = await PostApiKeyLoginAsync(client, null, "1-bad-key", loginPage, cancellationToken);
            var page = await response.Content.ReadAsStringAsync(cancellationToken);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains(expectedMessage, page, StringComparison.Ordinal);
            using var keys = await client.GetAsync("/Admin/Keys", cancellationToken);
            Assert.Equal(HttpStatusCode.Redirect, keys.StatusCode);
        }
        finally
        {
            _factory.TrueNasAdminAuth.ApiKeyHandler = null;
        }
    }

    [Fact]
    public async Task AppRecoveryKeySignIn_StillWorksForBootstrapToken()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
        var loginPage = await client.GetStringAsync("/Admin/Login", cancellationToken);
        using var response = await client.PostAsync("/Admin/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Token"] = McpApplicationFactory.BearerToken,
            ["__RequestVerificationToken"] = WebAdminIntegrationTests.GetAntiforgeryToken(loginPage)
        }), cancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        using var keys = await client.GetAsync("/Admin/Keys", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, keys.StatusCode);
    }

    private static Task<HttpResponseMessage> PostApiKeyLoginAsync(
        HttpClient client,
        string? username,
        string apiKey,
        string loginPage,
        CancellationToken cancellationToken)
    {
        var form = new Dictionary<string, string>
        {
            ["ApiKeyUsername"] = username ?? string.Empty,
            ["ApiKey"] = apiKey,
            ["__RequestVerificationToken"] = WebAdminIntegrationTests.GetAntiforgeryToken(loginPage)
        };
        return client.PostAsync("/Admin/Login", new FormUrlEncodedContent(form), cancellationToken);
    }
}

public sealed class TrueNasConfiguredAdminStillWorksTests : IClassFixture<ConfiguredAdminApplicationFactory>
{
    private readonly ConfiguredAdminApplicationFactory _factory;

    public TrueNasConfiguredAdminStillWorksTests(ConfiguredAdminApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task ConfiguredLocalAdminFallback_StillSignsInWhenTrueNasIsUnavailable()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        _factory.TrueNasAdminAuth.PasswordHandler = (_, _) =>
            TrueNasAdminAuthResult.Failure(TrueNasAdminAuthOutcome.Unavailable, "offline");
        try
        {
            using var client = _factory.CreateClient(new() { AllowAutoRedirect = false });
            var loginPage = await client.GetStringAsync("/Admin/Login", cancellationToken);
            using var response = await AdminPasswordIntegrationTests.PostLoginAsync(
                client,
                ConfiguredAdminApplicationFactory.AdminUsername,
                ConfiguredAdminApplicationFactory.AdminPassword,
                loginPage,
                cancellationToken);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Empty(_factory.TrueNasAdminAuth.PasswordAttempts);
        }
        finally
        {
            _factory.TrueNasAdminAuth.PasswordHandler = null;
        }
    }
}
