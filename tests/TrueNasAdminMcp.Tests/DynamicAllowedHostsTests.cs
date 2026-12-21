using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using TrueNasAdminMcp.Configuration;
using TrueNasAdminMcp.Security;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class AllowedHostsStoreTests
{
    [Fact]
    public async Task SetAsync_PersistsNormalizedHostsAndSignalsChange()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var directory = new TemporaryDirectory();
        var options = Options.Create(new McpOptions { DataDirectory = directory.Path });
        using var store = new AllowedHostsStore(options, NullLogger<AllowedHostsStore>.Instance);
        var initialToken = store.GetChangeToken();
        Assert.True(initialToken.HasChanged == false);

        var saved = await store.SetAsync(
            new[] { "Truenas-MCP.Nanopyro.com", "*.example.com", "192.168.0.10", "truenas-mcp.nanopyro.com" },
            cancellationToken);

        Assert.Equal(new[] { "truenas-mcp.nanopyro.com", "*.example.com", "192.168.0.10" }, saved);
        Assert.True(initialToken.HasChanged);
        Assert.Equal(saved, store.Hosts);
        Assert.True(File.Exists(Path.Combine(directory.Path, "allowed-hosts.json")));

        using var reloaded = new AllowedHostsStore(options, NullLogger<AllowedHostsStore>.Instance);
        Assert.Equal(saved, reloaded.Hosts);
    }

    [Fact]
    public void ParseHostList_SplitsCommasSemicolonsAndWhitespace()
    {
        Assert.Equal(
            new[] { "a.example.com", "b.example.com", "192.168.0.10" },
            AllowedHostsStore.ParseHostList(" a.example.com, b.example.com;\n192.168.0.10 "));
    }

    [Theory]
    [InlineData("https://example.com")]
    [InlineData("example.com/path")]
    [InlineData("example.com:8081")]
    [InlineData("*.192.168.0.10")]
    [InlineData("bad host")]
    public void NormalizeHosts_RejectsInvalidValues(string value)
    {
        Assert.Throws<ArgumentException>(() => AllowedHostsStore.NormalizeHosts(new[] { value }));
    }
}

public sealed class DynamicAllowedHostsApplicationFactory : McpApplicationFactory
{
    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AllowedHosts"] = "localhost;127.0.0.1"
            });
        });
    }
}

public sealed class DynamicAllowedHostsTests : IClassFixture<DynamicAllowedHostsApplicationFactory>
{
    private readonly DynamicAllowedHostsApplicationFactory _factory;

    public DynamicAllowedHostsTests(DynamicAllowedHostsApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SavingAllowedHostInAdminPage_AcceptsNewHostImmediately()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = _factory.CreateClient();
        var login = await client.GetStringAsync("/Admin/Login", cancellationToken);
        using var loginResponse = await client.PostAsync("/Admin/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Token"] = McpApplicationFactory.BearerToken,
            ["__RequestVerificationToken"] = WebAdminIntegrationTests.GetAntiforgeryToken(login)
        }), cancellationToken);
        var page = await loginResponse.Content.ReadAsStringAsync(cancellationToken);
        Assert.Contains("Allowed hostnames", page, StringComparison.Ordinal);

        using var rejectedBefore = await SendWithHostAsync(client, "dynamic-host.example", "/health/live", cancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, rejectedBefore.StatusCode);

        page = await PostAllowedHostsAsync(client, page, "dynamic-host.example", cancellationToken);
        Assert.Contains("Allowed hostnames saved", page, StringComparison.Ordinal);

        using var accepted = await SendWithHostAsync(client, "dynamic-host.example", "/health/live", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);

        using var mcpRequest = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
        };
        mcpRequest.Headers.Host = "dynamic-host.example";
        using var mcpResponse = await client.SendAsync(mcpRequest, cancellationToken);
        Assert.NotEqual(HttpStatusCode.BadRequest, mcpResponse.StatusCode);

        page = await PostAllowedHostsAsync(client, page, string.Empty, cancellationToken);
        Assert.Contains("Additional allowed hostnames cleared", page, StringComparison.Ordinal);

        using var rejectedAfter = await SendWithHostAsync(client, "dynamic-host.example", "/health/live", cancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, rejectedAfter.StatusCode);
    }

    private static async Task<HttpResponseMessage> SendWithHostAsync(
        HttpClient client,
        string host,
        string path,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Host = host;
        return await client.SendAsync(request, cancellationToken);
    }

    private static async Task<string> PostAllowedHostsAsync(
        HttpClient client,
        string page,
        string hosts,
        CancellationToken cancellationToken)
    {
        using var response = await client.PostAsync("/Admin/Keys?handler=SaveAllowedHosts", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["AdditionalAllowedHosts"] = hosts,
            ["__RequestVerificationToken"] = WebAdminIntegrationTests.GetAntiforgeryToken(page)
        }), cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }
}
