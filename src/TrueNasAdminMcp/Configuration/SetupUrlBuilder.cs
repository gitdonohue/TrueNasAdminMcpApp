using System.Net;
using System.Net.Sockets;

namespace TrueNasAdminMcp.Configuration;

public static class SetupUrlBuilder
{
    public static string Build(IConfiguration configuration, string setupCode)
    {
        return BuildCore(configuration, setupCode, useHttp: false);
    }

    public static string BuildHttp(IConfiguration configuration, string setupCode)
    {
        return BuildCore(configuration, setupCode, useHttp: true);
    }

    private static string BuildCore(IConfiguration configuration, string setupCode, bool useHttp)
    {
        var httpPort = configuration.GetValue<int?>("Mcp:HttpPort") ?? 8081;
        var httpsPort = configuration.GetValue<int?>("Mcp:HttpsPort") ?? 8443;
        var baseUrl = configuration["Mcp:PublicBaseUrl"]?.Trim();
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            var configuredHost = FindConcreteAllowedHost(configuration["AllowedHosts"]);
            var host = configuredHost is null ? "localhost" : FormatHost(configuredHost);
            baseUrl = $"{(useHttp ? "http" : "https")}://{host}:{(useHttp ? httpPort : httpsPort)}";
        }
        else if (useHttp)
        {
            var builder = new UriBuilder(baseUrl)
            {
                Scheme = Uri.UriSchemeHttp,
                Port = httpPort
            };
            baseUrl = builder.Uri.GetLeftPart(UriPartial.Path);
        }

        return $"{baseUrl.TrimEnd('/')}/Setup?code={Uri.EscapeDataString(setupCode)}";
    }

    private static string? FindConcreteAllowedHost(string? allowedHosts)
    {
        if (string.IsNullOrWhiteSpace(allowedHosts))
        {
            return null;
        }

        foreach (var candidate in allowedHosts.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (candidate == "*" || candidate.StartsWith("CHANGE_ME", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var host = candidate.Trim('[', ']');
            if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            {
                return "localhost";
            }

            if (IPAddress.TryParse(host, out var address) ||
                Uri.CheckHostName(host) == UriHostNameType.Dns)
            {
                return host;
            }
        }

        return null;
    }

    private static string FormatHost(string host)
    {
        var trimmed = host.Trim('[', ']');
        return IPAddress.TryParse(trimmed, out var address) && address.AddressFamily == AddressFamily.InterNetworkV6
            ? $"[{trimmed}]"
            : trimmed;
    }
}
