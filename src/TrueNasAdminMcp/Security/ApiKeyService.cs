using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;

namespace TrueNasAdminMcp.Security;

public sealed class ApiKeyService : IApiKeyService, IDisposable
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _keysPath;
    private readonly McpOptions _options;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly List<ApiKeyRecord> _keys = new();
    private readonly Dictionary<Guid, DateTimeOffset> _lastUsagePersistence = new();

    public ApiKeyService(IOptions<McpOptions> options)
    {
        _options = options.Value;
        Directory.CreateDirectory(_options.DataDirectory);
        _keysPath = Path.Combine(_options.DataDirectory, "keys.json");
        Load();
    }

    public IReadOnlyList<ApiKeyRecord> GetKeys()
    {
        _lock.Wait();
        try
        {
            return _keys.Select(Copy).OrderByDescending(key => key.CreatedUtc).ToArray();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<ValidatedApiKey?> ValidateAsync(string token, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        var suppliedBytes = Encoding.UTF8.GetBytes(token);
        var bootstrapBytes = Encoding.UTF8.GetBytes(_options.BearerToken);
        if (bootstrapBytes.Length > 0 && suppliedBytes.Length == bootstrapBytes.Length && CryptographicOperations.FixedTimeEquals(suppliedBytes, bootstrapBytes))
        {
            return new ValidatedApiKey("bootstrap", "Bootstrap administrator", ApiKeyRoles.Administrator);
        }

        var suppliedHash = SHA256.HashData(suppliedBytes);
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var key in _keys)
            {
                if (key.RevokedUtc.HasValue || (key.ExpiresUtc.HasValue && key.ExpiresUtc.Value <= now))
                {
                    continue;
                }

                var expectedHash = Convert.FromBase64String(key.TokenHash);
                if (!CryptographicOperations.FixedTimeEquals(suppliedHash, expectedHash))
                {
                    continue;
                }

                key.LastUsedUtc = now;
                var shouldPersist = !_lastUsagePersistence.TryGetValue(key.Id, out var lastPersisted) ||
                    now - lastPersisted >= TimeSpan.FromMinutes(5);
                if (shouldPersist)
                {
                    _lastUsagePersistence[key.Id] = now;
                    Save();
                }

                return new ValidatedApiKey(key.Id.ToString("N"), key.Name, key.Role);
            }

            return null;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<CreatedApiKey> CreateAsync(string name, string role, int? expiresInDays, CancellationToken cancellationToken = default)
    {
        name = name.Trim();
        if (name.Length is < 1 or > 80)
        {
            throw new ArgumentException("Key names must contain between 1 and 80 characters.", nameof(name));
        }

        if (!ApiKeyRoles.IsValid(role))
        {
            throw new ArgumentException("The key role is invalid.", nameof(role));
        }

        if (expiresInDays is < 1 or > 3650)
        {
            throw new ArgumentOutOfRangeException(nameof(expiresInDays), "Expiration must be between 1 and 3650 days, or empty for no expiration.");
        }

        var token = "tmcp_" + Base64Url(RandomNumberGenerator.GetBytes(48));
        var now = DateTimeOffset.UtcNow;
        var key = new ApiKeyRecord
        {
            Id = Guid.NewGuid(),
            Name = name,
            Prefix = token[..13],
            TokenHash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(token))),
            Role = role,
            CreatedUtc = now,
            ExpiresUtc = expiresInDays.HasValue ? now.AddDays(expiresInDays.Value) : null
        };

        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_keys.Any(existing => existing.RevokedUtc is null && existing.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("An active key with this name already exists.");
            }

            _keys.Add(key);
            Save();
            return new CreatedApiKey(Copy(key), token);
        }
        catch
        {
            _keys.Remove(key);
            throw;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> RevokeAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var key = _keys.FirstOrDefault(candidate => candidate.Id == id);
            if (key is null || key.RevokedUtc.HasValue)
            {
                return false;
            }

            key.RevokedUtc = DateTimeOffset.UtcNow;
            Save();
            return true;
        }
        finally
        {
            _lock.Release();
        }
    }

    public void Dispose()
    {
        _lock.Dispose();
        GC.SuppressFinalize(this);
    }

    private static string Base64Url(byte[] value)
    {
        return Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private void Load()
    {
        if (!File.Exists(_keysPath))
        {
            return;
        }

        var keys = JsonSerializer.Deserialize<List<ApiKeyRecord>>(File.ReadAllText(_keysPath), SerializerOptions);
        if (keys is not null)
        {
            _keys.AddRange(keys);
        }
    }

    private void Save()
    {
        var temporaryPath = _keysPath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(_keys, SerializerOptions));
        File.Move(temporaryPath, _keysPath, true);
    }

    private static ApiKeyRecord Copy(ApiKeyRecord key)
    {
        return new ApiKeyRecord
        {
            Id = key.Id,
            Name = key.Name,
            Prefix = key.Prefix,
            TokenHash = key.TokenHash,
            Role = key.Role,
            CreatedUtc = key.CreatedUtc,
            ExpiresUtc = key.ExpiresUtc,
            LastUsedUtc = key.LastUsedUtc,
            RevokedUtc = key.RevokedUtc
        };
    }
}
