using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using TrueNasAdminMcp.Configuration;

namespace TrueNasAdminMcp.Security;

public sealed class AllowedHostsStore : IDisposable
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _path;
    private readonly ILogger<AllowedHostsStore> _logger;
    private readonly SemaphoreSlim _updateLock = new(1, 1);
    private readonly object _sync = new();
    private string[] _hosts = Array.Empty<string>();
    private CancellationTokenSource _changeSource = new();
    private bool _disposed;

    public AllowedHostsStore(IOptions<McpOptions> options, ILogger<AllowedHostsStore> logger)
    {
        _logger = logger;
        var dataDirectory = options.Value.DataDirectory;
        Directory.CreateDirectory(dataDirectory);
        _path = Path.Combine(dataDirectory, "allowed-hosts.json");
        Load();
    }

    public IReadOnlyList<string> Hosts
    {
        get
        {
            lock (_sync)
            {
                return _hosts;
            }
        }
    }

    public IChangeToken GetChangeToken()
    {
        lock (_sync)
        {
            return new CancellationChangeToken(_changeSource.Token);
        }
    }

    public static IReadOnlyList<string> ParseHostList(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Array.Empty<string>();
        }

        return value.Split(
            new[] { ',', ';', ' ', '\t', '\r', '\n' },
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public async Task<IReadOnlyList<string>> SetAsync(IEnumerable<string> hosts, CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeHosts(hosts);
        await _updateLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            }

            var temporaryPath = _path + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(normalized, SerializerOptions));
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(temporaryPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            File.Move(temporaryPath, _path, true);
            lock (_sync)
            {
                _hosts = normalized;
            }

            SignalChanged();
            return normalized;
        }
        finally
        {
            _updateLock.Release();
        }
    }

    public static string[] NormalizeHosts(IEnumerable<string> hosts)
    {
        var normalized = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in hosts)
        {
            var host = raw.Trim().TrimEnd('.');
            if (host.Length == 0)
            {
                continue;
            }

            if (host.Length > 253)
            {
                throw new ArgumentException($"Hostname '{host}' is too long.");
            }

            if (host.Any(char.IsControl) || host.Any(char.IsWhiteSpace))
            {
                throw new ArgumentException($"Hostname '{host}' cannot contain whitespace or control characters.");
            }

            if (host.Contains("://", StringComparison.Ordinal) ||
                host.Contains('/') ||
                host.Contains('?') ||
                host.Contains('#') ||
                host.Contains('@'))
            {
                throw new ArgumentException($"'{host}' must be a hostname or IP address without a scheme, port, or path.");
            }

            var isWildcard = host.StartsWith("*.", StringComparison.Ordinal);
            var candidate = isWildcard ? host[2..] : host;
            string value;
            if (candidate.StartsWith('[') && candidate.EndsWith(']'))
            {
                candidate = candidate[1..^1];
            }

            if (IPAddress.TryParse(candidate, out var address))
            {
                if (isWildcard)
                {
                    throw new ArgumentException($"Wildcard '{host}' is not valid for an IP address.");
                }

                value = address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
                    ? $"[{address}]"
                    : address.ToString();
            }
            else if (Uri.CheckHostName(candidate) == UriHostNameType.Dns && candidate.All(character => character != ':'))
            {
                value = (isWildcard ? "*." : string.Empty) + candidate.ToLowerInvariant();
            }
            else
            {
                throw new ArgumentException($"'{host}' is not a valid hostname or IP address. Enter only the host, without a port.");
            }

            if (value == "*")
            {
                throw new ArgumentException("Enter specific hostnames or wildcard hostnames such as *.example.com.");
            }

            if (seen.Add(value))
            {
                normalized.Add(value);
            }
        }

        return normalized.ToArray();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _updateLock.Dispose();
        lock (_sync)
        {
            _changeSource.Dispose();
        }
    }

    private void Load()
    {
        if (!File.Exists(_path))
        {
            return;
        }

        try
        {
            var loaded = JsonSerializer.Deserialize<string[]>(File.ReadAllText(_path), SerializerOptions);
            if (loaded is not null)
            {
                _hosts = NormalizeHosts(loaded);
            }
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            _logger.LogWarning(exception, "Unable to load persisted allowed hostnames. Only configured AllowedHosts remain active.");
            _hosts = Array.Empty<string>();
        }
    }

    private void SignalChanged()
    {
        CancellationTokenSource previous;
        lock (_sync)
        {
            previous = _changeSource;
            _changeSource = new CancellationTokenSource();
        }

        previous.Cancel();
        previous.Dispose();
    }
}
