using System.Net;
using System.Net.Sockets;

namespace TrueNasAdminMcp.Configuration;

public static class TrueNasEndpoint
{
    public const string DefaultPath = "/api/current";

    /// <summary>
    /// Builds a TrueNAS WebSocket URI from a user-supplied IP address or hostname.
    /// Full ws://, wss://, http://, and https:// URIs are accepted as well so custom ports and paths still work.
    /// </summary>
    public static bool TryBuildUri(string? address, out string uri, out string? error)
    {
        uri = string.Empty;
        error = null;

        var trimmed = address?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            error = "Enter the NAS's IP address or hostname, for example 192.168.1.10.";
            return false;
        }

        if (trimmed.Any(char.IsWhiteSpace))
        {
            error = "Enter a valid IP address or hostname, for example 192.168.1.10.";
            return false;
        }

        string candidate;
        if (trimmed.Contains("://", StringComparison.Ordinal))
        {
            candidate = trimmed;
        }
        else if (trimmed.StartsWith('['))
        {
            candidate = $"wss://{trimmed}";
        }
        else if (IPAddress.TryParse(trimmed, out var parsedAddress) && parsedAddress.AddressFamily == AddressFamily.InterNetworkV6)
        {
            candidate = $"wss://[{trimmed}]{DefaultPath}";
        }
        else
        {
            candidate = $"wss://{trimmed}";
        }

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var parsed) || string.IsNullOrWhiteSpace(parsed.Host))
        {
            error = "Enter a valid IP address or hostname, for example 192.168.1.10.";
            return false;
        }

        string scheme;
        switch (parsed.Scheme)
        {
            case "wss":
                scheme = "wss";
                break;
            case "ws":
                scheme = "ws";
                break;
            case "https":
            case "http":
                scheme = "wss";
                break;
            default:
                error = "Enter a valid IP address, hostname, or wss:// URI.";
                return false;
        }

        if (!string.IsNullOrEmpty(parsed.Query) ||
            !string.IsNullOrEmpty(parsed.Fragment) ||
            !string.IsNullOrEmpty(parsed.UserInfo))
        {
            error = "Enter only an IP address, hostname, or wss:// URI without credentials, a query string, or a fragment.";
            return false;
        }

        var path = parsed.AbsolutePath;
        if (string.IsNullOrEmpty(path) || path == "/")
        {
            path = DefaultPath;
        }

        uri = $"{scheme}://{parsed.Authority}{path}";
        return true;
    }

    /// <summary>
    /// Returns a URI-safe bracketed IPv6 address or plain IPv4 address when <paramref name="host"/> is an IP literal.
    /// </summary>
    public static string? FormatIpLiteral(string? host)
    {
        var trimmed = host?.Trim().Trim('[', ']') ?? string.Empty;
        if (!IPAddress.TryParse(trimmed, out var address))
        {
            return null;
        }

        return address.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{trimmed}]" : trimmed;
    }

    /// <summary>
    /// Returns the host and optional non-default port from a saved TrueNAS WebSocket URI for display in IP-address inputs.
    /// </summary>
    public static string FormatHostAddress(string? uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed) || string.IsNullOrWhiteSpace(parsed.Host))
        {
            return string.Empty;
        }

        var host = parsed.Host.Trim('[', ']');
        var formattedHost = IPAddress.TryParse(host, out var address) && address.AddressFamily == AddressFamily.InterNetworkV6
            ? $"[{host}]"
            : host;
        return parsed.IsDefaultPort ? formattedHost : $"{formattedHost}:{parsed.Port}";
    }
}
