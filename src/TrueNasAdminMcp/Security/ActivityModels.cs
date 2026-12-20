namespace TrueNasAdminMcp.Security;

public sealed class ActivityEvent
{
    public DateTimeOffset TimestampUtc { get; set; }

    public string Category { get; set; } = "MCP";

    public string ApiKeyId { get; set; } = "anonymous";

    public string ApiKeyName { get; set; } = "Anonymous";

    public string RemoteAddress { get; set; } = "unknown";

    public string McpMethod { get; set; } = string.Empty;

    public string ToolName { get; set; } = string.Empty;

    public string TargetMethod { get; set; } = string.Empty;

    public int HttpStatus { get; set; }

    public long DurationMs { get; set; }

    public string Outcome { get; set; } = string.Empty;
}

public interface IActivityLog
{
    IReadOnlyList<ActivityEvent> GetRecent(int limit = 500);

    Task RecordAsync(ActivityEvent activityEvent, CancellationToken cancellationToken = default);
}
