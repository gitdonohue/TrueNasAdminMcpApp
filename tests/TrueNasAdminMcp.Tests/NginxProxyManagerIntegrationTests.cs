using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TrueNasAdminMcp.Nginx;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class NginxProxyManagerIntegrationTests : IClassFixture<NginxAdminApplicationFactory>
{
    private readonly NginxAdminApplicationFactory _factory;

    public NginxProxyManagerIntegrationTests(NginxAdminApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task AdministratorCanAddNginxCustomLocationsAndSeeEndpoints()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = _factory.CreateClient();
        var page = await LoginAsync(client, cancellationToken);
        Assert.Contains("Nginx reverse proxy", page, StringComparison.Ordinal);
        Assert.Contains("nginx-proxy-manager is running", page, StringComparison.Ordinal);
        Assert.Contains("value=\"http://192.168.1.10:30020\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("https://apps.example.com/mcp-admin", page, StringComparison.Ordinal);

        page = await PostFormAsync(client, page, "SaveNginxConnection", new Dictionary<string, string>
        {
            ["NginxUrl"] = "http://192.168.1.10:30020/",
            ["NginxIdentity"] = "admin@example.com",
            ["NginxPassword"] = "npm-secret-password",
            ["NginxForwardHost"] = "127.0.0.1"
        }, cancellationToken);
        Assert.Contains("Connected to Nginx Proxy Manager and loaded 1 proxy host(s).", page, StringComparison.Ordinal);
        Assert.Contains("apps.example.com", page, StringComparison.Ordinal);
        Assert.Contains("value=\"7\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("npm-secret-password", page, StringComparison.Ordinal);
        Assert.Equal("http://192.168.1.10:30020", _factory.Nginx.LastUrl);
        Assert.Equal("admin@example.com", _factory.Nginx.LastIdentity);
        Assert.Equal("npm-secret-password", _factory.Nginx.LastSecret);

        var settingsJson = await File.ReadAllTextAsync(
            NginxProxyManagerSettings.SettingsPath(_factory.DataDirectory),
            cancellationToken);
        Assert.Contains("http://192.168.1.10:30020", settingsJson, StringComparison.Ordinal);
        Assert.DoesNotContain("npm-secret-password", settingsJson, StringComparison.Ordinal);
        Assert.Equal(
            "npm-secret-password",
            await File.ReadAllTextAsync(NginxProxyManagerSettings.PasswordPath(_factory.DataDirectory), cancellationToken));

        page = await PostFormAsync(client, page, "AddNginxLocations", new Dictionary<string, string>
        {
            ["ProxyHostId"] = "7"
        }, cancellationToken);
        Assert.Contains("Added /mcp and /mcp-admin custom locations to apps.example.com", page, StringComparison.Ordinal);
        Assert.Contains("value=\"https://apps.example.com/mcp\"", page, StringComparison.Ordinal);
        Assert.Contains("value=\"https://apps.example.com/mcp-admin\"", page, StringComparison.Ordinal);
        Assert.Equal(1, _factory.Nginx.AddCalls);
        Assert.Equal(7, _factory.Nginx.LastProxyHostId);
        Assert.Collection(
            _factory.Nginx.LastLocations!,
            location =>
            {
                Assert.Equal("/mcp", location.Path);
                Assert.Equal("http", location.ForwardScheme);
                Assert.Equal("127.0.0.1", location.ForwardHost);
                Assert.Equal(8082, location.ForwardPort);
                Assert.Contains("proxy_buffering off", location.AdvancedConfig, StringComparison.Ordinal);
            },
            location =>
            {
                Assert.Equal("/mcp-admin", location.Path);
                Assert.Equal("http", location.ForwardScheme);
                Assert.Equal("127.0.0.1", location.ForwardHost);
                Assert.Equal(8083, location.ForwardPort);
                Assert.Contains("proxy_buffering off", location.AdvancedConfig, StringComparison.Ordinal);
            });

        var saved = NginxProxyManagerSettings.Load(_factory.DataDirectory);
        Assert.Equal(7, saved.ProxyHostId);
        Assert.Equal("apps.example.com", saved.ProxyHostDomain);
        Assert.Equal("https://apps.example.com/mcp", saved.McpEndpointUrl);
        Assert.Equal("https://apps.example.com/mcp-admin", saved.AdminEndpointUrl);

        page = await client.GetStringAsync("/Admin/Keys", cancellationToken);
        Assert.Contains("value=\"https://apps.example.com/mcp\"", page, StringComparison.Ordinal);
        Assert.Contains("value=\"https://apps.example.com/mcp-admin\"", page, StringComparison.Ordinal);
        Assert.DoesNotContain("npm-secret-password", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NginxPanelIsHiddenWhenNginxIsNotRunningOnTrueNas()
    {
        await using var factory = new McpApplicationFactory();
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = factory.CreateClient();
        var page = await LoginAsync(client, cancellationToken);

        Assert.DoesNotContain("Nginx reverse proxy", page, StringComparison.Ordinal);
        Assert.DoesNotContain("NGINX MCP ENDPOINT", page, StringComparison.Ordinal);
    }

    private static async Task<string> LoginAsync(HttpClient client, CancellationToken cancellationToken)
    {
        var login = await client.GetStringAsync("/Admin/Login", cancellationToken);
        using var response = await client.PostAsync("/Admin/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Token"] = McpApplicationFactory.BearerToken,
            ["__RequestVerificationToken"] = WebAdminIntegrationTests.GetAntiforgeryToken(login)
        }), cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    private static async Task<string> PostFormAsync(
        HttpClient client,
        string page,
        string handler,
        Dictionary<string, string> fields,
        CancellationToken cancellationToken)
    {
        fields["__RequestVerificationToken"] = WebAdminIntegrationTests.GetAntiforgeryToken(page);
        using var response = await client.PostAsync(
            $"/Admin/Keys?handler={handler}",
            new FormUrlEncodedContent(fields),
            cancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }
}

public sealed class NginxAdminApplicationFactory : McpApplicationFactory
{
    public FakeNginxProxyManagerClient Nginx { get; } = new();

    public NginxAdminApplicationFactory()
    {
        TrueNas.Handler = (method, _) => method switch
        {
            "app.query" => JsonElement.Parse("""
                [
                  {
                    "id": "nginx-proxy-manager",
                    "name": "nginx-proxy-manager",
                    "state": "RUNNING",
                    "portals": { "Web UI": "http://192.168.1.10:30020" }
                  }
                ]
                """),
            _ => JsonElement.Parse("[]")
        };
    }

    public override void ConfigureTestServices(IServiceCollection services)
    {
        services.RemoveAll<INginxProxyManagerClient>();
        services.AddSingleton<INginxProxyManagerClient>(Nginx);
    }
}

public sealed class FakeNginxProxyManagerClient : INginxProxyManagerClient
{
    public int AddCalls { get; private set; }

    public int GetCalls { get; private set; }

    public string? LastUrl { get; private set; }

    public string? LastIdentity { get; private set; }

    public string? LastSecret { get; private set; }

    public int? LastProxyHostId { get; private set; }

    public IReadOnlyList<NginxCustomLocation>? LastLocations { get; private set; }

    public List<NginxProxyHost> Hosts { get; private set; } = new()
    {
        new NginxProxyHost(
            7,
            new[] { "apps.example.com" },
            "http",
            "192.168.1.10",
            3000,
            4,
            false,
            true,
            null,
            Array.Empty<string>())
    };

    public Task<IReadOnlyList<NginxProxyHost>> GetProxyHostsAsync(
        string baseUrl,
        string identity,
        string secret,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        GetCalls++;
        LastUrl = baseUrl;
        LastIdentity = identity;
        LastSecret = secret;
        return Task.FromResult<IReadOnlyList<NginxProxyHost>>(Hosts);
    }

    public Task<NginxProxyHost> AddCustomLocationsAsync(
        string baseUrl,
        string identity,
        string secret,
        int proxyHostId,
        IReadOnlyList<NginxCustomLocation> locations,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        AddCalls++;
        LastUrl = baseUrl;
        LastIdentity = identity;
        LastSecret = secret;
        LastProxyHostId = proxyHostId;
        LastLocations = locations;
        var host = Hosts.First(candidate => candidate.Id == proxyHostId);
        var updated = host with { LocationPaths = locations.Select(location => location.Path).ToArray() };
        Hosts = Hosts.Select(candidate => candidate.Id == proxyHostId ? updated : candidate).ToList();
        return Task.FromResult(updated);
    }
}
