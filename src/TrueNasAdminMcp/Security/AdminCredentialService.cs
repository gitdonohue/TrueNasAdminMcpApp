using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;

namespace TrueNasAdminMcp.Security;

public sealed record LocalAdminSnapshot(string Username, bool ManagedByConfiguration, DateTimeOffset UpdatedUtc);

public sealed record ValidatedAdminCredential(string Id, string Username, string SessionStamp);

public interface IAdminCredentialService
{
    bool IsPasswordSignInEnabled { get; }

    bool IsManagedByConfiguration { get; }

    LocalAdminSnapshot? Current { get; }

    Task<ValidatedAdminCredential?> ValidateAsync(string username, string password, CancellationToken cancellationToken = default);

    bool ValidateSessionStamp(string? sessionStamp);

    string? GetSessionStamp();

    Task<LocalAdminSnapshot> SetAsync(string username, string password, CancellationToken cancellationToken = default);
}

public sealed class AdminCredentialService : IAdminCredentialService, IDisposable
{
    public const string LocalAdminKeyId = "local-admin";
    public const int MinimumPasswordLength = 8;
    public const int MaximumPasswordLength = 256;
    public const int MaximumUsernameLength = 64;

    private const int DefaultIterations = 600_000;
    private const int SaltSize = 16;
    private const int HashSize = 32;
    private const int SessionStampSize = 32;
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly byte[] DummySalt = RandomNumberGenerator.GetBytes(SaltSize);
    private static readonly byte[] DummyHash = RandomNumberGenerator.GetBytes(HashSize);

    private readonly string _dataDirectory;
    private readonly string _credentialsPath;
    private readonly ILogger<AdminCredentialService> _logger;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly object _gate = new();
    private CredentialState? _state;

    public AdminCredentialService(IOptions<McpOptions> options, ILogger<AdminCredentialService> logger)
    {
        _logger = logger;
        var mcpOptions = options.Value;
        _dataDirectory = mcpOptions.DataDirectory;
        _credentialsPath = Path.Combine(_dataDirectory, "admin-credentials.json");

        if (!string.IsNullOrWhiteSpace(mcpOptions.AdminUsername) && !string.IsNullOrEmpty(mcpOptions.AdminPassword))
        {
            var username = ValidateUsername(mcpOptions.AdminUsername);
            var salt = RandomNumberGenerator.GetBytes(SaltSize);
            var hash = DerivePassword(mcpOptions.AdminPassword, salt, DefaultIterations);
            _state = new CredentialState(
                username,
                hash,
                salt,
                DefaultIterations,
                Convert.ToBase64String(RandomNumberGenerator.GetBytes(SessionStampSize)),
                DateTimeOffset.UtcNow,
                managedByConfiguration: true);
            return;
        }

        LoadStoredCredential();
    }

    public bool IsPasswordSignInEnabled
    {
        get
        {
            lock (_gate)
            {
                return _state is not null;
            }
        }
    }

    public bool IsManagedByConfiguration
    {
        get
        {
            lock (_gate)
            {
                return _state?.ManagedByConfiguration == true;
            }
        }
    }

    public LocalAdminSnapshot? Current
    {
        get
        {
            lock (_gate)
            {
                return _state is null ? null : ToSnapshot(_state);
            }
        }
    }

    public Task<ValidatedAdminCredential?> ValidateAsync(string username, string password, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CredentialState? state;
        lock (_gate)
        {
            state = _state;
        }

        if (state is null)
        {
            return Task.FromResult<ValidatedAdminCredential?>(null);
        }

        var normalizedUsername = (username ?? string.Empty).Trim();
        var suppliedPassword = password ?? string.Empty;
        var usernameMatches = string.Equals(state.Username, normalizedUsername, StringComparison.OrdinalIgnoreCase);
        var salt = usernameMatches ? state.Salt : DummySalt;
        var iterations = usernameMatches ? state.Iterations : DefaultIterations;
        var expectedHash = usernameMatches ? state.PasswordHash : DummyHash;
        var suppliedHash = DerivePassword(suppliedPassword, salt, iterations);
        var passwordMatches = CryptographicOperations.FixedTimeEquals(suppliedHash, expectedHash);

        if (!usernameMatches || !passwordMatches)
        {
            return Task.FromResult<ValidatedAdminCredential?>(null);
        }

        return Task.FromResult<ValidatedAdminCredential?>(
            new ValidatedAdminCredential(LocalAdminKeyId, state.Username, state.SessionStamp));
    }

    public bool ValidateSessionStamp(string? sessionStamp)
    {
        if (string.IsNullOrEmpty(sessionStamp))
        {
            return false;
        }

        CredentialState? state;
        lock (_gate)
        {
            state = _state;
        }

        if (state is null)
        {
            return false;
        }

        var supplied = Encoding.UTF8.GetBytes(sessionStamp);
        var expected = Encoding.UTF8.GetBytes(state.SessionStamp);
        return supplied.Length == expected.Length && CryptographicOperations.FixedTimeEquals(supplied, expected);
    }

    public string? GetSessionStamp()
    {
        lock (_gate)
        {
            return _state?.SessionStamp;
        }
    }

