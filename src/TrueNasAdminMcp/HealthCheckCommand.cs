using System.Net;

namespace TrueNasAdminMcp;

public static class HealthCheckCommand
{
    public static async Task<int> RunAsync(string? url, CancellationToken cancellationToken = default)
    {
        var endpoint = url ?? Environment.GetEnvironmentVariable("HEALTHCHECK_URL") ?? "http://127.0.0.1:8080/health/live";
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !uri.IsLoopback)
        {
            Console.Error.WriteLine("The health-check URL must be an absolute HTTP(S) loopback URL.");
            return 2;
        }

        using var handler = new HttpClientHandler();
        if (uri.Scheme == Uri.UriSchemeHttps)
        {
            // This callback is restricted to the loopback health probe above; remote TLS remains fully validated.
#pragma warning disable CA5359 // Explicit loopback-only container health probe.
            handler.ServerCertificateCustomValidationCallback = static (_, _, _, _) => true;
#pragma warning restore CA5359
        }

        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
        var allowedHost = (Environment.GetEnvironmentVariable("AllowedHosts") ?? "localhost")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(allowedHost) && allowedHost != "*")
        {
            // Host filtering also applies to loopback probes. Use a configured host while connecting only to loopback.
            client.DefaultRequestHeaders.Host = allowedHost;
        }

        try
        {
            using var response = await client.GetAsync(uri, cancellationToken).ConfigureAwait(false);
            return response.StatusCode == HttpStatusCode.OK ? 0 : 1;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            Console.Error.WriteLine($"Health check failed: {exception.Message}");
            return 1;
        }
    }
}
