using System.Text.Json;

namespace TrueNasAdminMcp.Configuration;

public sealed class FirstRunSettings
{
    public string Uri { get; set; } = string.Empty;

    public string Username { get; set; } = string.Empty;

    public bool AllowInsecureCertificate { get; set; }

    public bool ReadOnly { get; set; }

    public static string SettingsPath(string dataDirectory) => Path.Combine(dataDirectory, "truenas-settings.json");

    public static string ApiKeyPath(string dataDirectory) => Path.Combine(dataDirectory, "truenas_api_key");

    public static void ApplySavedSettings(TrueNasOptions options, string dataDirectory)
    {
        var settingsPath = SettingsPath(dataDirectory);
        if (!File.Exists(settingsPath))
        {
            return;
        }

        var settings = JsonSerializer.Deserialize<FirstRunSettings>(File.ReadAllText(settingsPath));
        if (settings is null)
        {
            return;
        }

        options.Uri = settings.Uri;
        options.Username = settings.Username;
        options.AllowInsecureCertificate = settings.AllowInsecureCertificate;
        options.ReadOnly = settings.ReadOnly;
        if (string.IsNullOrWhiteSpace(options.ApiKey) && string.IsNullOrWhiteSpace(options.ApiKeyFile) && File.Exists(ApiKeyPath(dataDirectory)))
        {
            options.ApiKeyFile = ApiKeyPath(dataDirectory);
        }
    }
}
