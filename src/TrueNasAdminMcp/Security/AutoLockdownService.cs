namespace TrueNasAdminMcp.Security;

/// <summary>
/// Persists and records the automatic MCP lockdown when the configured timer expires.
/// The request gate also enforces the deadline immediately, so this worker only needs to
/// finalize the transition and write the activity event.
/// </summary>
public sealed class AutoLockdownService : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);
    private readonly IMcpAccessPolicy _accessPolicy;
    private readonly IActivityLog _activity;
    private readonly ILogger<AutoLockdownService> _logger;
    private readonly TimeProvider _timeProvider;

    public AutoLockdownService(
        IMcpAccessPolicy accessPolicy,
        IActivityLog activity,
        ILogger<AutoLockdownService> logger,
        TimeProvider? timeProvider = null)
    {
        _accessPolicy = accessPolicy;
        _activity = activity;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval, _timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    if (await _accessPolicy.EnforceAutoLockdownAsync(stoppingToken).ConfigureAwait(false))
                    {
                        _logger.LogWarning("MCP auto-lockdown timer expired. MCP access is now locked down until lifted in the admin page.");
                        await _activity.RecordAsync(new ActivityEvent
                        {
                            TimestampUtc = _timeProvider.GetUtcNow(),
                            Category = "KeyManagement",
                            ApiKeyId = "system",
                            ApiKeyName = "Auto-lockdown",
                            RemoteAddress = "local",
                            McpMethod = "MCP auto-lockdown timer expired",
                            HttpStatus = StatusCodes.Status200OK,
                            Outcome = "Updated"
                        }, stoppingToken).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    _logger.LogWarning(exception, "Unable to evaluate the MCP auto-lockdown timer.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }
}
