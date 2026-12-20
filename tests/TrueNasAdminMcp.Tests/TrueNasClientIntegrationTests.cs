using System.Net.WebSockets;
using System.Text;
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
using TrueNasAdminMcp.TrueNas;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class TrueNasClientIntegrationTests : IAsyncLifetime
{
    private WebApplication? _server;
    private Uri? _uri;
    private volatile bool _authenticated;
    private volatile bool _authenticationCompleted;
    private volatile bool _failWithMalformedJson;
    private int _apiCallCount;
    private int _authenticationCount;
    private int _connectionCount;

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
    public async Task Client_AuthenticatesBeforePublishingConcurrentConnection()
    {
        await StartServerAsync();
        await using var client = CreateClient();

        var systemTask = client.CallAsync("system.info", Array.Empty<JsonElement>(), TestContext.Current.CancellationToken);
        var poolsTask = client.CallAsync("pool.query", Array.Empty<JsonElement>(), TestContext.Current.CancellationToken);
        var results = await Task.WhenAll(systemTask, poolsTask);

        Assert.Equal("nas-test", results[0].GetProperty("hostname").GetString());
        Assert.Equal("tank", results[1][0].GetProperty("name").GetString());
        Assert.True(_authenticated);
        Assert.Equal(1, _authenticationCount);
        Assert.Equal(1, _connectionCount);
        Assert.Equal(2, _apiCallCount);
    }

    [Fact]
    public async Task Client_ReconnectsAfterReceiveLoopFailure()
    {
        _failWithMalformedJson = true;
        await StartServerAsync();
        await using var client = CreateClient();

        await Assert.ThrowsAsync<IOException>(() =>
            client.CallAsync("system.info", Array.Empty<JsonElement>(), TestContext.Current.CancellationToken));
        var pools = await client.CallAsync("pool.query", Array.Empty<JsonElement>(), TestContext.Current.CancellationToken);

        Assert.Equal("tank", pools[0].GetProperty("name").GetString());
        Assert.Equal(2, _connectionCount);
        Assert.Equal(2, _authenticationCount);
    }

    [Fact]
    public async Task Client_AuthenticatesWithApiKeyAloneWhenUsernameIsBlank()
    {
        await StartServerAsync();
        await using var client = CreateClient(username: string.Empty);

        var result = await client.CallAsync("system.info", Array.Empty<JsonElement>(), TestContext.Current.CancellationToken);

        Assert.Equal("nas-test", result.GetProperty("hostname").GetString());
        Assert.True(_authenticated);
        Assert.Equal(1, _authenticationCount);
        Assert.Equal(1, _connectionCount);
    }

    private TrueNasClient CreateClient(string username = "admin")
    {
        var options = Options.Create(new TrueNasOptions
        {
            Uri = _uri!.ToString(),
            Username = username,
            ApiKey = "1-correct-key",
            AllowInsecureTransport = true,
            RequestTimeoutSeconds = 5
        });
        return new TrueNasClient(new TrueNasOptionsProvider(options), NullLogger<TrueNasClient>.Instance);
    }

    [Fact]
    public async Task Client_UsesUpdatedConnectionSettingsWithoutRestart()
    {
        await StartServerAsync();
        var options = new TrueNasOptions
        {
            Uri = "ws://127.0.0.1:1/api/current",
            Username = "admin",
            ApiKey = "1-correct-key",
            AllowInsecureTransport = true,
            RequestTimeoutSeconds = 5
        };
        var provider = new TrueNasOptionsProvider(Options.Create(options));
        await using var client = new TrueNasClient(provider, NullLogger<TrueNasClient>.Instance);

        var failure = await Assert.ThrowsAsync<WebSocketException>(() =>
            client.CallAsync("system.info", Array.Empty<JsonElement>(), TestContext.Current.CancellationToken));
        Assert.Contains("127.0.0.1:1", failure.Message, StringComparison.Ordinal);
        Assert.Contains("Access keys > TrueNAS connection", failure.Message, StringComparison.Ordinal);

        options.Uri = _uri!.ToString();
        provider.Update(options);
        var result = await client.CallAsync("system.info", Array.Empty<JsonElement>(), TestContext.Current.CancellationToken);
        Assert.Equal("nas-test", result.GetProperty("hostname").GetString());
    }

    private async Task StartServerAsync()
    {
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

    private async Task HandleConnectionAsync(HttpContext context)
    {
        if (context.Request.Path != "/api/current" || !context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        Interlocked.Increment(ref _connectionCount);
        _authenticated = false;
        _authenticationCompleted = false;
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
                var method = request.GetProperty("method").GetString();
                if (_failWithMalformedJson && method == "system.info")
                {
                    _failWithMalformedJson = false;
                    await socket.SendAsync(Encoding.UTF8.GetBytes("{not-json"), WebSocketMessageType.Text, true, context.RequestAborted);
                    continue;
                }

                var responseResult = method switch
                {
                    "auth.login_ex" => Authenticate(request.GetProperty("params")),
                    "auth.login_with_api_key" => AuthenticateWithApiKey(request.GetProperty("params")),
                    "system.info" => AuthorizedResult("{\"hostname\":\"nas-test\"}"),
                    "pool.query" => AuthorizedResult("[{\"name\":\"tank\"}]"),
                    _ => throw new InvalidOperationException($"Unexpected method: {method}")
                };
                var payload = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    jsonrpc = "2.0",
                    id,
                    result = responseResult
                });
                await socket.SendAsync(payload, WebSocketMessageType.Text, true, context.RequestAborted);
                if (method.StartsWith("auth.", StringComparison.Ordinal))
                {
                    _authenticationCompleted = true;
                }
            }
        }
        catch (Exception exception) when (exception is WebSocketException or IOException or OperationCanceledException)
        {
            // Client aborts are expected in the malformed-response reconnection test.
        }
    }

    private JsonElement Authenticate(JsonElement parameters)
    {
        var login = parameters[0];
        Assert.Equal("API_KEY_PLAIN", login.GetProperty("mechanism").GetString());
        Assert.Equal("admin", login.GetProperty("username").GetString());
        Assert.Equal("1-correct-key", login.GetProperty("api_key").GetString());
        _authenticated = true;
        Interlocked.Increment(ref _authenticationCount);
        return JsonElement.Parse("{\"response_type\":\"SUCCESS\"}");
    }

    private JsonElement AuthenticateWithApiKey(JsonElement parameters)
    {
        Assert.Equal("1-correct-key", parameters[0].GetString());
        _authenticated = true;
        Interlocked.Increment(ref _authenticationCount);
        return JsonElement.Parse("true");
    }

    private JsonElement AuthorizedResult(string json)
    {
        Assert.True(_authenticationCompleted, "An API call arrived before authentication completed.");
        Interlocked.Increment(ref _apiCallCount);
        return JsonElement.Parse(json);
    }
}
