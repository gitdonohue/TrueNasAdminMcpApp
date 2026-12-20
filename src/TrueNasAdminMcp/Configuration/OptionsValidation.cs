using System.Text;
using Microsoft.Extensions.Options;

namespace TrueNasAdminMcp.Configuration;

public static class OptionsValidation
{
    public static void ValidateMcp(McpOptions options)
    {
        ResolveFileSecret(options.BearerToken, options.BearerTokenFile, "Mcp:BearerTokenFile", value => options.BearerToken = value);
        ResolveFileSecret(options.AdminPassword, options.AdminPasswordFile, "Mcp:AdminPasswordFile", value => options.AdminPassword = value);

        var hasAdminUsername = !string.IsNullOrWhiteSpace(options.AdminUsername);
        var hasAdminPassword = !string.IsNullOrEmpty(options.AdminPassword);
        if (hasAdminUsername != hasAdminPassword)
        {
            throw new OptionsValidationException(
                McpOptions.SectionName,
                typeof(McpOptions),
                new[] { "Set both Mcp:AdminUsername and Mcp:AdminPassword (or Mcp:AdminPasswordFile), or leave both empty." });
        }

        if (hasAdminUsername)
        {
            var adminUsername = options.AdminUsername.Trim();
            if (adminUsername.Length > 64 || adminUsername.Any(char.IsControl) || IsPlaceholder(adminUsername))
            {
                throw new OptionsValidationException(
                    McpOptions.SectionName,
                    typeof(McpOptions),
                    new[] { "Mcp:AdminUsername must be a real username of at most 64 characters without control characters." });
            }

            if (string.IsNullOrWhiteSpace(options.AdminPassword) || options.AdminPassword.Length < 8 ||
                options.AdminPassword.Length > 256 || IsPlaceholder(options.AdminPassword))
            {
                throw new OptionsValidationException(
                    McpOptions.SectionName,
                    typeof(McpOptions),
                    new[] { "Mcp:AdminPassword (or Mcp:AdminPasswordFile) must be a real password between 8 and 256 characters." });
            }

            options.AdminUsername = adminUsername;
        }

        if (options.ActivityRetention is < 100 or > 100_000)
        {
            throw new OptionsValidationException(
                McpOptions.SectionName,
                typeof(McpOptions),
                new[] { "Mcp:ActivityRetention must be between 100 and 100000 events." });
        }

        if (string.IsNullOrWhiteSpace(options.DataDirectory))
        {
            throw new OptionsValidationException(
                McpOptions.SectionName,
                typeof(McpOptions),
                new[] { "Mcp:DataDirectory is required." });
        }

        if (options.HttpPort is < 1 or > 65535 || options.HttpsPort is < 1 or > 65535)
        {
            throw new OptionsValidationException(
                McpOptions.SectionName,
                typeof(McpOptions),
                new[] { "Mcp:HttpPort and Mcp:HttpsPort must be between 1 and 65535." });
        }

        if (options.LocalMcpHttpPort is < 0 or > 65535 || options.LocalAdminHttpPort is < 0 or > 65535)
        {
            throw new OptionsValidationException(
                McpOptions.SectionName,
                typeof(McpOptions),
                new[] { "Mcp:LocalMcpHttpPort and Mcp:LocalAdminHttpPort must be between 0 and 65535 (0 disables the dedicated local port)." });
        }

        var localPorts = new[] { options.LocalMcpHttpPort, options.LocalAdminHttpPort }.Where(port => port != 0).ToArray();
        if (localPorts.Distinct().Count() != localPorts.Length ||
            localPorts.Contains(options.HttpPort) || localPorts.Contains(options.HttpsPort))
        {
            throw new OptionsValidationException(
                McpOptions.SectionName,
                typeof(McpOptions),
                new[] { "Mcp:LocalMcpHttpPort and Mcp:LocalAdminHttpPort must be distinct from each other and from Mcp:HttpPort and Mcp:HttpsPort when enabled." });
        }

        if (!string.IsNullOrWhiteSpace(options.PublicBaseUrl) &&
            (!Uri.TryCreate(options.PublicBaseUrl, UriKind.Absolute, out var publicBaseUri) ||
             (publicBaseUri.Scheme != Uri.UriSchemeHttp && publicBaseUri.Scheme != Uri.UriSchemeHttps)))
        {
            throw new OptionsValidationException(
                McpOptions.SectionName,
                typeof(McpOptions),
                new[] { "Mcp:PublicBaseUrl must be empty or an absolute http:// or https:// URL." });
        }

        if (string.IsNullOrEmpty(options.BearerToken))
        {
            return; // First-run setup creates a managed administrator key through the web UI.
        }

        if (Encoding.UTF8.GetByteCount(options.BearerToken) < 32 || IsPlaceholder(options.BearerToken))
        {
            throw new OptionsValidationException(
                McpOptions.SectionName,
                typeof(McpOptions),
                new[] { "When supplied, Mcp:BearerToken (or Mcp:BearerTokenFile) must contain a random token of at least 32 UTF-8 bytes; deployment placeholders are rejected. Leave it empty to use first-run web setup." });
        }
    }

