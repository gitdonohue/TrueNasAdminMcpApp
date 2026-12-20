using System.Globalization;
using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;

namespace TrueNasAdminMcp.Nginx;

public sealed class NginxProxyManagerService
{
    private const string McpAdvancedConfig =
        "proxy_buffering off;\nproxy_http_version 1.1;\nproxy_read_timeout 3600s;\nclient_max_body_size 2m;";

    private const string AdminAdvancedConfig = "proxy_buffering off;";

    private readonly INginxProxyManagerClient _client;
    private readonly McpOptions _mcpOptions;

    public NginxProxyManagerService(INginxProxyManagerClient client, IOptions<McpOptions> mcpOptions)
    {
        _client = client;
        _mcpOptions = mcpOptions.Value;
    }

    public Task<IReadOnlyList<NginxProxyHost>> GetProxyHostsAsync(
        string url,
        string identity,
        string secret,
        CancellationToken cancellationToken = default)
    {
        return _client.GetProxyHostsAsync(url, identity, secret, cancellationToken);
    }

    public Task<NginxProxyHost> AddMcpLocationsAsync(
        string url,
        string identity,
        string secret,
        int proxyHostId,
        string forwardHost,
        CancellationToken cancellationToken = default)
    {
        ValidateForwardHost(forwardHost);
        if (_mcpOptions.LocalMcpHttpPort <= 0)
        {
            throw new NginxProxyManagerException("The local-only MCP HTTP port is disabled. Enable Mcp:LocalMcpHttpPort before adding Nginx custom locations.");
        }

        if (_mcpOptions.LocalAdminHttpPort <= 0)
        {
            throw new NginxProxyManagerException("The local-only admin HTTP port is disabled. Enable Mcp:LocalAdminHttpPort before adding Nginx custom locations.");
        }

        var normalizedForwardHost = forwardHost.Trim();
        var locations = new[]
        {
            new NginxCustomLocation(
                "/mcp",
                "http",
                normalizedForwardHost,
                _mcpOptions.LocalMcpHttpPort,
                string.Empty,
                McpAdvancedConfig),
            new NginxCustomLocation(
                "/mcp-admin",
                "http",
                normalizedForwardHost,
                _mcpOptions.LocalAdminHttpPort,
                string.Empty,
                AdminAdvancedConfig)
        };

        return _client.AddCustomLocationsAsync(url, identity, secret, proxyHostId, locations, cancellationToken);
    }

    public static void ValidateForwardHost(string? forwardHost)
    {
        var host = forwardHost?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(host) || host.Length > 255 ||
            host.Any(character => char.IsWhiteSpace(character) || char.IsControl(character) || ";{}\"'#\\$/".Contains(character, StringComparison.Ordinal)))
        {
            throw new ArgumentException("Enter a valid hostname or IP address for the Nginx forward host.");
        }
    }

    public static string BuildEndpointUrl(NginxProxyHost host, string path)
    {
        var domain = host.PrimaryDomain;
        if (string.IsNullOrWhiteSpace(domain))
        {
            throw new NginxProxyManagerException($"Proxy host {host.Id.ToString(CultureInfo.InvariantCulture)} does not have a domain name.");
        }

        return $"{host.ExternalScheme}://{domain}{path}";
    }
}
