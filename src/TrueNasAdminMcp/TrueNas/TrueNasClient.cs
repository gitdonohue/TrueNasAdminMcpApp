using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using TrueNasAdminMcp.Configuration;

namespace TrueNasAdminMcp.TrueNas;

public sealed class TrueNasClient : ITrueNasClient, IAsyncDisposable
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    private readonly TrueNasOptionsProvider _optionsProvider;
    private readonly ILogger<TrueNasClient> _logger;
    private readonly SemaphoreSlim _connectionLock = new(1, 1);
    private Connection? _connection;
    private bool _disposed;

    public TrueNasClient(TrueNasOptionsProvider options, ILogger<TrueNasClient> logger)
    {
        _optionsProvider = options;
        _logger = logger;
    }

    public async Task<JsonElement> CallAsync(
        string method,
        JsonElement[] parameters,
        CancellationToken cancellationToken = default)
    {
        TrueNasMethod.Validate(method);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var snapshot = _optionsProvider.Snapshot();
        var connection = await GetConnectionAsync(snapshot.Revision, cancellationToken).ConfigureAwait(false);
        return await CallOnConnectionAsync(connection, method, parameters, snapshot.Options, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _connectionLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_connection is not null)
            {
                await _connection.DisposeAsync().ConfigureAwait(false);
                _connection = null;
            }
        }
        finally
        {
            _connectionLock.Release();
            _connectionLock.Dispose();
        }
    }

    private async Task<Connection> GetConnectionAsync(long requestedRevision, CancellationToken cancellationToken)
    {
        var existing = _connection;
        if (existing?.IsUsable == true && existing.Revision == requestedRevision)
        {
            return existing;
        }

        await _connectionLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var (options, revision) = _optionsProvider.Snapshot();
            if (_connection?.IsUsable == true && _connection.Revision == revision)
            {
                return _connection;
            }

            if (_connection is not null)
            {
                await _connection.DisposeAsync().ConfigureAwait(false);
                _connection = null;
            }

            var socket = new ClientWebSocket();
            socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
            socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(10);
            ConfigureTls(socket.Options, options);

            var connection = new Connection(socket, options.MaxMessageBytes, revision);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(options.ConnectTimeoutSeconds));
                await socket.ConnectAsync(new Uri(options.Uri), timeout.Token).ConfigureAwait(false);
                connection.StartReceiving();
                await AuthenticateAsync(connection, options, timeout.Token).ConfigureAwait(false);
                _connection = connection;
                _logger.LogInformation("Connected and authenticated to the TrueNAS JSON-RPC API at {Host}.", new Uri(options.Uri).Host);
                return connection;
            }
            catch (WebSocketException exception)
            {
                if (ReferenceEquals(_connection, connection))
                {
                    _connection = null;
                }

                await connection.DisposeAsync().ConfigureAwait(false);
                throw new WebSocketException(BuildConnectionErrorMessage(options.Uri, exception), exception);
            }
            catch
            {
                if (ReferenceEquals(_connection, connection))
                {
                    _connection = null;
                }

                await connection.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _connectionLock.Release();
        }
    }

    private static string BuildConnectionErrorMessage(string uriText, WebSocketException exception)
    {
        var uri = new Uri(uriText);
        var hint = uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            ? "Docker containers cannot resolve mDNS .local names unless the container maps them to the NAS host; use the NAS's LAN IP or a hostname that resolves inside the container."
            : "Verify that the hostname resolves from inside the app container and the TrueNAS WebSocket API is reachable.";
        return $"Unable to connect to TrueNAS at {uri.Scheme}://{uri.Host}:{uri.Port}{uri.AbsolutePath}: {exception.Message}. {hint} Update the connection under Access keys > TrueNAS connection.";
    }

    private void ConfigureTls(ClientWebSocketOptions socketOptions, TrueNasOptions options)
    {
        if (options.AllowInsecureCertificate)
        {
            _logger.LogWarning("TLS certificate validation is disabled for the TrueNAS connection. Use a trusted CA certificate in production.");
#pragma warning disable CA5359 // Explicit opt-in for home-lab self-signed certificates; validation is on by default.
            socketOptions.RemoteCertificateValidationCallback = static (_, _, _, _) => true;
#pragma warning restore CA5359
            return;
        }

        if (string.IsNullOrWhiteSpace(options.CertificateAuthorityPath))
        {
            return;
        }

        var authority = X509Certificate2.CreateFromPem(File.ReadAllText(options.CertificateAuthorityPath));
        socketOptions.RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
        {
            if (certificate is null || (errors & System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch) != 0)
            {
                return false;
            }

            using var chain = new X509Chain();
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(authority);
            using var serverCertificate = X509CertificateLoader.LoadCertificate(certificate.Export(X509ContentType.Cert));
            return chain.Build(serverCertificate);
        };
    }

    private async Task AuthenticateAsync(Connection connection, TrueNasOptions options, CancellationToken cancellationToken)
    {
        var login = ToElement(new
        {
            mechanism = "API_KEY_PLAIN",
            username = options.Username,
            api_key = options.ApiKey,
            login_options = new { user_info = false }
        });

        try
        {
            var response = await CallOnConnectionAsync(
                connection,
                "auth.login_ex",
                new[] { login },
                options,
                cancellationToken).ConfigureAwait(false);

            var responseType = response.TryGetProperty("response_type", out var type)
                ? type.GetString()
                : null;

            if (responseType != "SUCCESS")
            {
                throw new UnauthorizedAccessException($"TrueNAS API-key authentication was not successful (response: {responseType ?? "unknown"}).");
            }
        }
        catch (TrueNasApiException exception) when (exception.Code == -32601)
        {
            _logger.LogInformation("TrueNAS does not expose auth.login_ex; using the legacy API-key login method.");
            var key = ToElement(options.ApiKey);
            var response = await CallOnConnectionAsync(
                connection,
                "auth.login_with_api_key",
                new[] { key },
                options,
                cancellationToken).ConfigureAwait(false);

            if (response.ValueKind != JsonValueKind.True)
            {
                throw new UnauthorizedAccessException("TrueNAS rejected the configured API key.");
            }
        }
    }

    private static async Task<JsonElement> CallOnConnectionAsync(
        Connection connection,
        string method,
        JsonElement[] parameters,
        TrueNasOptions options,
        CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid().ToString("N");
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pendingRequest = new PendingRequest(method, completion);
        if (!connection.Pending.TryAdd(id, pendingRequest))
        {
            throw new InvalidOperationException("Unable to allocate a JSON-RPC request identifier.");
        }

        try
        {
            var payload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                jsonrpc = "2.0",
                id,
                method,
                @params = parameters
            }, SerializerOptions);

            await connection.SendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await connection.Socket.SendAsync(
                    new ArraySegment<byte>(payload),
                    WebSocketMessageType.Text,
                    true,
                    cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                connection.SendLock.Release();
            }

            return await completion.Task
                .WaitAsync(TimeSpan.FromSeconds(options.RequestTimeoutSeconds), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"TrueNAS method '{method}' did not respond within {options.RequestTimeoutSeconds} seconds.");
        }
        finally
        {
            connection.Pending.TryRemove(id, out _);
        }
    }

    private static JsonElement ToElement<T>(T value)
    {
        return JsonSerializer.SerializeToElement(value, SerializerOptions);
    }

    private sealed record PendingRequest(string Method, TaskCompletionSource<JsonElement> Completion);

    private sealed class Connection : IAsyncDisposable
    {
        private readonly int _maximumMessageBytes;
        private readonly CancellationTokenSource _stop = new();
        private Task? _receiveTask;
        private volatile bool _usable = true;

        public Connection(ClientWebSocket socket, int maximumMessageBytes, long revision)
        {
            Socket = socket;
            _maximumMessageBytes = maximumMessageBytes;
            Revision = revision;
        }

        public ClientWebSocket Socket { get; }

        public long Revision { get; }

        public bool IsUsable => _usable && Socket.State == WebSocketState.Open;

        public SemaphoreSlim SendLock { get; } = new(1, 1);

        public ConcurrentDictionary<string, PendingRequest> Pending { get; } = new(StringComparer.Ordinal);

        public void StartReceiving()
        {
            _receiveTask = ReceiveAsync();
        }

        public async ValueTask DisposeAsync()
        {
            _usable = false;
            await _stop.CancelAsync().ConfigureAwait(false);
            try
            {
                if (Socket.State == WebSocketState.Open)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await Socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Client shutting down", timeout.Token).ConfigureAwait(false);
                }
            }
            catch (Exception exception) when (exception is WebSocketException or OperationCanceledException or ObjectDisposedException)
            {
                // The receive loop completes pending calls with the connection error.
            }

            if (_receiveTask is not null)
            {
                try
                {
                    await _receiveTask.ConfigureAwait(false);
                }
                catch
                {
                    // Receive errors have already been propagated to pending calls.
                }
            }

            Socket.Dispose();
            SendLock.Dispose();
            _stop.Dispose();
        }

        private async Task ReceiveAsync()
        {
            Exception? terminalError = null;
            try
            {
                var buffer = new byte[64 * 1024];
                while (!_stop.IsCancellationRequested && Socket.State == WebSocketState.Open)
                {
                    using var message = new MemoryStream();
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await Socket.ReceiveAsync(new ArraySegment<byte>(buffer), _stop.Token).ConfigureAwait(false);
                        if (result.MessageType == WebSocketMessageType.Close)
                        {
                            throw new WebSocketException("The TrueNAS server closed the WebSocket connection.");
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
                        throw new InvalidDataException("TrueNAS sent an unexpected binary WebSocket message.");
                    }

                    ProcessMessage(message.GetBuffer().AsSpan(0, checked((int)message.Length)));
                }
            }
            catch (Exception exception)
            {
                terminalError = exception is OperationCanceledException && _stop.IsCancellationRequested
                    ? new IOException("The TrueNAS connection is shutting down.")
                    : exception;
            }
            finally
            {
                _usable = false;
                try
                {
                    Socket.Abort();
                }
                catch (ObjectDisposedException)
                {
                    // Disposal already invalidated the connection.
                }

                foreach (var pending in Pending.Values)
                {
                    pending.Completion.TrySetException(new IOException("The TrueNAS WebSocket connection was interrupted.", terminalError));
                }

                Pending.Clear();
            }
        }

        private void ProcessMessage(ReadOnlySpan<byte> payload)
        {
            using var document = JsonDocument.Parse(payload.ToArray());
            var root = document.RootElement;
            if (!root.TryGetProperty("id", out var idElement) || idElement.ValueKind != JsonValueKind.String)
            {
                return; // Event notification; subscriptions are intentionally not used.
            }

            var id = idElement.GetString();
            if (id is null || !Pending.TryGetValue(id, out var pending))
            {
                return;
            }

            var completion = pending.Completion;

            if (root.TryGetProperty("error", out var error))
            {
                var code = error.TryGetProperty("code", out var codeElement) && codeElement.TryGetInt32(out var parsedCode)
                    ? parsedCode
                    : -32000;
                var message = error.TryGetProperty("message", out var messageElement)
                    ? messageElement.GetString() ?? "Unknown JSON-RPC error"
                    : "Unknown JSON-RPC error";
                if (error.TryGetProperty("data", out var data) &&
                    data.ValueKind == JsonValueKind.Object &&
                    data.TryGetProperty("reason", out var reason) &&
                    reason.ValueKind == JsonValueKind.String)
                {
                    message = reason.GetString() ?? message;
                }

                completion.TrySetException(new TrueNasApiException(pending.Method, code, message));
                return;
            }

            if (root.TryGetProperty("result", out var result))
            {
                completion.TrySetResult(result.Clone());
            }
            else
            {
                completion.TrySetException(new InvalidDataException("TrueNAS returned a JSON-RPC response without a result or error."));
            }
        }
    }
}
