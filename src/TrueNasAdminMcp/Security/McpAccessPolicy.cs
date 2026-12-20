using System.Text.Json;
using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;

namespace TrueNasAdminMcp.Security;

public sealed record McpAccessSnapshot(
    bool AllowHttpMcp,
    bool AllowAnonymousMcp,
    bool Lockdown = false,
    int? AutoLockdownMinutes = McpAccessPolicy.DefaultAutoLockdownMinutes,
    DateTimeOffset? AutoLockdownAtUtc = null);

public interface IMcpAccessPolicy
{
    bool AllowHttpMcp { get; }

    bool AllowAnonymousMcp { get; }

    bool Lockdown { get; }

    int? AutoLockdownMinutes { get; }

    DateTimeOffset? AutoLockdownAtUtc { get; }

    Task<McpAccessSnapshot> SetHttpAsync(bool enabled, CancellationToken cancellationToken = default);

    Task<McpAccessSnapshot> SetAnonymousAsync(bool enabled, CancellationToken cancellationToken = default);

    Task<McpAccessSnapshot> SetLockdownAsync(bool enabled, CancellationToken cancellationToken = default);

    Task<McpAccessSnapshot> SetAutoLockdownAsync(int? minutes, CancellationToken cancellationToken = default);

    Task<McpAccessSnapshot> ExtendAutoLockdownAsync(int minutes, CancellationToken cancellationToken = default);

    Task<bool> EnforceAutoLockdownAsync(CancellationToken cancellationToken = default);
}

public sealed class McpAccessPolicy : IMcpAccessPolicy, IDisposable
{
    public const int DefaultAutoLockdownMinutes = 60;
    public const int MinAutoLockdownMinutes = 1;
    public const int MaxAutoLockdownMinutes = 525_600;
    private const string AutoLockdownTriggeredMessage =
        "MCP auto-lockdown triggered after the configured timer expired. All MCP calls will be rejected until the lockdown is lifted in the admin page.";

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _path;
    private readonly ILogger<McpAccessPolicy> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly object _sync = new();
    private bool _allowHttpMcp;
    private bool _allowAnonymousMcp;
    private bool _lockdown;
    private int? _autoLockdownMinutes = DefaultAutoLockdownMinutes;
    private DateTimeOffset? _autoLockdownAtUtc;

    public McpAccessPolicy(IOptions<McpOptions> options, ILogger<McpAccessPolicy> logger, TimeProvider? timeProvider = null)
    {
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        var dataDirectory = options.Value.DataDirectory;
        Directory.CreateDirectory(dataDirectory);
        _path = Path.Combine(dataDirectory, "mcp-access.json");
        Load();
    }

    public bool AllowHttpMcp => _allowHttpMcp;

    public bool AllowAnonymousMcp => _allowAnonymousMcp;

    public bool Lockdown
    {
        get
        {
            lock (_sync)
            {
                return _lockdown || IsAutoLockdownDueLocked();
            }
        }
    }

    public int? AutoLockdownMinutes
    {
        get
        {
            lock (_sync)
            {
                return _autoLockdownMinutes;
            }
        }
    }

