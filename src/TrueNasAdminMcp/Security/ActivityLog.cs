using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;

namespace TrueNasAdminMcp.Security;

public sealed class ActivityLog : IActivityLog, IDisposable
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);
    private readonly string _activityPath;
    private readonly int _retention;
    private readonly ConcurrentQueue<ActivityEvent> _events = new();
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly ILogger<ActivityLog> _logger;
    private int _writesSinceCompaction;

    public ActivityLog(IOptions<McpOptions> options, ILogger<ActivityLog> logger)
    {
        _logger = logger;
        _retention = options.Value.ActivityRetention;
        Directory.CreateDirectory(options.Value.DataDirectory);
        _activityPath = Path.Combine(options.Value.DataDirectory, "activity.jsonl");
        Load();
    }

    public IReadOnlyList<ActivityEvent> GetRecent(int limit = 500)
    {
        return _events.ToArray().Reverse().Take(limit).ToArray();
    }

    public async Task RecordAsync(ActivityEvent activityEvent, CancellationToken cancellationToken = default)
    {
        try
        {
            await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (activityEvent.TimestampUtc == default)
                {
                    activityEvent.TimestampUtc = DateTimeOffset.UtcNow;
                }

                _events.Enqueue(activityEvent);
                while (_events.Count > _retention)
                {
                    _events.TryDequeue(out _);
                }

                await File.AppendAllTextAsync(
                    _activityPath,
                    JsonSerializer.Serialize(activityEvent, SerializerOptions) + Environment.NewLine,
                    Encoding.UTF8,
                    cancellationToken).ConfigureAwait(false);

                _writesSinceCompaction++;
                if (_writesSinceCompaction >= 500)
                {
                    await CompactAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                _lock.Release();
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            _logger.LogWarning(exception, "Unable to persist an activity event. Activity monitoring will continue in memory.");
        }
    }

    public void Dispose()
    {
        _lock.Dispose();
        GC.SuppressFinalize(this);
    }

    private void Load()
    {
        if (!File.Exists(_activityPath))
        {
            return;
        }

        foreach (var line in File.ReadLines(_activityPath))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                var activityEvent = JsonSerializer.Deserialize<ActivityEvent>(line, SerializerOptions);
                if (activityEvent is not null)
                {
                    _events.Enqueue(activityEvent);
                }
            }
            catch (JsonException)
            {
                _logger.LogWarning("Ignoring a malformed activity history entry.");
            }
        }

        while (_events.Count > _retention)
        {
            _events.TryDequeue(out _);
        }
    }

    private async Task CompactAsync(CancellationToken cancellationToken)
    {
        var temporaryPath = _activityPath + ".tmp";
        var content = string.Join(Environment.NewLine, _events.Select(item => JsonSerializer.Serialize(item, SerializerOptions))) + Environment.NewLine;
        await File.WriteAllTextAsync(temporaryPath, content, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
        File.Move(temporaryPath, _activityPath, true);
        _writesSinceCompaction = 0;
    }
}
