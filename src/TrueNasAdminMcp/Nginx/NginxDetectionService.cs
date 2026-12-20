using System.Globalization;
using System.Net.WebSockets;
using System.Text.Json;
using TrueNasAdminMcp.TrueNas;

namespace TrueNasAdminMcp.Nginx;

public sealed class NginxDetectionService : IDisposable
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);
    private readonly ITrueNasClient _client;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private NginxDetectionResult? _cached;
    private DateTimeOffset _cachedAt;

    public NginxDetectionService(ITrueNasClient client)
    {
        _client = client;
    }

    public async Task<NginxDetectionResult> DetectAsync(CancellationToken cancellationToken = default)
    {
        var cached = _cached;
        if (cached is not null && DateTimeOffset.UtcNow - _cachedAt < CacheDuration)
        {
            return cached;
        }

        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cached = _cached;
            if (cached is not null && DateTimeOffset.UtcNow - _cachedAt < CacheDuration)
            {
                return cached;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ProbeTimeout);
            NginxDetectionResult result;
            try
            {
                var apps = await _client.CallAsync("app.query", Array.Empty<JsonElement>(), timeout.Token).ConfigureAwait(false);
                var detected = FindRunningNginxApp(apps) ?? FindRunningNginxService(
                    await _client.CallAsync("service.query", Array.Empty<JsonElement>(), timeout.Token).ConfigureAwait(false));
                result = detected ?? new NginxDetectionResult(false, null, null, null);
            }
            catch (Exception exception) when (exception is TrueNasApiException or UnauthorizedAccessException or IOException or TimeoutException or WebSocketException or OperationCanceledException or InvalidDataException or JsonException)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }

                result = new NginxDetectionResult(
                    false,
                    null,
                    null,
                    exception is OperationCanceledException
                        ? "Timed out checking whether Nginx is running on TrueNAS."
                        : $"Unable to check whether Nginx is running on TrueNAS: {exception.Message}");
            }

            _cached = result;
            _cachedAt = DateTimeOffset.UtcNow;
            return result;
        }
        finally
        {
            _lock.Release();
        }
    }

    public void Dispose()
    {
        _lock.Dispose();
        GC.SuppressFinalize(this);
    }

    private static NginxDetectionResult? FindRunningNginxApp(JsonElement apps)
    {
        if (apps.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var app in apps.EnumerateArray())
        {
            if (app.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var id = TryGetString(app, "id") ?? string.Empty;
            var name = TryGetString(app, "name") ?? id;
            var description = string.Join(' ', id, name, TryGetString(app, "human_version") ?? string.Empty, TryGetString(app, "version") ?? string.Empty);
            if (!LooksLikeNginx(description) || !IsAppRunning(app))
            {
                continue;
            }

            return new NginxDetectionResult(
                true,
                string.IsNullOrWhiteSpace(name) ? "Nginx" : name,
                TryFindAdminUrl(app),
                null);
        }

        return null;
    }

    private static NginxDetectionResult? FindRunningNginxService(JsonElement services)
    {
        if (services.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var service in services.EnumerateArray())
        {
            if (service.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var name = TryGetString(service, "service") ?? TryGetString(service, "name") ?? TryGetString(service, "id");
            if (string.IsNullOrWhiteSpace(name) || !LooksLikeNginx(name))
            {
                continue;
            }

            var state = TryGetString(service, "state");
            if (!string.IsNullOrWhiteSpace(state) && !state.Equals("RUNNING", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return new NginxDetectionResult(true, name, null, null);
        }

        return null;
    }

    private static bool LooksLikeNginx(string value)
    {
        return value.Contains("nginx", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("proxy-manager", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("proxy manager", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsAppRunning(JsonElement app)
    {
        var state = TryGetString(app, "state");
        if (!string.IsNullOrWhiteSpace(state) && !state.Equals("RUNNING", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (app.TryGetProperty("active_workloads", out var workloads) && workloads.ValueKind == JsonValueKind.Object &&
            workloads.TryGetProperty("containers_running", out var running) &&
            running.ValueKind == JsonValueKind.Number &&
            running.TryGetInt32(out var runningCount))
        {
            return runningCount > 0;
        }

        return true;
    }

    private static string? TryFindAdminUrl(JsonElement app)
    {
        if (app.TryGetProperty("portals", out var portals))
        {
            if (portals.ValueKind == JsonValueKind.Object)
            {
                string? firstUrl = null;
                foreach (var portal in portals.EnumerateObject())
                {
                    if (portal.Value.ValueKind == JsonValueKind.String &&
                        Uri.TryCreate(portal.Value.GetString(), UriKind.Absolute, out var portalUri) &&
                        (portalUri.Scheme == Uri.UriSchemeHttp || portalUri.Scheme == Uri.UriSchemeHttps))
                    {
                        firstUrl ??= portalUri.ToString().TrimEnd('/');
                        if (portal.Name.Contains("web", StringComparison.OrdinalIgnoreCase) ||
                            portal.Name.Contains("ui", StringComparison.OrdinalIgnoreCase) ||
                            portal.Name.Contains("admin", StringComparison.OrdinalIgnoreCase))
                        {
                            return portalUri.ToString().TrimEnd('/');
                        }
                    }
                }

                if (firstUrl is not null)
                {
                    return firstUrl;
                }
            }
            else if (portals.ValueKind == JsonValueKind.String &&
                Uri.TryCreate(portals.GetString(), UriKind.Absolute, out var portalUri))
            {
                return portalUri.ToString().TrimEnd('/');
            }
        }

        if (app.TryGetProperty("config", out var config) &&
            config.ValueKind == JsonValueKind.Object &&
            config.TryGetProperty("network", out var network) &&
            network.ValueKind == JsonValueKind.Object &&
            network.TryGetProperty("web_port", out var webPort) &&
            webPort.ValueKind == JsonValueKind.Object &&
            TryGetInt(webPort, "port_number") is int port &&
            port is > 0 and <= 65535)
        {
            return $"http://host.docker.internal:{port.ToString(CultureInfo.InvariantCulture)}";
        }

        return null;
    }

    private static string? TryGetString(JsonElement element, string propertyName)
    {
        return element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;
    }

    private static int? TryGetInt(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var property))
        {
            return null;
        }

        if (property.ValueKind == JsonValueKind.Number && property.TryGetInt32(out var number))
        {
            return number;
        }

        return property.ValueKind == JsonValueKind.String &&
            int.TryParse(property.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }
}
