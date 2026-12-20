using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;
using TrueNasAdminMcp.TrueNas;

namespace TrueNasAdminMcp.Security;

public sealed class FirstRunSetupInput
{
    public string SetupCode { get; set; } = string.Empty;

    public string TrueNasUri { get; set; } = "wss://localhost/api/current";

    public string Username { get; set; } = string.Empty;

    public string ApiKey { get; set; } = string.Empty;

    public string? AdminUsername { get; set; }

    public string? AdminPassword { get; set; }

    public int? AutoLockdownMinutes { get; set; } = McpAccessPolicy.DefaultAutoLockdownMinutes;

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
    private readonly McpOptions _mcpOptions;
    private readonly TrueNasOptionsProvider _trueNasOptions;
    private readonly IApiKeyService _apiKeys;
    private readonly IAdminCredentialService? _adminCredentials;
    private readonly IMcpAccessPolicy? _accessPolicy;
    private readonly string _setupCodePath;

    public FirstRunService(
        IOptions<McpOptions> mcpOptions,
        TrueNasOptionsProvider trueNasOptions,
        IApiKeyService apiKeys,
        IAdminCredentialService? adminCredentials = null,
        IMcpAccessPolicy? accessPolicy = null)
    {
        _mcpOptions = mcpOptions.Value;
        _trueNasOptions = trueNasOptions;
        _apiKeys = apiKeys;
        _adminCredentials = adminCredentials;
        _accessPolicy = accessPolicy;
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
            _adminCredentials?.IsPasswordSignInEnabled == true ||
            _apiKeys.GetKeys().Any(key => key.Role == ApiKeyRoles.Administrator && key.RevokedUtc is null &&
                (!key.ExpiresUtc.HasValue || key.ExpiresUtc.Value > DateTimeOffset.UtcNow));
        var trueNasOptions = _trueNasOptions.Current;
        var hasTrueNas = !string.IsNullOrWhiteSpace(trueNasOptions.Username) && !string.IsNullOrWhiteSpace(trueNasOptions.ApiKey);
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

        var adminUsername = input.AdminUsername?.Trim() ?? string.Empty;
        var adminPassword = input.AdminPassword ?? string.Empty;
        var configureLocalAdmin = adminUsername.Length > 0 || adminPassword.Length > 0;
        if (input.AutoLockdownMinutes is < McpAccessPolicy.MinAutoLockdownMinutes or > McpAccessPolicy.MaxAutoLockdownMinutes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(input),
                "Auto-lockdown timer must be between 1 minute and 1 year, or Indefinitely.");
        }

        if (configureLocalAdmin)
        {
            if (_adminCredentials is null)
            {
                throw new InvalidOperationException("Local administrator password sign-in is unavailable.");
            }

            if (_adminCredentials.IsManagedByConfiguration)
            {
                throw new InvalidOperationException(
                    "Local administrator credentials are managed by configuration. Leave the local administrator fields empty during setup.");
            }

            AdminCredentialService.ValidateUsername(adminUsername);
            AdminCredentialService.ValidatePassword(adminPassword);
        }

        var validatedOptions = _trueNasOptions.Current.Clone();
        validatedOptions.Uri = input.TrueNasUri.Trim();
        validatedOptions.Username = input.Username.Trim();
        validatedOptions.ApiKey = input.ApiKey.Trim();
        validatedOptions.ApiKeyFile = string.Empty;
        validatedOptions.AllowInsecureCertificate = input.AllowInsecureCertificate;
        validatedOptions.ReadOnly = input.ReadOnly;
        OptionsValidation.ValidateTrueNas(validatedOptions);

        if (configureLocalAdmin)
        {
            await _adminCredentials!.SetAsync(adminUsername, adminPassword, cancellationToken).ConfigureAwait(false);
        }

        FirstRunSettings.Save(
            _mcpOptions.DataDirectory,
            new FirstRunSettings
            {
                Uri = validatedOptions.Uri,
                Username = validatedOptions.Username,
                AllowInsecureCertificate = validatedOptions.AllowInsecureCertificate,
                ReadOnly = validatedOptions.ReadOnly
            },
            validatedOptions.ApiKey);
        _trueNasOptions.Update(validatedOptions);
        if (_accessPolicy is not null)
        {
            await _accessPolicy.SetAutoLockdownAsync(input.AutoLockdownMinutes, cancellationToken).ConfigureAwait(false);
        }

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