    public DateTimeOffset? AutoLockdownAtUtc
    {
        get
        {
            lock (_sync)
            {
                return _lockdown || IsAutoLockdownDueLocked() ? null : _autoLockdownAtUtc;
            }
        }
    }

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
        return UpdateAsync(() =>
        {
            _lockdown = enabled;
            _autoLockdownAtUtc = ComputeAutoLockdownDeadlineLocked();
        }, cancellationToken);
    }

    public Task<McpAccessSnapshot> SetAutoLockdownAsync(int? minutes, CancellationToken cancellationToken = default)
    {
        if (minutes is < MinAutoLockdownMinutes or > MaxAutoLockdownMinutes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(minutes),
                minutes,
                $"Auto-lockdown timer must be between {MinAutoLockdownMinutes} and {MaxAutoLockdownMinutes} minutes, or null to stay on indefinitely.");
        }

        return UpdateAsync(() =>
        {
            _autoLockdownMinutes = minutes;
            _autoLockdownAtUtc = ComputeAutoLockdownDeadlineLocked();
        }, cancellationToken);
    }

    public async Task<McpAccessSnapshot> ExtendAutoLockdownAsync(int minutes, CancellationToken cancellationToken = default)
    {
        if (minutes is < MinAutoLockdownMinutes or > MaxAutoLockdownMinutes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(minutes),
                minutes,
                $"Time to add to the auto-lockdown timer must be between {MinAutoLockdownMinutes} and {MaxAutoLockdownMinutes} minutes.");
        }

        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_sync)
            {
                if (IsAutoLockdownDueLocked())
                {
                    _lockdown = true;
                    _autoLockdownAtUtc = null;
                    SaveLocked();
                    _logger.LogWarning(AutoLockdownTriggeredMessage);
                    throw new InvalidOperationException("MCP lockdown is now active because the auto-lockdown timer expired. Lift lockdown before adding time.");
                }

                if (_lockdown || _autoLockdownAtUtc is null)
                {
                    throw new InvalidOperationException("The auto-lockdown timer is paused or disabled. Lift lockdown or choose a timer duration before adding time.");
                }

                var extendedDeadline = _autoLockdownAtUtc.Value.AddMinutes(minutes);
                var maximumDeadline = _timeProvider.GetUtcNow().AddMinutes(MaxAutoLockdownMinutes);
                if (extendedDeadline > maximumDeadline)
                {
                    throw new InvalidOperationException($"The auto-lockdown timer cannot be extended beyond {FormatDuration(MaxAutoLockdownMinutes)} from now.");
                }

                _autoLockdownAtUtc = extendedDeadline;
                SaveLocked();
                return CreateSnapshotLocked();
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> EnforceAutoLockdownAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_sync)
            {
                if (!IsAutoLockdownDueLocked())
                {
                    return false;
                }

                _lockdown = true;
                _autoLockdownAtUtc = null;
                SaveLocked();
                _logger.LogWarning(AutoLockdownTriggeredMessage);
                return true;
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    public static string FormatDuration(int minutes)
    {
        if (minutes > 0 && minutes % 1440 == 0)
        {
            return Pluralize(minutes / 1440, "day");
        }

        if (minutes > 0 && minutes % 60 == 0)
        {
            return Pluralize(minutes / 60, "hour");
        }

        var hours = minutes / 60;
        var remainingMinutes = minutes % 60;
        if (hours > 0 && remainingMinutes > 0)
        {
            return $"{Pluralize(hours, "hour")} {Pluralize(remainingMinutes, "minute")}";
        }

        if (hours > 0)
        {
            return Pluralize(hours, "hour");
        }

        return Pluralize(minutes, "minute");
    }

    public static string FormatRemaining(TimeSpan remaining)
    {
        if (remaining <= TimeSpan.Zero)
        {
            return "due now";
        }

        var totalSeconds = (long)Math.Ceiling(remaining.TotalSeconds);
        var days = totalSeconds / 86_400;
        var hours = totalSeconds % 86_400 / 3_600;
        var minutes = totalSeconds % 3_600 / 60;
        var seconds = totalSeconds % 60;
        if (days > 0)
        {
            return hours > 0 ? $"{days}d {hours}h" : $"{days}d";
        }

        if (hours > 0)
        {
            return minutes > 0 ? $"{hours}h {minutes}m" : $"{hours}h";
        }

        if (minutes > 0)
        {
            return $"{minutes}m {seconds}s";
        }

        return $"{seconds}s";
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
            lock (_sync)
            {
                if (IsAutoLockdownDueLocked())
                {
                    _lockdown = true;
                    _autoLockdownAtUtc = null;
                    _logger.LogWarning(AutoLockdownTriggeredMessage);
                }

                update();
                SaveLocked();
                return CreateSnapshotLocked();
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    private bool IsAutoLockdownDueLocked()
    {
        return !_lockdown && _autoLockdownAtUtc is { } deadline && _timeProvider.GetUtcNow() >= deadline;
    }

    private DateTimeOffset? ComputeAutoLockdownDeadlineLocked()
    {
        if (_lockdown || _autoLockdownMinutes is null)
        {
            return null;
        }

        return _timeProvider.GetUtcNow().AddMinutes(_autoLockdownMinutes.Value);
    }

    private McpAccessSnapshot CreateSnapshotLocked()
    {
        return new McpAccessSnapshot(
            _allowHttpMcp,
            _allowAnonymousMcp,
            _lockdown,
            _autoLockdownMinutes,
            _lockdown ? null : _autoLockdownAtUtc);
    }

    private void Load()
    {
        var loaded = false;
        var fileExists = File.Exists(_path);
        if (fileExists)
        {
            try
            {
                var settings = JsonSerializer.Deserialize<PersistedAccessSettings>(File.ReadAllText(_path), SerializerOptions);
                if (settings is not null)
                {
                    _allowHttpMcp = settings.AllowHttpMcp;
                    _allowAnonymousMcp = settings.AllowAnonymousMcp;
                    _lockdown = settings.Lockdown;
                    _autoLockdownMinutes = settings.AutoLockdownMinutes is null
                        ? null
                        : settings.AutoLockdownMinutes is >= MinAutoLockdownMinutes and <= MaxAutoLockdownMinutes
                            ? settings.AutoLockdownMinutes
                            : DefaultAutoLockdownMinutes;
                    _autoLockdownAtUtc = settings.AutoLockdownAtUtc;
                    loaded = true;
                }
            }
            catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(exception, "Unable to load persisted MCP access settings. Safe defaults remain in effect.");
            }
        }

        lock (_sync)
        {
            var now = _timeProvider.GetUtcNow();
            var shouldSave = !fileExists;
            if (_lockdown)
            {
                _autoLockdownAtUtc = null;
            }
            else if (_autoLockdownMinutes is null)
            {
                _autoLockdownAtUtc = null;
            }
            else if (_autoLockdownAtUtc is null)
            {
                _autoLockdownAtUtc = now.AddMinutes(_autoLockdownMinutes.Value);
                shouldSave = loaded;
            }
            else if (_autoLockdownAtUtc <= now)
            {
                _lockdown = true;
                _autoLockdownAtUtc = null;
                shouldSave = true;
                _logger.LogWarning("MCP auto-lockdown is active because the saved timer expired while the service was offline.");
            }

            if (shouldSave)
            {
                try
                {
                    SaveLocked();
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning(exception, "Unable to persist MCP access settings.");
                }
            }
        }
    }

    private void SaveLocked()
    {
        var temporaryPath = _path + ".tmp";
        var settings = new PersistedAccessSettings
        {
            AllowHttpMcp = _allowHttpMcp,
            AllowAnonymousMcp = _allowAnonymousMcp,
            Lockdown = _lockdown,
            AutoLockdownMinutes = _autoLockdownMinutes,
            AutoLockdownAtUtc = _autoLockdownAtUtc
        };
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(settings, SerializerOptions));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(temporaryPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        File.Move(temporaryPath, _path, true);
    }

    private static string Pluralize(int count, string singular)
    {
        return count == 1 ? $"1 {singular}" : $"{count} {singular}s";
    }

    private sealed class PersistedAccessSettings
    {
        public bool AllowHttpMcp { get; set; }

        public bool AllowAnonymousMcp { get; set; }

        public bool Lockdown { get; set; }

        public int? AutoLockdownMinutes { get; set; } = DefaultAutoLockdownMinutes;

        public DateTimeOffset? AutoLockdownAtUtc { get; set; }
    }
}
