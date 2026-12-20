using System.Net.WebSockets;
using System.Text.Json;
using TrueNasAdminMcp.Configuration;
using TrueNasAdminMcp.TrueNas;

namespace TrueNasAdminMcp.Security;

public enum TrueNasAdminAuthOutcome
{
    Success,
    InvalidCredentials,
    OtpRequired,
    CredentialExpired,
    UsernameRequired,
    NotAdministrator,
    Redirected,
    Unavailable
}

public sealed record TrueNasAdminAuthResult(
    TrueNasAdminAuthOutcome Outcome,
    string? Username = null,
    string? Detail = null)
{
    public bool Succeeded => Outcome == TrueNasAdminAuthOutcome.Success;

    public static TrueNasAdminAuthResult Success(string username)
    {
        return new TrueNasAdminAuthResult(TrueNasAdminAuthOutcome.Success, username);
    }

    public static TrueNasAdminAuthResult Failure(TrueNasAdminAuthOutcome outcome, string? detail = null)
    {
        return new TrueNasAdminAuthResult(outcome, null, detail);
    }
}

public interface ITrueNasAdminAuthenticator
{
    Task<TrueNasAdminAuthResult> AuthenticateWithPasswordAsync(
        string username,
        string password,
        CancellationToken cancellationToken = default);

    Task<TrueNasAdminAuthResult> AuthenticateWithApiKeyAsync(
        string apiKey,
        string? username = null,
        CancellationToken cancellationToken = default);
}

public sealed class TrueNasAdminAuthenticator : ITrueNasAdminAuthenticator
{
    public const string SessionKeyId = "truenas-admin";
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    private readonly TrueNasOptionsProvider _optionsProvider;
    private readonly ILogger<TrueNasAdminAuthenticator> _logger;

    public TrueNasAdminAuthenticator(TrueNasOptionsProvider optionsProvider, ILogger<TrueNasAdminAuthenticator> logger)
    {
        _optionsProvider = optionsProvider;
        _logger = logger;
    }

    public Task<TrueNasAdminAuthResult> AuthenticateWithPasswordAsync(
        string username,
        string password,
        CancellationToken cancellationToken = default)
    {
        var normalizedUsername = (username ?? string.Empty).Trim();
        if (normalizedUsername.Length is < 1 or > 256 || string.IsNullOrEmpty(password) || password.Length > 1024)
        {
            return Task.FromResult(TrueNasAdminAuthResult.Failure(TrueNasAdminAuthOutcome.InvalidCredentials));
        }

        return ExecuteAsync(
            normalizedUsername,
            async (options, connection, token) =>
            {
                var login = new
                {
                    mechanism = "PASSWORD_PLAIN",
                    username = normalizedUsername,
                    password,
                    login_options = new { user_info = true, reconnect_token = false }
                };
                var response = await connection.CallAsync("auth.login_ex", new object?[] { login }, token).ConfigureAwait(false);
                return await EvaluateLoginExAsync(connection, response, normalizedUsername, token).ConfigureAwait(false);
            },
            cancellationToken);
    }

    public Task<TrueNasAdminAuthResult> AuthenticateWithApiKeyAsync(
        string apiKey,
        string? username = null,
        CancellationToken cancellationToken = default)
    {
        var normalizedKey = (apiKey ?? string.Empty).Trim();
        var normalizedUsername = (username ?? string.Empty).Trim();
        if (normalizedKey.Length is < 1 or > 512)
        {
            return Task.FromResult(TrueNasAdminAuthResult.Failure(TrueNasAdminAuthOutcome.InvalidCredentials));
        }

        if (normalizedUsername.Length > 256)
        {
            return Task.FromResult(TrueNasAdminAuthResult.Failure(TrueNasAdminAuthOutcome.InvalidCredentials));
        }

        return ExecuteAsync(
            normalizedUsername.Length > 0 ? normalizedUsername : "API key user",
            async (options, connection, token) =>
            {
                if (normalizedUsername.Length > 0)
                {
                    var login = new
                    {
                        mechanism = "API_KEY_PLAIN",
                        username = normalizedUsername,
                        api_key = normalizedKey,
                        login_options = new { user_info = true, reconnect_token = false }
                    };
                    var response = await connection.CallAsync("auth.login_ex", new object?[] { login }, token).ConfigureAwait(false);
                    return await EvaluateLoginExAsync(connection, response, normalizedUsername, token).ConfigureAwait(false);
                }

                JsonElement loginResult;
                try
                {
                    loginResult = await connection.CallAsync("auth.login_with_api_key", new object?[] { normalizedKey }, token).ConfigureAwait(false);
                }
                catch (TrueNasApiException exception) when (exception.Code == -32601)
                {
                    return TrueNasAdminAuthResult.Failure(
                        TrueNasAdminAuthOutcome.UsernameRequired,
                        "This TrueNAS version requires the API key owner's username.");
                }

                if (loginResult.ValueKind != JsonValueKind.True)
                {
                    return TrueNasAdminAuthResult.Failure(TrueNasAdminAuthOutcome.InvalidCredentials);
                }

                var userInfo = await connection.CallAsync("auth.me", Array.Empty<object?>(), token).ConfigureAwait(false);
                return EvaluateUserInfo(userInfo, "API key user");
            },
            cancellationToken);
    }

