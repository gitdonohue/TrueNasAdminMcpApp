using System.Text.Json;
using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;

namespace TrueNasAdminMcp.Security;

public sealed record McpAccessSnapshot(bool AllowHttpMcp, bool AllowAnonymousMcp, bool Lockdown = false);

public interface IMcpAccessPolicy
{
    bool AllowHttpMcp { get; }

    bool AllowAnonymousMcp { get; }

    bool Lockdown { get; }

    Task<McpAccessSnapshot> SetHttpAsync(bool enabled, CancellationToken cancellationToken = default);

    Task<McpAccessSnapshot> SetAnonymousAsync(bool enabled, CancellationToken cancellationToken = default);

    Task<McpAccessSnapshot> SetLockdownAsync(bool enabled, CancellationToken cancellationToken = default);
}

public sealed class McpAccessPolicy : IMcpAccessPolicy, IDisposable
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _path;
    private readonly ILogger<McpAccessPolicy> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private volatile bool _allowHttpMcp;
    private volatile bool _allowAnonymousMcp;
    private volatile bool _lockdown;

    public McpAccessPolicy(IOptions<McpOptions> options, ILogger<McpAccessPolicy> logger)
    {
        _logger = logger;
        var dataDirectory = options.Value.DataDirectory;
        Directory.CreateDirectory(dataDirectory);
        _path = Path.Combine(dataDirectory, "mcp-access.json");
        Load();
    }

    public bool AllowHttpMcp => _allowHttpMcp;

    public bool AllowAnonymousMcp => _allowAnonymousMcp;

    public bool Lockdown => _lockdown;

    public Task<McpAccessSnapshot> SetHttpAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        return UpdateAsync(() => _allowHttpMcp = enabled, cancellationToken);
    }

    public Task<McpAccessSnapshot> SetAnonymousAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        return UpdateAsync(() => _allowAnonymousMcp = enabled, cancellationToken);
    }

    public Task<McpAccessSnapshot> SetLockdownAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        return UpdateAsync(() => _lockdown = enabled, cancellationToken);
    }

    public void Dispose()
    {
        _lock.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task<McpAccessSnapshot> UpdateAsync(Action update, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            update();
            Save();
            return new McpAccessSnapshot(_allowHttpMcp, _allowAnonymousMcp, _lockdown);
        }
        finally
        {
            _lock.Release();
        }
    }

    private void Load()
    {
        if (!File.Exists(_path))
        {
            return;
        }

        try
        {
            var settings = JsonSerializer.Deserialize<McpAccessSnapshot>(File.ReadAllText(_path), SerializerOptions);
            if (settings is not null)
            {
                _allowHttpMcp = settings.AllowHttpMcp;
                _allowAnonymousMcp = settings.AllowAnonymousMcp;
                _lockdown = settings.Lockdown;
            }
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(exception, "Unable to load persisted MCP access settings. Safe defaults remain in effect.");
        }
    }

    private void Save()
    {
        var temporaryPath = _path + ".tmp";
        var settings = new McpAccessSnapshot(_allowHttpMcp, _allowAnonymousMcp, _lockdown);
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(settings, SerializerOptions));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(temporaryPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        File.Move(temporaryPath, _path, true);
    }
}
