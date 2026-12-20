using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class McpMalformedRequestTests : IClassFixture<McpApplicationFactory>
{
    private readonly McpApplicationFactory _factory;

    public McpMalformedRequestTests(McpApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task MalformedInitializeRequest_ReturnsJsonRpcBadRequest()
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(
                "{\"jsonrpc\":\"2.0\",\"id\":0,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2026-07-28\",\"capabilities\":{},\"clientInfo\":{\"name\":\"opencode\"}}}",
                Encoding.UTF8,
                "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", McpApplicationFactory.BearerToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("\"code\":-32600", body, StringComparison.Ordinal);
        Assert.Contains("Invalid Request", body, StringComparison.Ordinal);
    }
}
