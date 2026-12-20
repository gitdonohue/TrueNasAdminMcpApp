namespace TrueNasAdminMcp.Nginx;

public interface INginxProxyManagerClient
{
    Task<IReadOnlyList<NginxProxyHost>> GetProxyHostsAsync(
        string baseUrl,
        string identity,
        string secret,
        CancellationToken cancellationToken = default);

    Task<NginxProxyHost> AddCustomLocationsAsync(
        string baseUrl,
        string identity,
        string secret,
        int proxyHostId,
        IReadOnlyList<NginxCustomLocation> locations,
        CancellationToken cancellationToken = default);
}
