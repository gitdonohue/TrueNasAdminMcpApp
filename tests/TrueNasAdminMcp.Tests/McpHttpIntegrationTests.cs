using System.Net;
using System.Net.Http.Headers;
using System.Text;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class McpHttpIntegrationTests : IClassFixture<McpApplicationFactory>
{
    private readonly McpApplicationFactory _factory;

    public McpHttpIntegrationTests(McpApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task HealthEndpoint_IsAnonymous()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task McpEndpoint_RejectsMissingBearerToken()
    {
        using var client = _factory.CreateClient();
        using var content = new StringContent("{}", Encoding.UTF8, "application/json");

        using var response = await client.PostAsync("/mcp", content, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("Bearer", response.Headers.WwwAuthenticate.First().Scheme);
    }

    [Fact]
    public async Task McpProtocol_ListsToolsAndCallsTrueNasThroughStreamableHttp()
    {
        using var httpClient = _factory.CreateClient();
        await using var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(httpClient.BaseAddress!, "/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
            AdditionalHeaders = new Dictionary<string, string>
            {
                ["Authorization"] = $"Bearer {McpApplicationFactory.BearerToken}"
            }
        }, httpClient);

        await using var client = await McpClient.CreateAsync(
            transport,
            cancellationToken: TestContext.Current.CancellationToken);
        var tools = await client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(9, tools.Count);
        Assert.Contains(tools, tool => tool.Name == "truenas_call");

        var result = await client.CallToolAsync(
            "truenas_query",
            new Dictionary<string, object?>
            {
                ["method"] = "pool.query",
                ["filtersJson"] = "[]",
                ["optionsJson"] = "{}"
            },
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotEqual(true, result.IsError);
        var text = Assert.Single(result.Content.OfType<TextContentBlock>());
        Assert.Equal("[]", text.Text.Trim());
        Assert.Equal("pool.query", _factory.TrueNas.Calls.Last().Method);
    }
}
