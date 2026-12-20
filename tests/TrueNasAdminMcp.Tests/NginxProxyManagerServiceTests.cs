using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;
using TrueNasAdminMcp.Nginx;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class NginxProxyManagerServiceTests
{
    [Fact]
    public async Task AddMcpLocationsAsync_BuildsLocalMcpAndAdminLocations()
    {
        var host = new NginxProxyHost(
            4,
            new[] { "apps.example.com" },
            "http",
            "192.168.1.10",
            3000,
            0,
            false,
            true,
            null,
            Array.Empty<string>());
        var client = new RecordingNginxClient(host);
        var service = new NginxProxyManagerService(
            client,
            Options.Create(new McpOptions { LocalMcpHttpPort = 9082, LocalAdminHttpPort = 9083 }));

        var updated = await service.AddMcpLocationsAsync(
            "http://npm.local:81",
            "admin@example.com",
            "npm-secret",
            4,
            " host.docker.internal ",
            TestContext.Current.CancellationToken);

        Assert.Equal(host, updated);
        Assert.Equal(4, client.LastProxyHostId);
        Assert.Collection(
            client.LastLocations!,
            location =>
            {
                Assert.Equal("/mcp", location.Path);
                Assert.Equal("http", location.ForwardScheme);
                Assert.Equal("host.docker.internal", location.ForwardHost);
                Assert.Equal(9082, location.ForwardPort);
                Assert.Contains("proxy_buffering off", location.AdvancedConfig, StringComparison.Ordinal);
                Assert.Contains("proxy_read_timeout 3600s", location.AdvancedConfig, StringComparison.Ordinal);
            },
            location =>
            {
                Assert.Equal("/mcp-admin", location.Path);
                Assert.Equal("host.docker.internal", location.ForwardHost);
                Assert.Equal(9083, location.ForwardPort);
            });
        Assert.Equal("http://apps.example.com/mcp", NginxProxyManagerService.BuildEndpointUrl(updated, "/mcp"));
        Assert.Equal("http://apps.example.com/mcp-admin", NginxProxyManagerService.BuildEndpointUrl(updated, "/mcp-admin"));
        Assert.Equal("https", (updated with { CertificateId = 2 }).ExternalScheme);
    }

    [Fact]
    public async Task AddMcpLocationsAsync_RejectsDisabledLocalPortsAndInvalidForwardHost()
    {
        var client = new RecordingNginxClient();
        var disabledMcp = new NginxProxyManagerService(
            client,
            Options.Create(new McpOptions { LocalMcpHttpPort = 0, LocalAdminHttpPort = 8083 }));
        var disabledAdmin = new NginxProxyManagerService(
            client,
            Options.Create(new McpOptions { LocalMcpHttpPort = 8082, LocalAdminHttpPort = 0 }));
        var enabled = new NginxProxyManagerService(
            client,
            Options.Create(new McpOptions { LocalMcpHttpPort = 8082, LocalAdminHttpPort = 8083 }));

        var mcpException = await Assert.ThrowsAsync<NginxProxyManagerException>(() =>
            disabledMcp.AddMcpLocationsAsync("http://npm.local:81", "admin@example.com", "secret", 4, "127.0.0.1", TestContext.Current.CancellationToken));
        var adminException = await Assert.ThrowsAsync<NginxProxyManagerException>(() =>
            disabledAdmin.AddMcpLocationsAsync("http://npm.local:81", "admin@example.com", "secret", 4, "127.0.0.1", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            enabled.AddMcpLocationsAsync("http://npm.local:81", "admin@example.com", "secret", 4, "bad host; value", TestContext.Current.CancellationToken));

        Assert.Contains("LocalMcpHttpPort", mcpException.Message, StringComparison.Ordinal);
        Assert.Contains("LocalAdminHttpPort", adminException.Message, StringComparison.Ordinal);
        Assert.Empty(client.LastLocations ?? Array.Empty<NginxCustomLocation>());
    }

    [Fact]
    public void BuildEndpointUrl_RequiresDomainName()
    {
        var host = new NginxProxyHost(1, Array.Empty<string>(), "http", "127.0.0.1", 80, 0, false, true, null, Array.Empty<string>());

        Assert.Throws<NginxProxyManagerException>(() => NginxProxyManagerService.BuildEndpointUrl(host, "/mcp"));
    }

    private sealed class RecordingNginxClient : INginxProxyManagerClient
    {
        private readonly NginxProxyHost _host;

        public RecordingNginxClient(NginxProxyHost? host = null)
        {
            _host = host ?? new NginxProxyHost(4, new[] { "apps.example.com" }, "http", "127.0.0.1", 80, 0, false, true, null, Array.Empty<string>());
        }

        public int? LastProxyHostId { get; private set; }

        public IReadOnlyList<NginxCustomLocation>? LastLocations { get; private set; }

        public Task<IReadOnlyList<NginxProxyHost>> GetProxyHostsAsync(
            string baseUrl,
            string identity,
            string secret,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<NginxProxyHost>>(new[] { _host });
        }

        public Task<NginxProxyHost> AddCustomLocationsAsync(
            string baseUrl,
            string identity,
            string secret,
            int proxyHostId,
            IReadOnlyList<NginxCustomLocation> locations,
            CancellationToken cancellationToken = default)
        {
            LastProxyHostId = proxyHostId;
            LastLocations = locations;
            return Task.FromResult(_host with { Id = proxyHostId });
        }
    }
}
