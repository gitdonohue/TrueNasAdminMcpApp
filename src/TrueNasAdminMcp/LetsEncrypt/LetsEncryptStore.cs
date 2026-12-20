using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace TrueNasAdminMcp.LetsEncrypt;

public sealed class LetsEncryptSettings
{
    public string RequestedDomain { get; set; } = string.Empty;

    public string Email { get; set; } = string.Empty;

    public string? ActiveDomain { get; set; }

    public string? LastError { get; set; }

    public DateTimeOffset? LastAttemptUtc { get; set; }

    public DateTimeOffset? LastSuccessUtc { get; set; }
}

public sealed class LetsEncryptStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly object _gate = new();
    private LetsEncryptSettings _settings;

    public LetsEncryptStore(string dataDirectory)
    {
        DirectoryPath = Path.Combine(dataDirectory, "acme");
        Directory.CreateDirectory(DirectoryPath);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(DirectoryPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        SettingsPath = Path.Combine(DirectoryPath, "settings.json");
        AccountKeyPath = Path.Combine(DirectoryPath, "account-key.pem");
        CertificatePath = Path.Combine(DirectoryPath, "certificate.pfx");
        _settings = LoadSettings();
    }

    public string DirectoryPath { get; }

    public string SettingsPath { get; }

    public string AccountKeyPath { get; }

    public string CertificatePath { get; }

    public LetsEncryptSettings GetSettings()
    {
        lock (_gate)
        {
            return Copy(_settings);
        }
    }

    public void SaveSettings(LetsEncryptSettings settings)
    {
        lock (_gate)
        {
            _settings = Copy(settings);
            WriteProtectedText(SettingsPath, JsonSerializer.Serialize(_settings, SerializerOptions));
        }
    }

    public string? ReadAccountKeyPem()
    {
        lock (_gate)
        {
            return File.Exists(AccountKeyPath) ? File.ReadAllText(AccountKeyPath) : null;
        }
    }

    public void SaveAccountKeyPem(string pem)
    {
        lock (_gate)
        {
            WriteProtectedText(AccountKeyPath, pem);
        }
    }

    public byte[]? ReadCertificatePfx()
    {
        lock (_gate)
        {
            return File.Exists(CertificatePath) ? File.ReadAllBytes(CertificatePath) : null;
        }
    }

    public void SaveCertificatePfx(byte[] pfx)
    {
        lock (_gate)
        {
            var temporaryPath = CertificatePath + ".tmp";
            File.WriteAllBytes(temporaryPath, pfx);
            RestrictFile(temporaryPath);
            File.Move(temporaryPath, CertificatePath, true);
        }
    }

    private LetsEncryptSettings LoadSettings()
    {
        if (!File.Exists(SettingsPath))
        {
            return new LetsEncryptSettings();
        }

        try
        {
            return JsonSerializer.Deserialize<LetsEncryptSettings>(File.ReadAllText(SettingsPath), SerializerOptions) ?? new LetsEncryptSettings();
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            return new LetsEncryptSettings();
        }
    }

    private static void WriteProtectedText(string path, string content)
    {
        var temporaryPath = path + ".tmp";
        File.WriteAllText(temporaryPath, content);
        RestrictFile(temporaryPath);
        File.Move(temporaryPath, path, true);
    }

    private static void RestrictFile(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    private static LetsEncryptSettings Copy(LetsEncryptSettings settings)
    {
        return new LetsEncryptSettings
        {
            RequestedDomain = settings.RequestedDomain,
            Email = settings.Email,
            ActiveDomain = settings.ActiveDomain,
            LastError = settings.LastError,
            LastAttemptUtc = settings.LastAttemptUtc,
            LastSuccessUtc = settings.LastSuccessUtc
        };
    }
}

public sealed record ActiveCertificateInfo(string Domain, DateTimeOffset NotBeforeUtc, DateTimeOffset NotAfterUtc, string Thumbprint);

public interface ILetsEncryptCertificateRegistry
{
    ActiveCertificateInfo? GetActiveCertificateInfo();
}

public sealed class LetsEncryptCertificateRegistry : ILetsEncryptCertificateRegistry, IDisposable
{
    private readonly LetsEncryptStore _store;
    private readonly X509Certificate2? _defaultCertificate;
    private readonly object _gate = new();
    private readonly List<X509Certificate2> _retired = new();
    private X509Certificate2? _issuedCertificate;
    private string? _issuedDomain;

    public LetsEncryptCertificateRegistry(IConfiguration configuration, LetsEncryptStore store)
    {
        _store = store;
        var defaultPath = configuration["Kestrel:Certificates:Default:Path"];
        if (!string.IsNullOrWhiteSpace(defaultPath) && File.Exists(defaultPath))
        {
            var password = configuration["Kestrel:Certificates:Default:Password"] ?? string.Empty;
            _defaultCertificate = X509CertificateLoader.LoadPkcs12FromFile(defaultPath, password);
        }

        ReloadFromStore();
    }

    public X509Certificate2? SelectCertificate(string? serverName)
    {
        lock (_gate)
        {
            if (_issuedCertificate is not null &&
                _issuedDomain is not null &&
                IsUsable(_issuedCertificate) &&
                HostMatches(serverName, _issuedDomain))
            {
                return _issuedCertificate;
            }

            return _defaultCertificate;
        }
    }

    public ActiveCertificateInfo? GetActiveCertificateInfo()
    {
        lock (_gate)
        {
            if (_issuedCertificate is null || _issuedDomain is null || !IsUsable(_issuedCertificate))
            {
                return null;
            }

            return new ActiveCertificateInfo(
                _issuedDomain,
                new DateTimeOffset(_issuedCertificate.NotBefore.ToUniversalTime(), TimeSpan.Zero),
                new DateTimeOffset(_issuedCertificate.NotAfter.ToUniversalTime(), TimeSpan.Zero),
                _issuedCertificate.Thumbprint);
        }
    }

    public void ReloadFromStore()
    {
        var settings = _store.GetSettings();
        var pfx = _store.ReadCertificatePfx();
        if (string.IsNullOrWhiteSpace(settings.ActiveDomain) || pfx is null)
        {
            return;
        }

        try
        {
            var certificate = X509CertificateLoader.LoadPkcs12(pfx, string.Empty);
            if (UpdateIssuedCertificate(settings.ActiveDomain, certificate))
            {
                return;
            }

            certificate.Dispose();
        }
        catch (Exception exception) when (exception is CryptographicException or IOException)
        {
            // Leave the default certificate active and let the UI surface the missing/invalid certificate.
        }
    }

    public bool UpdateIssuedCertificate(string domain, X509Certificate2 certificate)
    {
        if (!certificate.HasPrivateKey || !CertificateCoversDomain(certificate, domain))
        {
            return false;
        }

        var normalizedDomain = domain.Trim().TrimEnd('.').ToLowerInvariant();
        lock (_gate)
        {
            if (_issuedCertificate is not null)
            {
                _retired.Add(_issuedCertificate);
            }

            _issuedCertificate = certificate;
            _issuedDomain = normalizedDomain;
        }

        return true;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _issuedCertificate?.Dispose();
            _defaultCertificate?.Dispose();
            foreach (var certificate in _retired)
            {
                certificate.Dispose();
            }

            _retired.Clear();
        }
    }

    private static bool HostMatches(string? serverName, string domain)
    {
        if (string.IsNullOrWhiteSpace(serverName))
        {
            return false;
        }

        return serverName.Trim().TrimEnd('.').Equals(domain.TrimEnd('.'), StringComparison.OrdinalIgnoreCase);
    }

    private static bool CertificateCoversDomain(X509Certificate2 certificate, string domain)
    {
        try
        {
            return certificate.MatchesHostname(domain.Trim().TrimEnd('.').ToLowerInvariant(), allowWildcards: false, allowCommonName: false);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static bool IsUsable(X509Certificate2 certificate)
    {
        var now = DateTimeOffset.UtcNow;
        return certificate.NotBefore.ToUniversalTime() <= now.UtcDateTime && certificate.NotAfter.ToUniversalTime() > now.UtcDateTime;
    }
}