    public async Task<LocalAdminSnapshot> SetAsync(string username, string password, CancellationToken cancellationToken = default)
    {
        var normalizedUsername = ValidateUsername(username);
        ValidatePassword(password);
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                if (_state?.ManagedByConfiguration == true)
                {
                    throw new InvalidOperationException(
                        "Local administrator credentials are managed by configuration (Mcp:AdminUsername and Mcp:AdminPassword).");
                }
            }

            var salt = RandomNumberGenerator.GetBytes(SaltSize);
            var hash = DerivePassword(password, salt, DefaultIterations);
            var state = new CredentialState(
                normalizedUsername,
                hash,
                salt,
                DefaultIterations,
                Convert.ToBase64String(RandomNumberGenerator.GetBytes(SessionStampSize)),
                DateTimeOffset.UtcNow,
                managedByConfiguration: false);
            WriteProtectedCredential(state);
            lock (_gate)
            {
                _state = state;
            }

            return ToSnapshot(state);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public static string ValidateUsername(string? username)
    {
        var normalized = (username ?? string.Empty).Trim();
        if (normalized.Length is < 1 or > MaximumUsernameLength)
        {
            throw new ArgumentException($"Usernames must contain between 1 and {MaximumUsernameLength} characters.", nameof(username));
        }

        if (normalized.Any(char.IsControl))
        {
            throw new ArgumentException("Usernames cannot contain control characters.", nameof(username));
        }

        return normalized;
    }

    public static void ValidatePassword(string? password)
    {
        if (string.IsNullOrWhiteSpace(password))
        {
            throw new ArgumentException("A password is required.", nameof(password));
        }

        if (password.Length < MinimumPasswordLength)
        {
            throw new ArgumentException($"Passwords must contain at least {MinimumPasswordLength} characters.", nameof(password));
        }

        if (password.Length > MaximumPasswordLength)
        {
            throw new ArgumentException($"Passwords cannot exceed {MaximumPasswordLength} characters.", nameof(password));
        }
    }

    public void Dispose()
    {
        _writeLock.Dispose();
        GC.SuppressFinalize(this);
    }

    private static byte[] DerivePassword(string password, byte[] salt, int iterations)
    {
        return Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, HashSize);
    }

    private static LocalAdminSnapshot ToSnapshot(CredentialState state)
    {
        return new LocalAdminSnapshot(state.Username, state.ManagedByConfiguration, state.UpdatedUtc);
    }

    private void LoadStoredCredential()
    {
        if (!File.Exists(_credentialsPath))
        {
            return;
        }

        try
        {
            var record = JsonSerializer.Deserialize<StoredCredential>(File.ReadAllText(_credentialsPath), SerializerOptions);
            if (record is null)
            {
                return;
            }

            var username = ValidateUsername(record.Username);
            var hash = Convert.FromBase64String(record.PasswordHash);
            var salt = Convert.FromBase64String(record.Salt);
            var sessionStamp = Convert.FromBase64String(record.SessionStamp);
            if (hash.Length != HashSize || salt.Length != SaltSize || sessionStamp.Length != SessionStampSize ||
                record.Iterations is < 100_000 or > 5_000_000)
            {
                _logger.LogWarning("Ignoring invalid local administrator credential file at {Path}.", _credentialsPath);
                return;
            }

            lock (_gate)
            {
                _state = new CredentialState(
                    username,
                    hash,
                    salt,
                    record.Iterations,
                    Convert.ToBase64String(sessionStamp),
                    record.UpdatedUtc,
                    managedByConfiguration: false);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or FormatException or ArgumentException)
        {
            _logger.LogWarning(exception, "Unable to load local administrator credentials from {Path}.", _credentialsPath);
        }
    }

    private void WriteProtectedCredential(CredentialState state)
    {
        Directory.CreateDirectory(_dataDirectory);
        var record = new StoredCredential
        {
            Username = state.Username,
            PasswordHash = Convert.ToBase64String(state.PasswordHash),
            Salt = Convert.ToBase64String(state.Salt),
            Iterations = state.Iterations,
            SessionStamp = state.SessionStamp,
            UpdatedUtc = state.UpdatedUtc
        };
        var temporaryPath = _credentialsPath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(record, SerializerOptions));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(temporaryPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        File.Move(temporaryPath, _credentialsPath, true);
    }

    private sealed class CredentialState
    {
        public CredentialState(
            string username,
            byte[] passwordHash,
            byte[] salt,
            int iterations,
            string sessionStamp,
            DateTimeOffset updatedUtc,
            bool managedByConfiguration)
        {
            Username = username;
            PasswordHash = passwordHash;
            Salt = salt;
            Iterations = iterations;
            SessionStamp = sessionStamp;
            UpdatedUtc = updatedUtc;
            ManagedByConfiguration = managedByConfiguration;
        }

        public string Username { get; }

        public byte[] PasswordHash { get; }

        public byte[] Salt { get; }

        public int Iterations { get; }

        public string SessionStamp { get; }

        public DateTimeOffset UpdatedUtc { get; }

        public bool ManagedByConfiguration { get; }
    }

    private sealed class StoredCredential
    {
        public string Username { get; set; } = string.Empty;

        public string PasswordHash { get; set; } = string.Empty;

        public string Salt { get; set; } = string.Empty;

        public int Iterations { get; set; }

        public string SessionStamp { get; set; } = string.Empty;

        public DateTimeOffset UpdatedUtc { get; set; }
    }
}
