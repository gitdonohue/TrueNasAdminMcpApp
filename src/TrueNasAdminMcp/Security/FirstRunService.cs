using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;

namespace TrueNasAdminMcp.Security;

public sealed class FirstRunSetupInput
{
    public string SetupCode { get; set; } = string.Empty;

    public string TrueNasUri { get; set; } = "wss://localhost/api/current";

    public string Username { get; set; } = string.Empty;

    public string ApiKey { get; set; } = string.Empty;

    public bool AllowInsecureCertificate { get; set; } = true;

    public bool ReadOnly { get; set; }
}

public interface IFirstRunService
{
    string? SetupCode { get; }

    bool IsSetupRequired();

    Task<CreatedApiKey> CompleteAsync(FirstRunSetupInput input, CancellationToken cancellationToken = default);
}

public sealed class FirstRunService : IFirstRunService
{
    private static readonly JsonSerializerOptions SettingsSerializerOptions = new() { WriteIndented = true };
    private readonly McpOptions _mcpOptions;
    private readonly TrueNasOptions _trueNasOptions;
    private readonly IApiKeyService _apiKeys;
    private readonly string _setupCodePath;

    public FirstRunService(IOptions<McpOptions> mcpOptions, IOptions<TrueNasOptions> trueNasOptions, IApiKeyService apiKeys)
    {
        _mcpOptions = mcpOptions.Value;
        _trueNasOptions = trueNasOptions.Value;
        _apiKeys = apiKeys;
        _setupCodePath = Path.Combine(_mcpOptions.DataDirectory, "setup.code");
        if (IsSetupRequired())
        {
            SetupCode = LoadOrCreateCode();
        }
    }

    public string? SetupCode { get; }

    public bool IsSetupRequired()
    {
        var hasAdministrator = Encoding.UTF8.GetByteCount(_mcpOptions.BearerToken) >= 32 ||
            _apiKeys.GetKeys().Any(key => key.Role == ApiKeyRoles.Administrator && key.RevokedUtc is null &&
                (!key.ExpiresUtc.HasValue || key.ExpiresUtc.Value > DateTimeOffset.UtcNow));
        var hasTrueNas = !string.IsNullOrWhiteSpace(_trueNasOptions.Username) && !string.IsNullOrWhiteSpace(_trueNasOptions.ApiKey);
        return !hasAdministrator || !hasTrueNas;
    }

    public async Task<CreatedApiKey> CompleteAsync(FirstRunSetupInput input, CancellationToken cancellationToken = default)
    {
        if (!IsSetupRequired() || SetupCode is null)
        {
            throw new InvalidOperationException("First-run setup is already complete. Sign in with an administrator key.");
        }

        var expected = Encoding.UTF8.GetBytes(SetupCode);
        var supplied = Encoding.UTF8.GetBytes(input.SetupCode.Trim());
        if (expected.Length != supplied.Length || !CryptographicOperations.FixedTimeEquals(expected, supplied))
        {
            throw new UnauthorizedAccessException("The one-time setup code is incorrect. Copy the current code from the app logs.");
        }

        var validatedOptions = new TrueNasOptions
        {
            Uri = input.TrueNasUri.Trim(),
            Username = input.Username.Trim(),
            ApiKey = input.ApiKey.Trim(),
            AllowInsecureCertificate = input.AllowInsecureCertificate,
            ReadOnly = input.ReadOnly
        };
        OptionsValidation.ValidateTrueNas(validatedOptions);

        Directory.CreateDirectory(_mcpOptions.DataDirectory);
        var settings = new FirstRunSettings
        {
            Uri = validatedOptions.Uri,
            Username = validatedOptions.Username,
            AllowInsecureCertificate = validatedOptions.AllowInsecureCertificate,
            ReadOnly = validatedOptions.ReadOnly
        };
        WriteProtectedText(FirstRunSettings.SettingsPath(_mcpOptions.DataDirectory), JsonSerializer.Serialize(settings, SettingsSerializerOptions));
        WriteProtectedText(FirstRunSettings.ApiKeyPath(_mcpOptions.DataDirectory), validatedOptions.ApiKey);

        _trueNasOptions.Uri = validatedOptions.Uri;
        _trueNasOptions.Username = validatedOptions.Username;
        _trueNasOptions.ApiKey = validatedOptions.ApiKey;
        _trueNasOptions.ApiKeyFile = string.Empty;
        _trueNasOptions.AllowInsecureCertificate = validatedOptions.AllowInsecureCertificate;
        _trueNasOptions.ReadOnly = validatedOptions.ReadOnly;

        var administrator = await _apiKeys.CreateAsync("Initial administrator", ApiKeyRoles.Administrator, null, cancellationToken).ConfigureAwait(false);
        if (File.Exists(_setupCodePath))
        {
            File.Delete(_setupCodePath);
        }

        return administrator;
    }

    private string LoadOrCreateCode()
    {
        if (File.Exists(_setupCodePath))
        {
            var existing = File.ReadAllText(_setupCodePath).Trim();
            if (existing.Length >= 32)
            {
                return existing;
            }
        }

        var code = "setup-" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        WriteProtectedText(_setupCodePath, code);
        return code;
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
