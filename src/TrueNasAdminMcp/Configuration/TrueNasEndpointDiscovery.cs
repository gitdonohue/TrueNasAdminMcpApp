using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace TrueNasAdminMcp.Configuration;

public interface ITrueNasEndpointDiscovery
{
    Task<string?> DiscoverAsync(string? requestHost, CancellationToken cancellationToken = default);
}

/// <summary>
/// Best-effort detection of the TrueNAS Web UI/API address by probing common TrueNAS HTTPS ports on the
/// host the user is already reaching this app on. The public /api/versions endpoint is used so no
/// credentials are sent during discovery.
/// </summary>
public sealed class TrueNasEndpointDiscovery : ITrueNasEndpointDiscovery, IDisposable
{
    private static readonly int[] CandidatePorts =
    {
        443, 4443, 8443, 9443, 7443, 10443,
        1443, 2443, 3443, 4043, 444, 4444, 5443, 6443, 8444, 9444
    };

    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(5);
    private readonly IOptions<McpOptions> _mcpOptions;
    private readonly IConfiguration _configuration;
    private readonly HttpClient _client;
    private readonly ConcurrentDictionary<string, (DateTimeOffset ExpiresUtc, string? Address)> _cache = new(StringComparer.OrdinalIgnoreCase);

    public TrueNasEndpointDiscovery(IOptions<McpOptions> mcpOptions, IConfiguration configuration)
    {
        _mcpOptions = mcpOptions;
        _configuration = configuration;
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromMilliseconds(500),
            SslOptions = new SslClientAuthenticationOptions
            {
#pragma warning disable CA5359 // Unauthenticated /api/versions probe only; no credentials are sent.
                RemoteCertificateValidationCallback = static (_, _, _, _) => true
#pragma warning restore CA5359
            }
        };
        _client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMilliseconds(900)
        };
    }

    public async Task<string?> DiscoverAsync(string? requestHost, CancellationToken cancellationToken = default)
    {
        var cacheKey = (requestHost ?? string.Empty).Trim();
        if (_cache.TryGetValue(cacheKey, out var cached) && cached.ExpiresUtc > DateTimeOffset.UtcNow)
        {
            return cached.Address;
        }

        var hosts = await ResolveCandidateHostsAsync(requestHost, cancellationToken).ConfigureAwait(false);
        if (hosts.Count == 0)
        {
            _cache[cacheKey] = (DateTimeOffset.UtcNow.Add(CacheDuration), null);
            return null;
        }

        var options = _mcpOptions.Value;
        var excludedPorts = new HashSet<int>
        {
            options.HttpPort,
            options.HttpsPort,
            options.LocalMcpHttpPort,
            options.LocalAdminHttpPort
        };
        var probes = new List<Task<string?>>();
        foreach (var host in hosts)
        {
            foreach (var port in CandidatePorts)
            {
                if (excludedPorts.Contains(port) || port is < 1 or > 65535)
                {
                    continue;
                }

                probes.Add(ProbeAsync(host, port, cancellationToken));
            }
        }

        var results = await Task.WhenAll(probes).ConfigureAwait(false);
        var discovered = results.FirstOrDefault(static result => result is not null);
        _cache[cacheKey] = (DateTimeOffset.UtcNow.Add(CacheDuration), discovered);
        return discovered;
    }

    private async Task<IReadOnlyList<string>> ResolveCandidateHostsAsync(string? requestHost, CancellationToken cancellationToken)
    {
        var hosts = new List<string>();
        var hostnames = new List<string>();

        void AddIpCandidate(string? value)
        {
            var trimmed = value?.Trim().Trim('[', ']');
            if (string.IsNullOrWhiteSpace(trimmed) || !IPAddress.TryParse(trimmed, out var address) || IPAddress.IsLoopback(address))
            {
                return;
            }

            if (!hosts.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
            {
                hosts.Add(trimmed);
            }
        }

        void AddHostnameCandidate(string? value)
        {
            var trimmed = value?.Trim().Trim('[', ']');
            if (string.IsNullOrWhiteSpace(trimmed) ||
                trimmed.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("CHANGE_ME", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (IPAddress.TryParse(trimmed, out var address))
            {
                if (!IPAddress.IsLoopback(address))
                {
                    AddIpCandidate(trimmed);
                }

                return;
            }

            if (!hostnames.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
            {
                hostnames.Add(trimmed);
            }
        }

        // Prefer an explicit request IP, then explicit IPs from AllowedHosts (the quick manifest puts the TrueNAS IP there).
        AddHostnameCandidate(requestHost);
        foreach (var allowedHost in (_configuration["AllowedHosts"] ?? string.Empty)
                     .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (allowedHost != "*")
            {
                AddHostnameCandidate(allowedHost);
            }
        }

        foreach (var hostname in hostnames)
        {
            try
            {
                var addresses = await Dns.GetHostAddressesAsync(hostname, cancellationToken).ConfigureAwait(false);
                foreach (var address in addresses)
                {
                    if (!IPAddress.IsLoopback(address) && address.AddressFamily is System.Net.Sockets.AddressFamily.InterNetwork or System.Net.Sockets.AddressFamily.InterNetworkV6)
                    {
                        AddIpCandidate(address.ToString());
                    }
                }
            }
            catch (Exception exception) when (exception is System.Net.Sockets.SocketException or ArgumentException or OperationCanceledException)
            {
                // Hostname not resolvable from the container; try the remaining candidates.
            }
        }

        return hosts;
    }

    private async Task<string?> ProbeAsync(string host, int port, CancellationToken cancellationToken)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(900));
            var formattedHost = IPAddress.TryParse(host, out var address) && address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
                ? $"[{host}]"
                : host;
            using var response = await _client.GetAsync($"https://{formattedHost}:{port}/api/versions", timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token).ConfigureAwait(false);
            if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.GetArrayLength() == 0)
            {
                return null;
            }

            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || !(item.GetString()?.StartsWith('v') ?? false))
                {
                    return null;
                }
            }

            return port == 443 ? formattedHost : $"{formattedHost}:{port}";
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or OperationCanceledException or JsonException or IOException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        _client.Dispose();
    }
}
