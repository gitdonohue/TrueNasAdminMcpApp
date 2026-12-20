using System.Text.Json;

namespace TrueNasAdminMcp.Configuration;

public sealed class FirstRunSettings
{
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    public string Uri { get; set; } = string.Empty;

    public string Username { get; set; } = string.Empty;

    public bool AllowInsecureCertificate { get; set; }

    public bool ReadOnly { get; set; }

    public static string SettingsPath(string dataDirectory) => Path.Combine(dataDirectory, "truenas-settings.json");

    public static string ApiKeyPath(string dataDirectory) => Path.Combine(dataDirectory, "truenas_api_key");

    public static void Save(string dataDirectory, FirstRunSettings settings, string apiKey)
    {
        Directory.CreateDirectory(dataDirectory);
        WriteProtectedText(SettingsPath(dataDirectory), JsonSerializer.Serialize(settings, SerializerOptions));
        WriteProtectedText(ApiKeyPath(dataDirectory), apiKey);
    }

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
        var savedApiKeyPath = ApiKeyPath(dataDirectory);
        if (File.Exists(savedApiKeyPath))
        {
            options.ApiKey = string.Empty;
            options.ApiKeyFile = savedApiKeyPath;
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
