using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using TrueNasAdminMcp.Security;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class McpAccessIntegrationTests : IClassFixture<McpApplicationFactory>
{
    private readonly McpApplicationFactory _factory;

    public McpAccessIntegrationTests(McpApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task HttpAndAnonymousAccess_AreEnforcedAndTakeEffectImmediately()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var access = _factory.Services.GetRequiredService<IMcpAccessPolicy>();
        using var httpsClient = _factory.CreateClient();
        using var httpClient = _factory.CreateHttpClient();

        Assert.Equal(HttpStatusCode.Forbidden, await PostMcpAsync(httpClient, "valid-token", cancellationToken));

        await access.SetHttpAsync(true, cancellationToken);
        await AssertMcpClientCanListToolsAsync(_factory.CreateHttpClient(), includeAuthorization: true, cancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, await PostMcpAsync(httpsClient, null, cancellationToken));

        await access.SetHttpAsync(false, cancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, await PostMcpAsync(httpClient, "valid-token", cancellationToken));

        await access.SetAnonymousAsync(true, cancellationToken);
        await AssertMcpClientCanListToolsAsync(_factory.CreateClient(), includeAuthorization: false, cancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, await PostMcpAsync(httpsClient, "invalid-token", cancellationToken));

        await access.SetLockdownAsync(true, cancellationToken);
        var lockdownResponse = await PostMcpWithBodyAsync(httpsClient, McpApplicationFactory.BearerToken, cancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, lockdownResponse.StatusCode);
        Assert.Contains("Lift the lockdown", lockdownResponse.Body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/Admin/Keys", lockdownResponse.Body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await PostMcpAsync(httpClient, null, cancellationToken));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await PostMcpAsync(httpsClient, null, cancellationToken));

        await access.SetLockdownAsync(false, cancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, await PostMcpAsync(httpsClient, "invalid-token", cancellationToken));

        await access.SetAnonymousAsync(false, cancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, await PostMcpAsync(httpsClient, null, cancellationToken));
    }

    private static async Task<(HttpStatusCode StatusCode, string Body)> PostMcpWithBodyAsync(HttpClient client, string? token, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var response = await client.SendAsync(request, cancellationToken);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken));
    }

    private static async Task<HttpStatusCode> PostMcpAsync(HttpClient client, string? token, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var response = await client.SendAsync(request, cancellationToken);
        return response.StatusCode;
    }

    private static async Task AssertMcpClientCanListToolsAsync(HttpClient httpClient, bool includeAuthorization, CancellationToken cancellationToken)
    {
        using (httpClient)
        {
            var options = new HttpClientTransportOptions
            {
                Endpoint = new Uri(httpClient.BaseAddress!, "/mcp"),
                TransportMode = HttpTransportMode.StreamableHttp
            };
            if (includeAuthorization)
            {
                options.AdditionalHeaders = new Dictionary<string, string>
                {
                    ["Authorization"] = $"Bearer {McpApplicationFactory.BearerToken}"
                };
            }

            await using var transport = new HttpClientTransport(options, httpClient);
            await using var client = await McpClient.CreateAsync(transport, cancellationToken: cancellationToken);
            var tools = await client.ListToolsAsync(cancellationToken: cancellationToken);
            Assert.Contains(tools, tool => tool.Name == "truenas_system_overview");
        }
    }
}
