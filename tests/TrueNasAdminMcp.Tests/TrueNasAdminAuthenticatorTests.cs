using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;
using TrueNasAdminMcp.Security;
using TrueNasAdminMcp.TrueNas;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class TrueNasAdminAuthenticatorTests : IAsyncLifetime
{
    private WebApplication? _server;
    private Uri? _uri;
    private Func<string, JsonElement[], ServerResponse>? _handler;
    private readonly List<(string Method, JsonElement[] Parameters)> _requests = new();

    public ValueTask InitializeAsync()
    {
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (_server is not null)
        {
            await _server.StopAsync(TestContext.Current.CancellationToken);
            await _server.DisposeAsync();
        }
    }

    [Fact]
    public async Task Password_AuthLoginEx_SuccessWithFullAdmin_ReturnsNormalizedUsername()
    {
        _handler = (method, parameters) =>
        {
            Assert.Equal("auth.login_ex", method);
            var login = parameters[0];
            Assert.Equal("PASSWORD_PLAIN", login.GetProperty("mechanism").GetString());
            Assert.Equal("truenas_admin", login.GetProperty("username").GetString());
            Assert.Equal("correct-password", login.GetProperty("password").GetString());
            Assert.True(login.GetProperty("login_options").GetProperty("user_info").GetBoolean());
            return ServerResponse.Success(LoginSuccess("truenas_admin", "[\"FULL_ADMIN\"]", webUiAccess: true));
        };

        var result = await AuthenticateAsync(authenticator =>
            authenticator.AuthenticateWithPasswordAsync(" truenas_admin ", "correct-password", TestContext.Current.CancellationToken));

        Assert.Equal(TrueNasAdminAuthOutcome.Success, result.Outcome);
        Assert.Equal("truenas_admin", result.Username);
        Assert.Single(_requests);
    }

    [Theory]
    [InlineData("[]", true)]
    [InlineData("[\"READONLY_ADMIN\"]", true)]
    [InlineData("[\"FULL_ADMIN\"]", false)]
    public async Task Password_AuthLoginEx_WithoutFullAdminPrivilege_IsRejected(string rolesJson, bool webUiAccess)
    {
        _handler = (_, _) => ServerResponse.Success(LoginSuccess("limited", rolesJson, webUiAccess));

        var result = await AuthenticateAsync(authenticator =>
            authenticator.AuthenticateWithPasswordAsync("limited", "password", TestContext.Current.CancellationToken));

        Assert.Equal(TrueNasAdminAuthOutcome.NotAdministrator, result.Outcome);
        Assert.Null(result.Username);
    }

    [Fact]
    public async Task Password_AuthLoginEx_AllowsWildcardAllowlistEntry()
    {
        _handler = (_, _) => ServerResponse.Success(JsonElement.Parse(
            "{\"response_type\":\"SUCCESS\",\"user_info\":{\"pw_name\":\"custom-admin\",\"privilege\":{\"roles\":[],\"allowlist\":[{\"method\":\"*\",\"resource\":\"*\"}]}}}"));

        var result = await AuthenticateAsync(authenticator =>
            authenticator.AuthenticateWithPasswordAsync("custom-admin", "password", TestContext.Current.CancellationToken));

        Assert.Equal(TrueNasAdminAuthOutcome.Success, result.Outcome);
        Assert.Equal("custom-admin", result.Username);
    }

    [Theory]
    [InlineData("AUTH_ERR", TrueNasAdminAuthOutcome.InvalidCredentials)]
    [InlineData("OTP_REQUIRED", TrueNasAdminAuthOutcome.OtpRequired)]
    [InlineData("EXPIRED", TrueNasAdminAuthOutcome.CredentialExpired)]
    [InlineData("REDIRECT", TrueNasAdminAuthOutcome.Redirected)]
    [InlineData("DENIED", TrueNasAdminAuthOutcome.NotAdministrator)]
    public async Task Password_AuthLoginEx_NonSuccessResponse_IsMapped(string responseType, TrueNasAdminAuthOutcome expected)
    {
        _handler = (_, _) => ServerResponse.Success(JsonElement.Parse($"{{\"response_type\":\"{responseType}\"}}"));

        var result = await AuthenticateAsync(authenticator =>
            authenticator.AuthenticateWithPasswordAsync("truenas_admin", "password", TestContext.Current.CancellationToken));

        Assert.Equal(expected, result.Outcome);
    }

    [Fact]
    public async Task Password_AuthLoginEx_MissingUserInfo_FallsBackToAuthMe()
    {
        _handler = (method, _) => method == "auth.me"
            ? ServerResponse.Success(JsonElement.Parse(
                "{\"pw_name\":\"truenas_admin\",\"privilege\":{\"roles\":[\"FULL_ADMIN\"],\"webui_access\":true}}"))
            : ServerResponse.Success(JsonElement.Parse("{\"response_type\":\"SUCCESS\",\"user_info\":null}"));

        var result = await AuthenticateAsync(authenticator =>
            authenticator.AuthenticateWithPasswordAsync("truenas_admin", "password", TestContext.Current.CancellationToken));

        Assert.Equal(TrueNasAdminAuthOutcome.Success, result.Outcome);
        Assert.Equal(new[] { "auth.login_ex", "auth.me" }, _requests.Select(request => request.Method).ToArray());
    }

    [Fact]
    public async Task ApiKey_WithUsername_UsesLoginExApiKeyPlain()
    {
        _handler = (method, parameters) =>
        {
            Assert.Equal("auth.login_ex", method);
            var login = parameters[0];
            Assert.Equal("API_KEY_PLAIN", login.GetProperty("mechanism").GetString());
            Assert.Equal("truenas_admin", login.GetProperty("username").GetString());
            Assert.Equal("1-user-key", login.GetProperty("api_key").GetString());
            return ServerResponse.Success(LoginSuccess("truenas_admin", "[\"FULL_ADMIN\"]", webUiAccess: true));
        };

        var result = await AuthenticateAsync(authenticator =>
            authenticator.AuthenticateWithApiKeyAsync("1-user-key", "truenas_admin", TestContext.Current.CancellationToken));

        Assert.Equal(TrueNasAdminAuthOutcome.Success, result.Outcome);
        Assert.Equal("truenas_admin", result.Username);
    }

    [Fact]
    public async Task ApiKey_WithoutUsername_UsesLoginWithApiKeyThenAuthMe()
    {
        _handler = (method, parameters) =>
        {
            if (method == "auth.login_with_api_key")
            {
                Assert.Single(parameters);
                Assert.Equal("1-user-key", parameters[0].GetString());
                return ServerResponse.Success(JsonElement.Parse("true"));
            }

            Assert.Equal("auth.me", method);
            return ServerResponse.Success(JsonElement.Parse(
                "{\"pw_name\":\"truenas_admin\",\"privilege\":{\"roles\":[\"FULL_ADMIN\"],\"webui_access\":true}}"));
        };

        var result = await AuthenticateAsync(authenticator =>
            authenticator.AuthenticateWithApiKeyAsync("1-user-key", null, TestContext.Current.CancellationToken));

        Assert.Equal(TrueNasAdminAuthOutcome.Success, result.Outcome);
        Assert.Equal("truenas_admin", result.Username);
        Assert.Equal(new[] { "auth.login_with_api_key", "auth.me" }, _requests.Select(request => request.Method).ToArray());
    }

    [Fact]
    public async Task ApiKey_WithoutUsernameWhenLegacyMethodRemoved_RequestsUsername()
    {
        _handler = (method, _) =>
        {
            Assert.Equal("auth.login_with_api_key", method);
            return ServerResponse.Failure(-32601, "Method not found");
        };

        var result = await AuthenticateAsync(authenticator =>
            authenticator.AuthenticateWithApiKeyAsync("1-user-key", null, TestContext.Current.CancellationToken));

        Assert.Equal(TrueNasAdminAuthOutcome.UsernameRequired, result.Outcome);
        Assert.Single(_requests);
    }

    [Fact]
    public async Task ApiKey_WithoutUsernameWhenKeyRejected_ReturnsInvalidCredentials()
    {
        _handler = (_, _) => ServerResponse.Success(JsonElement.Parse("false"));

        var result = await AuthenticateAsync(authenticator =>
            authenticator.AuthenticateWithApiKeyAsync("1-wrong-key", null, TestContext.Current.CancellationToken));

        Assert.Equal(TrueNasAdminAuthOutcome.InvalidCredentials, result.Outcome);
        Assert.Single(_requests);
    }

    [Fact]
    public async Task ApiKey_WithoutUsernameWhenNotAdmin_IsRejected()
    {
        _handler = (method, _) => method == "auth.login_with_api_key"
            ? ServerResponse.Success(JsonElement.Parse("true"))
            : ServerResponse.Success(JsonElement.Parse(
                "{\"pw_name\":\"regular\",\"privilege\":{\"roles\":[\"SHARING_ADMIN\"],\"webui_access\":true}}"));

        var result = await AuthenticateAsync(authenticator =>
            authenticator.AuthenticateWithApiKeyAsync("1-regular-key", null, TestContext.Current.CancellationToken));

        Assert.Equal(TrueNasAdminAuthOutcome.NotAdministrator, result.Outcome);
    }

    [Fact]
    public async Task EmptyCredentials_DoNotConnectOrExposeHandler()
    {
        var result = await AuthenticateAsync(authenticator =>
            authenticator.AuthenticateWithPasswordAsync("", "", TestContext.Current.CancellationToken));

        Assert.Equal(TrueNasAdminAuthOutcome.InvalidCredentials, result.Outcome);
        Assert.Empty(_requests);
    }

    [Fact]
    public async Task UnreachableServer_ReturnsUnavailableWithoutThrowing()
    {
        var options = new TrueNasOptions
        {
            Uri = "ws://127.0.0.1:1/api/current",
            Username = "ignored",
            ApiKey = "ignored",
            AllowInsecureTransport = true,
            ConnectTimeoutSeconds = 2,
            RequestTimeoutSeconds = 5
        };
        var authenticator = new TrueNasAdminAuthenticator(
            new TrueNasOptionsProvider(Options.Create(options)),
            NullLogger<TrueNasAdminAuthenticator>.Instance);

        var result = await authenticator.AuthenticateWithPasswordAsync("truenas_admin", "password", TestContext.Current.CancellationToken);

        Assert.Equal(TrueNasAdminAuthOutcome.Unavailable, result.Outcome);
    }

    private async Task<TrueNasAdminAuthResult> AuthenticateAsync(
        Func<TrueNasAdminAuthenticator, Task<TrueNasAdminAuthResult>> authenticate)
    {
        await StartServerAsync();
        var options = new TrueNasOptions
        {
            Uri = _uri!.ToString(),
            Username = "connection-user",
            ApiKey = "1-connection-key",
            AllowInsecureTransport = true,
            ConnectTimeoutSeconds = 5,
            RequestTimeoutSeconds = 5
        };
        var authenticator = new TrueNasAdminAuthenticator(
            new TrueNasOptionsProvider(Options.Create(options)),
            NullLogger<TrueNasAdminAuthenticator>.Instance);
        try
        {
            return await authenticate(authenticator);
        }
        finally
        {
            await StopServerAsync();
        }
    }

    private async Task StartServerAsync()
    {
        _requests.Clear();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _server = builder.Build();
        _server.UseWebSockets();
        _server.Run(HandleConnectionAsync);
        await _server.StartAsync(TestContext.Current.CancellationToken);
        var address = _server.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!
            .Addresses.Single();
        _uri = new Uri(address.Replace("http://", "ws://", StringComparison.Ordinal) + "/api/current");
    }

    private async Task StopServerAsync()
    {
        if (_server is not null)
        {
            await _server.StopAsync(TestContext.Current.CancellationToken);
            await _server.DisposeAsync();
            _server = null;
        }
    }

    private async Task HandleConnectionAsync(HttpContext context)
    {
        if (context.Request.Path != "/api/current" || !context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        var buffer = new byte[16 * 1024];
        try
        {
            while (socket.State == WebSocketState.Open && !context.RequestAborted.IsCancellationRequested)
            {
                var result = await socket.ReceiveAsync(buffer, context.RequestAborted);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }

                using var document = JsonDocument.Parse(buffer.AsMemory(0, result.Count));
                var request = document.RootElement;
                var id = request.GetProperty("id").GetString();
                var method = request.GetProperty("method").GetString()!;
                var parameters = request.GetProperty("params").EnumerateArray().Select(element => element.Clone()).ToArray();
                _requests.Add((method, parameters));
                var response = _handler?.Invoke(method, parameters) ?? ServerResponse.Failure(-32601, "No handler");
                object payload = response.Error is { } error
                    ? new
                    {
                        jsonrpc = "2.0",
                        id,
                        error = new { code = error.Code, message = error.Message }
                    }
                    : new
                    {
                        jsonrpc = "2.0",
                        id,
                        result = response.Result
                    };
                var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
                await socket.SendAsync(bytes, WebSocketMessageType.Text, true, context.RequestAborted);
            }
        }
        catch (Exception exception) when (exception is WebSocketException or IOException or OperationCanceledException)
        {
            // Client closes the authentication socket after verifying credentials.
        }
    }

    private static JsonElement LoginSuccess(string username, string rolesJson, bool webUiAccess)
    {
        return JsonElement.Parse(
            $"{{\"response_type\":\"SUCCESS\",\"user_info\":{{\"pw_name\":\"{username}\",\"privilege\":{{\"roles\":{rolesJson},\"webui_access\":{(webUiAccess ? "true" : "false")}}}}}}}");
    }

    private sealed record ServerResponse(JsonElement? Result, (int Code, string Message)? Error)
    {
        public static ServerResponse Success(JsonElement result)
        {
            return new ServerResponse(result, null);
        }

        public static ServerResponse Failure(int code, string message)
        {
            return new ServerResponse(null, (code, message));
        }
    }
}
