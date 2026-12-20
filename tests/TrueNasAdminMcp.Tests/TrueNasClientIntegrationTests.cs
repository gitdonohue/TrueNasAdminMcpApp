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
using TrueNasAdminMcp.TrueNas;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class TrueNasClientIntegrationTests : IAsyncLifetime
{
    private WebApplication? _server;
    private Uri? _uri;
    private volatile bool _authenticated;
    private int _apiCallCount;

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
    public async Task Client_AuthenticatesAndCallsJsonRpcOverWebSocket()
    {
        await StartServerAsync();
        var options = Options.Create(new TrueNasOptions
        {
            Uri = _uri!.ToString(),
            Username = "admin",
            ApiKey = "1-correct-key",
            AllowInsecureTransport = true,
            RequestTimeoutSeconds = 5
        });
        await using var client = new TrueNasClient(options, NullLogger<TrueNasClient>.Instance);

        var system = await client.CallAsync("system.info", Array.Empty<JsonElement>(), TestContext.Current.CancellationToken);
        var pools = await client.CallAsync("pool.query", Array.Empty<JsonElement>(), TestContext.Current.CancellationToken);

        Assert.Equal("nas-test", system.GetProperty("hostname").GetString());
        Assert.Equal("tank", pools[0].GetProperty("name").GetString());
        Assert.True(_authenticated);
        Assert.Equal(2, _apiCallCount);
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

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        var buffer = new byte[16 * 1024];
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
            var responseResult = method switch
            {
                "auth.login_ex" => Authenticate(request.GetProperty("params")),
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
        }
    }

    private JsonElement Authenticate(JsonElement parameters)
    {
        var login = parameters[0];
        Assert.Equal("API_KEY_PLAIN", login.GetProperty("mechanism").GetString());
        Assert.Equal("admin", login.GetProperty("username").GetString());
        Assert.Equal("1-correct-key", login.GetProperty("api_key").GetString());
        _authenticated = true;
        return JsonElement.Parse("{\"response_type\":\"SUCCESS\"}");
    }

    private JsonElement AuthorizedResult(string json)
    {
        Assert.True(_authenticated);
        Interlocked.Increment(ref _apiCallCount);
        return JsonElement.Parse(json);
    }
}
