using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TrueNasAdminMcp.Security;

namespace TrueNasAdminMcp.Pages.Admin;

public sealed class ActivityModel : PageModel
{
    private readonly IActivityLog _activity;

    public ActivityModel(IActivityLog activity)
    {
        _activity = activity;
    }

    public IReadOnlyList<ActivityEvent> Events { get; private set; } = Array.Empty<ActivityEvent>();

    [BindProperty(SupportsGet = true)]
    public string? Search { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Category { get; set; }

    [BindProperty(SupportsGet = true)]
    public bool AutoRefresh { get; set; }

    public int TodayCount { get; private set; }

    public int RejectedCount { get; private set; }

    public int ActiveClientCount { get; private set; }

    public void OnGet()
    {
        var events = _activity.GetRecent(1000);
        var today = DateTimeOffset.UtcNow.Date;
        TodayCount = events.Count(item => item.TimestampUtc >= today);
        RejectedCount = events.Count(item => item.TimestampUtc >= today && item.HttpStatus >= 400);
        ActiveClientCount = events.Where(item => item.TimestampUtc >= DateTimeOffset.UtcNow.AddHours(-24))
            .Select(item => item.ApiKeyId)
            .Where(id => id != "anonymous")
            .Distinct(StringComparer.Ordinal)
            .Count();

        IEnumerable<ActivityEvent> filtered = events;
        if (!string.IsNullOrWhiteSpace(Category) && Category != "All")
        {
            filtered = filtered.Where(item => item.Category.Equals(Category, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(Search))
        {
            filtered = filtered.Where(item =>
                item.ApiKeyName.Contains(Search, StringComparison.OrdinalIgnoreCase) ||
                item.McpMethod.Contains(Search, StringComparison.OrdinalIgnoreCase) ||
                item.ToolName.Contains(Search, StringComparison.OrdinalIgnoreCase) ||
                item.TargetMethod.Contains(Search, StringComparison.OrdinalIgnoreCase) ||
                item.RemoteAddress.Contains(Search, StringComparison.OrdinalIgnoreCase));
        }

        Events = filtered.Take(500).ToArray();
    }
}