    private async Task<TrueNasAdminAuthResult> ExecuteAsync(
        string submittedUsername,
        Func<TrueNasOptions, OneShotConnection, CancellationToken, Task<TrueNasAdminAuthResult>> operation,
        CancellationToken cancellationToken)
    {
        var options = _optionsProvider.Current;
        try
        {
            using var socket = await ConnectAsync(options, cancellationToken).ConfigureAwait(false);
            var requestTimeout = TimeSpan.FromSeconds(Math.Clamp(options.RequestTimeoutSeconds, 5, 60));
            var connection = new OneShotConnection(socket, options.MaxMessageBytes, requestTimeout);
            return await operation(options, connection, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is WebSocketException or IOException or InvalidDataException or JsonException or TimeoutException or TrueNasApiException)
        {
            _logger.LogWarning(
                exception,
                "Unable to verify TrueNAS administrator sign-in for {Username} due to a connection or API error.",
                submittedUsername);
            return TrueNasAdminAuthResult.Failure(TrueNasAdminAuthOutcome.Unavailable, exception.Message);
        }
    }

    private async Task<ClientWebSocket> ConnectAsync(TrueNasOptions options, CancellationToken cancellationToken)
    {
        var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(10);
        TrueNasSocketConfiguration.ConfigureTls(socket.Options, options, _logger);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(options.ConnectTimeoutSeconds));
            await socket.ConnectAsync(new Uri(options.Uri), timeout.Token).ConfigureAwait(false);
            return socket;
        }
        catch (WebSocketException exception)
        {
            socket.Dispose();
            throw new WebSocketException(TrueNasSocketConfiguration.BuildConnectionErrorMessage(options.Uri, exception), exception);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            socket.Dispose();
            throw new TimeoutException($"Timed out connecting to TrueNAS at {options.Uri} after {options.ConnectTimeoutSeconds} seconds.", exception);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static async Task<TrueNasAdminAuthResult> EvaluateLoginExAsync(
        OneShotConnection connection,
        JsonElement response,
        string fallbackUsername,
        CancellationToken cancellationToken)
    {
        var responseType = GetString(response, "response_type");
        switch (responseType)
        {
            case "SUCCESS":
                var userInfo = response.TryGetProperty("user_info", out var info) && info.ValueKind == JsonValueKind.Object
                    ? info
                    : await connection.CallAsync("auth.me", Array.Empty<object?>(), cancellationToken).ConfigureAwait(false);
                return EvaluateUserInfo(userInfo, fallbackUsername);
            case "AUTH_ERR":
                return TrueNasAdminAuthResult.Failure(TrueNasAdminAuthOutcome.InvalidCredentials);
            case "OTP_REQUIRED":
                return TrueNasAdminAuthResult.Failure(TrueNasAdminAuthOutcome.OtpRequired);
            case "EXPIRED":
                return TrueNasAdminAuthResult.Failure(TrueNasAdminAuthOutcome.CredentialExpired);
            case "REDIRECT":
                return TrueNasAdminAuthResult.Failure(TrueNasAdminAuthOutcome.Redirected);
            case "DENIED":
                return TrueNasAdminAuthResult.Failure(TrueNasAdminAuthOutcome.NotAdministrator, "TrueNAS denied API access for this account.");
            default:
                return TrueNasAdminAuthResult.Failure(
                    TrueNasAdminAuthOutcome.InvalidCredentials,
                    $"Unexpected TrueNAS authentication response: {responseType ?? "unknown"}.");
        }
    }

    private static TrueNasAdminAuthResult EvaluateUserInfo(JsonElement userInfo, string fallbackUsername)
    {
        if (userInfo.ValueKind != JsonValueKind.Object)
        {
            return TrueNasAdminAuthResult.Failure(TrueNasAdminAuthOutcome.InvalidCredentials);
        }

        var username = GetString(userInfo, "pw_name") ?? GetString(userInfo, "username") ?? fallbackUsername;
        if (string.IsNullOrWhiteSpace(username))
        {
            return TrueNasAdminAuthResult.Failure(TrueNasAdminAuthOutcome.InvalidCredentials);
        }

        if (!userInfo.TryGetProperty("privilege", out var privilege) || privilege.ValueKind != JsonValueKind.Object)
        {
            return TrueNasAdminAuthResult.Failure(TrueNasAdminAuthOutcome.NotAdministrator, "TrueNAS did not return administrator privileges for this account.");
        }

        if (privilege.TryGetProperty("webui_access", out var webUiAccess) && webUiAccess.ValueKind == JsonValueKind.False)
        {
            return TrueNasAdminAuthResult.Failure(TrueNasAdminAuthOutcome.NotAdministrator, "This account does not have TrueNAS web interface access.");
        }

        if (HasFullAdminPrivilege(privilege))
        {
            return TrueNasAdminAuthResult.Success(username.Trim());
        }

        return TrueNasAdminAuthResult.Failure(
            TrueNasAdminAuthOutcome.NotAdministrator,
            "This TrueNAS account does not hold the FULL_ADMIN role.");
    }

    private static bool HasFullAdminPrivilege(JsonElement privilege)
    {
        if (privilege.TryGetProperty("roles", out var roles) && roles.ValueKind == JsonValueKind.Array)
        {
            foreach (var role in roles.EnumerateArray())
            {
                if (role.ValueKind == JsonValueKind.String &&
                    string.Equals(role.GetString(), "FULL_ADMIN", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        if (privilege.TryGetProperty("allowlist", out var allowlist) && allowlist.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in allowlist.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.Object &&
                    string.Equals(GetString(entry, "method"), "*", StringComparison.Ordinal) &&
                    string.Equals(GetString(entry, "resource"), "*", StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string? GetString(JsonElement element, string propertyName)
    {
        return element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(propertyName, out var property) &&
            property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;
    }

    private sealed class OneShotConnection
    {
        private readonly ClientWebSocket _socket;
        private readonly int _maximumMessageBytes;
        private readonly TimeSpan _requestTimeout;

        public OneShotConnection(ClientWebSocket socket, int maximumMessageBytes, TimeSpan requestTimeout)
        {
            _socket = socket;
            _maximumMessageBytes = maximumMessageBytes;
            _requestTimeout = requestTimeout;
        }

        public async Task<JsonElement> CallAsync(string method, object?[] parameters, CancellationToken cancellationToken)
        {
            var id = Guid.NewGuid().ToString("N");
            var payload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                jsonrpc = "2.0",
                id,
                method,
                @params = parameters
            }, SerializerOptions);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_requestTimeout);
            try
            {
                await _socket.SendAsync(new ArraySegment<byte>(payload), WebSocketMessageType.Text, true, timeout.Token).ConfigureAwait(false);
                return await ReceiveResponseAsync(method, id, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"TrueNAS method '{method}' did not respond within {_requestTimeout.TotalSeconds:0} seconds.");
            }
        }

        private async Task<JsonElement> ReceiveResponseAsync(string method, string expectedId, CancellationToken cancellationToken)
        {
            var buffer = new byte[64 * 1024];
            while (true)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult result;
                do
                {
                    result = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        throw new WebSocketException("The TrueNAS server closed the WebSocket connection during authentication.");
                    }

                    if (message.Length + result.Count > _maximumMessageBytes)
                    {
                        throw new InvalidDataException($"A TrueNAS response exceeded the {_maximumMessageBytes}-byte limit.");
                    }

                    message.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                if (result.MessageType != WebSocketMessageType.Text)
                {
                    throw new InvalidDataException("TrueNAS sent an unexpected binary WebSocket message during authentication.");
                }

                using var document = JsonDocument.Parse(message.GetBuffer().AsMemory(0, checked((int)message.Length)));
                var root = document.RootElement;
                if (!root.TryGetProperty("id", out var idElement) ||
                    idElement.ValueKind != JsonValueKind.String ||
                    !string.Equals(idElement.GetString(), expectedId, StringComparison.Ordinal))
                {
                    continue;
                }

                if (root.TryGetProperty("error", out var error))
                {
                    var code = error.TryGetProperty("code", out var codeElement) && codeElement.TryGetInt32(out var parsedCode)
                        ? parsedCode
                        : -32000;
                    var errorMessage = error.TryGetProperty("message", out var messageElement)
                        ? messageElement.GetString() ?? "Unknown JSON-RPC error"
                        : "Unknown JSON-RPC error";
                    if (error.TryGetProperty("data", out var data) &&
                        data.ValueKind == JsonValueKind.Object &&
                        data.TryGetProperty("reason", out var reason) &&
                        reason.ValueKind == JsonValueKind.String)
                    {
                        errorMessage = reason.GetString() ?? errorMessage;
                    }

                    throw new TrueNasApiException(method, code, errorMessage);
                }

                if (root.TryGetProperty("result", out var response))
                {
                    return response.Clone();
                }

                throw new InvalidDataException("TrueNAS returned a JSON-RPC response without a result or error.");
            }
        }
    }
}