    public static void ValidateNginx(NginxOptions options)
    {
        try
        {
            Nginx.NginxProxyManagerService.ValidateForwardHost(options.ForwardHost);
        }
        catch (ArgumentException exception)
        {
            throw new OptionsValidationException(NginxOptions.SectionName, typeof(NginxOptions), new[] { $"Nginx:ForwardHost is invalid: {exception.Message}" });
        }
    }

    public static void ValidateTrueNas(TrueNasOptions options)
    {
        ResolveFileSecret(options.ApiKey, options.ApiKeyFile, "TrueNas:ApiKeyFile", value => options.ApiKey = value);

        var failures = new List<string>();
        if (!System.Uri.TryCreate(options.Uri, UriKind.Absolute, out var uri) ||
            (uri.Scheme != "wss" && uri.Scheme != "ws"))
        {
            failures.Add("TrueNas:Uri must be an absolute ws:// or wss:// URI, normally wss://HOST/api/current.");
        }
        else
        {
            if (uri.Scheme == "ws" && !options.AllowInsecureTransport)
            {
                failures.Add("Plain ws:// is disabled. Use wss:// or explicitly set TrueNas:AllowInsecureTransport=true on a trusted network.");
            }

            if (!string.IsNullOrWhiteSpace(uri.Query) || !string.IsNullOrWhiteSpace(uri.Fragment) || !string.IsNullOrWhiteSpace(uri.UserInfo))
            {
                failures.Add("TrueNas:Uri cannot contain user info, a query string, or a fragment.");
            }
        }

        if (IsPlaceholder(options.ApiKey) || IsPlaceholder(options.Username))
        {
            failures.Add("TrueNas:ApiKey and TrueNas:Username must be real values; deployment placeholders are rejected.");
        }

        ValidateRange(failures, options.ConnectTimeoutSeconds, 1, 300, "TrueNas:ConnectTimeoutSeconds", 1, 300);
        ValidateRange(failures, options.RequestTimeoutSeconds, 5, 3600, "TrueNas:RequestTimeoutSeconds", 5, 3600);
        ValidateRange(failures, options.MaxMessageBytes, 1024, 100 * 1024 * 1024, "TrueNas:MaxMessageBytes", 1024, 100 * 1024 * 1024);
        ValidateRange(failures, options.MaxQueryResults, 1, 10_000, "TrueNas:MaxQueryResults", 1, 10_000);
        ValidateRange(failures, options.MaxResultCharacters, 1024, 10_000_000, "TrueNas:MaxResultCharacters", 1024, 10_000_000);

        if (!string.IsNullOrWhiteSpace(options.CertificateAuthorityPath) && !File.Exists(options.CertificateAuthorityPath))
        {
            failures.Add($"TrueNas:CertificateAuthorityPath does not exist: {options.CertificateAuthorityPath}");
        }

        if (failures.Count > 0)
        {
            throw new OptionsValidationException(TrueNasOptions.SectionName, typeof(TrueNasOptions), failures);
        }
    }

    private static void ValidateRange(List<string> failures, int value, int minimum, int maximum, string name, int displayMinimum, int displayMaximum)
    {
        if (value < minimum || value > maximum)
        {
            failures.Add($"{name} must be between {displayMinimum} and {displayMaximum}.");
        }
    }

    private static bool IsPlaceholder(string value)
    {
        return value.StartsWith("CHANGE_ME", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("REPLACE_WITH", StringComparison.OrdinalIgnoreCase);
    }

    private static void ResolveFileSecret(string currentValue, string path, string settingName, Action<string> assign)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(currentValue))
        {
            throw new OptionsValidationException("Configuration", typeof(object), new[] { $"Set either {settingName} or its inline secret counterpart, not both." });
        }

        try
        {
            assign(File.ReadAllText(path).Trim());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new OptionsValidationException("Configuration", typeof(object), new[] { $"Unable to read {settingName}: {exception.Message}" });
        }
    }
}
