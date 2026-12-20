using System.Text.Json;

namespace TrueNasAdminMcp.Nginx;

public sealed class NginxProxyManagerSettings
{
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    public string Url { get; set; } = string.Empty;

    public string Identity { get; set; } = string.Empty;

    public string ForwardHost { get; set; } = string.Empty;

    public int? ProxyHostId { get; set; }

    public string ProxyHostDomain { get; set; } = string.Empty;

    public string McpEndpointUrl { get; set; } = string.Empty;

    public string AdminEndpointUrl { get; set; } = string.Empty;

    public DateTimeOffset? LocationsUpdatedUtc { get; set; }

    public static string SettingsPath(string dataDirectory) => Path.Combine(dataDirectory, "nginx-proxy-manager.json");

    public static string PasswordPath(string dataDirectory) => Path.Combine(dataDirectory, "nginx_proxy_manager_password");

    public static NginxProxyManagerSettings Load(string dataDirectory)
    {
        var path = SettingsPath(dataDirectory);
        if (!File.Exists(path))
        {
            return new NginxProxyManagerSettings();
        }

        try
        {
            return JsonSerializer.Deserialize<NginxProxyManagerSettings>(File.ReadAllText(path)) ?? new NginxProxyManagerSettings();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new NginxProxyManagerSettings();
        }
    }

    public static string? ReadPassword(string dataDirectory)
    {
        var path = PasswordPath(dataDirectory);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var password = File.ReadAllText(path);
            return string.IsNullOrEmpty(password) ? null : password;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void Save(string dataDirectory, NginxProxyManagerSettings settings, string password)
    {
        Directory.CreateDirectory(dataDirectory);
        WriteProtectedText(SettingsPath(dataDirectory), JsonSerializer.Serialize(settings, SerializerOptions));
        if (!string.IsNullOrEmpty(password))
        {
            WriteProtectedText(PasswordPath(dataDirectory), password);
        }
    }

    private static void WriteProtectedText(string path, string value)
    {
        var temporaryPath = path + ".tmp";
        File.WriteAllText(temporaryPath, value);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(temporaryPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        File.Move(temporaryPath, path, true);
    }
}
