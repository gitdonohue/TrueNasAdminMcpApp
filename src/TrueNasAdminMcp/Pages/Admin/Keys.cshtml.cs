using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;
using TrueNasAdminMcp.Security;

namespace TrueNasAdminMcp.Pages.Admin;

public sealed class KeysModel : PageModel
{
    private readonly IApiKeyService _apiKeys;
    private readonly IActivityLog _activity;
    private readonly IMcpAccessPolicy _accessPolicy;
    private readonly AllowedHostsStore _allowedHostsStore;
    private readonly IConfiguration _configuration;
    private readonly McpOptions _mcpOptions;
    private bool _preserveAllowedHostsInput;

    public KeysModel(
        IApiKeyService apiKeys,
        IActivityLog activity,
        IMcpAccessPolicy accessPolicy,
        AllowedHostsStore allowedHostsStore,
        IConfiguration configuration,
        IOptions<McpOptions> mcpOptions)
    {
        _apiKeys = apiKeys;
        _activity = activity;
        _accessPolicy = accessPolicy;
        _allowedHostsStore = allowedHostsStore;
        _configuration = configuration;
        _mcpOptions = mcpOptions.Value;
    }

    public IReadOnlyList<ApiKeyRecord> Keys { get; private set; } = Array.Empty<ApiKeyRecord>();

    [BindProperty]
    [Required]
    [StringLength(80, MinimumLength = 1)]
    public string Name { get; set; } = string.Empty;

    [BindProperty]
    public string Role { get; set; } = ApiKeyRoles.McpClient;

    [BindProperty]
    [Range(1, 3650)]
    public int? ExpiresInDays { get; set; } = 90;

    [BindProperty]
    public string? AdditionalAllowedHosts { get; set; }

    public string ConfiguredAllowedHosts { get; private set; } = string.Empty;

    public string? CreatedToken { get; private set; }

    public string? CreatedKeyName { get; private set; }

    public string? ErrorMessage { get; private set; }

    public string? StatusMessage { get; private set; }

    public bool HostOnly { get; private set; }

    public bool AllowAnonymousMcp { get; private set; }

    public bool Lockdown { get; private set; }

    public int? AutoLockdownMinutes { get; private set; }

    public DateTimeOffset? AutoLockdownAtUtc { get; private set; }

    public string AutoLockdownRemainingText =>
        AutoLockdownAtUtc is { } deadline ? McpAccessPolicy.FormatRemaining(deadline - DateTimeOffset.UtcNow) : string.Empty;

    public static IReadOnlyList<(int Minutes, string Label)> AutoLockdownPresets { get; } = new (int Minutes, string Label)[]
    {
        (15, "15 minutes"),
        (30, "30 minutes"),
        (60, "1 hour"),
        (120, "2 hours"),
        (240, "4 hours"),
        (480, "8 hours"),
        (720, "12 hours"),
        (1440, "24 hours"),
        (10080, "7 days")
    };

    public static IReadOnlyList<(int Minutes, string Label)> AutoLockdownAddPresets { get; } = new (int Minutes, string Label)[]
    {
        (15, "+15 minutes"),
        (30, "+30 minutes"),
        (60, "+1 hour"),
        (120, "+2 hours"),
        (240, "+4 hours")
    };

    public string McpUrl { get; private set; } = string.Empty;

    public string AdminUrl { get; private set; } = string.Empty;

    public string LocalProxyPortSummary { get; private set; } = string.Empty;

    public int ActiveCount => Keys.Count(key => GetStatus(key) == "Active");

    public int ClientCount => Keys.Count(key => key.Role == ApiKeyRoles.McpClient && key.RevokedUtc is null);

    public int AdministratorCount => Keys.Count(key => key.Role == ApiKeyRoles.Administrator && key.RevokedUtc is null);

    public async Task OnGetAsync()
    {
        await LoadStateAsync().ConfigureAwait(false);
    }

    public async Task<IActionResult> OnPostCreateAsync()
    {
        if (!ApiKeyRoles.IsValid(Role))
        {
            ModelState.AddModelError(nameof(Role), "Select a valid role.");
        }

        if (!ModelState.IsValid)
        {
            await LoadStateAsync().ConfigureAwait(false);
            return Page();
        }

        try
        {
            var created = await _apiKeys.CreateAsync(Name, Role, ExpiresInDays, HttpContext.RequestAborted).ConfigureAwait(false);
            CreatedToken = created.Token;
            CreatedKeyName = created.Record.Name;
            await RecordAsync("Created", $"Created {created.Record.Role} key '{created.Record.Name}'.").ConfigureAwait(false);
            ModelState.Clear();
            Name = string.Empty;
            Role = ApiKeyRoles.McpClient;
            ExpiresInDays = 90;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            ErrorMessage = exception.Message;
        }

        await LoadStateAsync().ConfigureAwait(false);
        return Page();
    }

    public async Task<IActionResult> OnPostRevokeAsync(Guid id)
    {
        var key = _apiKeys.GetKeys().FirstOrDefault(candidate => candidate.Id == id);
        if (await _apiKeys.RevokeAsync(id, HttpContext.RequestAborted).ConfigureAwait(false))
        {
            StatusMessage = $"Key '{key?.Name ?? id.ToString("N")}' was revoked. New requests using it will be rejected.";
            await RecordAsync("Revoked", $"Revoked key '{key?.Name ?? id.ToString("N")}'.").ConfigureAwait(false);
        }
        else
        {
            ErrorMessage = "The key was already revoked or does not exist.";
        }

        await LoadStateAsync().ConfigureAwait(false);
        return Page();
    }

    public async Task<IActionResult> OnPostSetHostOnlyAccessAsync(bool enabled)
    {
        if (enabled == _accessPolicy.HostOnly)
        {
            StatusMessage = $"Host-only access is already {(enabled ? "enabled" : "disabled")}.";
            await LoadStateAsync().ConfigureAwait(false);
            return Page();
        }

        await _accessPolicy.SetHostOnlyAsync(enabled, HttpContext.RequestAborted).ConfigureAwait(false);
        StatusMessage = enabled
            ? "Host-only access enabled. Only MCP requests from this host, loopback, or the Docker host gateway are accepted; connect MCP through your HTTPS reverse proxy. The admin interface remains available."
            : "Host-only access disabled. MCP requests from other hosts are accepted under the other access rules.";
        await RecordAsync("Updated", $"Host-only access {(enabled ? "enabled" : "disabled")}.").ConfigureAwait(false);
        await LoadStateAsync().ConfigureAwait(false);
        return Page();
    }

    public async Task<IActionResult> OnPostSetAnonymousAccessAsync(bool enabled)
    {
        if (enabled == _accessPolicy.AllowAnonymousMcp)
        {
            StatusMessage = $"Anonymous MCP access is already {(enabled ? "enabled" : "disabled")}.";
            await LoadStateAsync().ConfigureAwait(false);
            return Page();
        }

        await _accessPolicy.SetAnonymousAsync(enabled, HttpContext.RequestAborted).ConfigureAwait(false);
        StatusMessage = enabled
            ? "Anonymous MCP access enabled. Requests without an Authorization header are accepted with the server's TrueNAS permissions."
            : "Anonymous MCP access disabled. A valid bearer token is now required for MCP.";
        await RecordAsync("Updated", $"Anonymous MCP access {(enabled ? "enabled" : "disabled")}.").ConfigureAwait(false);
        await LoadStateAsync().ConfigureAwait(false);
        return Page();
    }

    public async Task<IActionResult> OnPostSetLockdownAsync(bool enabled)
    {
        if (enabled == _accessPolicy.Lockdown)
        {
            StatusMessage = $"MCP lockdown is already {(enabled ? "active" : "lifted")}.";
            await LoadStateAsync().ConfigureAwait(false);
            return Page();
        }

        await _accessPolicy.SetLockdownAsync(enabled, HttpContext.RequestAborted).ConfigureAwait(false);
        if (enabled)
        {
            StatusMessage = "MCP lockdown enabled. All MCP calls now return HTTP 503 with instructions to lift the lockdown in this admin page. The auto-lockdown timer is paused while lockdown is active.";
        }
        else
        {
            var timerMessage = _accessPolicy.AutoLockdownMinutes is { } minutes
                ? $" MCP will lock down automatically in {McpAccessPolicy.FormatDuration(minutes)}."
                : " Auto-lockdown is disabled, so MCP will stay on indefinitely until you lock it down manually.";
            StatusMessage = "MCP lockdown lifted. MCP access is available again under the configured transport and authentication rules." + timerMessage;
        }

        await RecordAsync("Updated", $"MCP lockdown {(enabled ? "enabled" : "lifted")}.").ConfigureAwait(false);
        await LoadStateAsync().ConfigureAwait(false);
        return Page();
    }

    public async Task<IActionResult> OnPostSetAutoLockdownAsync(string? autoLockdownMinutes)
    {
        int? minutes;
        if (string.IsNullOrWhiteSpace(autoLockdownMinutes))
        {
            minutes = null;
        }
        else if (!int.TryParse(autoLockdownMinutes.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            minutes = -1;
        }
        else
        {
            minutes = parsed;
        }

        if (minutes is < McpAccessPolicy.MinAutoLockdownMinutes or > McpAccessPolicy.MaxAutoLockdownMinutes)
        {
            ErrorMessage = "Auto-lockdown timer must be between 1 minute and 1 year, or Infinite.";
            await LoadStateAsync().ConfigureAwait(false);
            return Page();
        }

        var snapshot = await _accessPolicy.SetAutoLockdownAsync(minutes, HttpContext.RequestAborted).ConfigureAwait(false);
        if (minutes is null)
        {
            StatusMessage = snapshot.Lockdown
                ? "Auto-lockdown timer disabled (Infinite). MCP will stay on indefinitely once you lift lockdown."
                : "Auto-lockdown timer disabled (Infinite). MCP will stay on indefinitely until you lock it down manually.";
        }
        else
        {
            var duration = McpAccessPolicy.FormatDuration(minutes.Value);
            StatusMessage = snapshot.Lockdown
                ? $"Auto-lockdown timer set to {duration}. The countdown will start when you lift lockdown."
                : $"Auto-lockdown timer set to {duration}. MCP will lock down automatically in {duration}.";
        }

        await RecordAsync("Updated", minutes is { } value
            ? $"Auto-lockdown timer set to {McpAccessPolicy.FormatDuration(value)}."
            : "Auto-lockdown timer set to Infinite (stay on indefinitely).").ConfigureAwait(false);
        await LoadStateAsync().ConfigureAwait(false);
        return Page();
    }

    public async Task<IActionResult> OnPostAddAutoLockdownTimeAsync(int minutes)
    {
        if (minutes is < McpAccessPolicy.MinAutoLockdownMinutes or > McpAccessPolicy.MaxAutoLockdownMinutes)
        {
            ErrorMessage = "Time to add must be between 1 minute and 1 year.";
            await LoadStateAsync().ConfigureAwait(false);
            return Page();
        }

        if (_accessPolicy.Lockdown)
        {
            ErrorMessage = "Lift lockdown before adding time. The auto-lockdown timer is paused while lockdown is active.";
            await LoadStateAsync().ConfigureAwait(false);
            return Page();
        }

        if (_accessPolicy.AutoLockdownAtUtc is null)
        {
            ErrorMessage = "The auto-lockdown timer is disabled. Choose a timer duration before adding time.";
            await LoadStateAsync().ConfigureAwait(false);
            return Page();
        }

        var added = McpAccessPolicy.FormatDuration(minutes);
        try
        {
            var snapshot = await _accessPolicy.ExtendAutoLockdownAsync(minutes, HttpContext.RequestAborted).ConfigureAwait(false);
            var remainingText = snapshot.AutoLockdownAtUtc is { } deadline
                ? $" MCP will now lock down automatically in {McpAccessPolicy.FormatRemaining(deadline - DateTimeOffset.UtcNow)} (at {deadline.ToString("yyyy-MM-dd HH:mm")} UTC)."
                : string.Empty;
            StatusMessage = $"Added {added} to the auto-lockdown timer.{remainingText}";
            await RecordAsync("Updated", $"Added {added} to the auto-lockdown timer.").ConfigureAwait(false);
        }
        catch (InvalidOperationException exception)
        {
            ErrorMessage = exception.Message;
        }

        await LoadStateAsync().ConfigureAwait(false);
        return Page();
    }

    public async Task<IActionResult> OnPostSaveAllowedHostsAsync()
    {
        var submittedHosts = AllowedHostsStore.ParseHostList(AdditionalAllowedHosts);
        try
        {
            var saved = await _allowedHostsStore.SetAsync(submittedHosts, HttpContext.RequestAborted).ConfigureAwait(false);
            _preserveAllowedHostsInput = false;
            AdditionalAllowedHosts = string.Join(Environment.NewLine, saved);
            StatusMessage = saved.Count == 0
                ? "Additional allowed hostnames cleared. Only the configured AllowedHosts remain accepted."
                : $"Allowed hostnames saved: {string.Join(", ", saved)}. Requests with these Host headers are accepted immediately.";
            await RecordAsync(
                "Updated",
                saved.Count == 0
                    ? "Cleared additional allowed hostnames."
                    : $"Updated additional allowed hostnames: {string.Join(", ", saved)}.").ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        {
            _preserveAllowedHostsInput = true;
            ErrorMessage = exception.Message;
            await RecordAsync("Failed", "Allowed hostname update failed.").ConfigureAwait(false);
        }

        await LoadStateAsync().ConfigureAwait(false);
        return Page();
    }

    public static string GetStatus(ApiKeyRecord key)
    {
        if (key.RevokedUtc.HasValue)
        {
            return "Revoked";
        }

        return key.ExpiresUtc.HasValue && key.ExpiresUtc.Value <= DateTimeOffset.UtcNow ? "Expired" : "Active";
    }

    private async Task LoadStateAsync()
    {
        Keys = _apiKeys.GetKeys();
        HostOnly = _accessPolicy.HostOnly;
        AllowAnonymousMcp = _accessPolicy.AllowAnonymousMcp;
        Lockdown = _accessPolicy.Lockdown;
        AutoLockdownMinutes = _accessPolicy.AutoLockdownMinutes;
        AutoLockdownAtUtc = _accessPolicy.AutoLockdownAtUtc;

        var localProxyEndpoints = new List<string>();
        if (_mcpOptions.LocalMcpHttpPort > 0)
        {
            localProxyEndpoints.Add($"MCP http://127.0.0.1:{_mcpOptions.LocalMcpHttpPort}/mcp");
        }

        if (_mcpOptions.LocalAdminHttpPort > 0)
        {
            localProxyEndpoints.Add($"admin http://127.0.0.1:{_mcpOptions.LocalAdminHttpPort}");
        }

        LocalProxyPortSummary = string.Join(" · ", localProxyEndpoints);
        if (!_preserveAllowedHostsInput)
        {
            AdditionalAllowedHosts = string.Join(Environment.NewLine, _allowedHostsStore.Hosts);
        }

        var configuredAllowedHosts = AllowedHostsConfiguration.GetConfiguredHosts(_configuration);
        ConfiguredAllowedHosts = configuredAllowedHosts.Length == 0
            ? "(none configured)"
            : string.Join(", ", configuredAllowedHosts);

        var host = Request.Host.Host;
        if (string.IsNullOrWhiteSpace(host) || Uri.CheckHostName(host.Trim('[', ']')) == UriHostNameType.Unknown)
        {
            host = "localhost";
        }

        var scheme = Request.Scheme;
        var formattedHost = FormatHost(host);
        var localKind = LocalHttpPortRouting.GetKind(HttpContext, _mcpOptions);
        var endpointHost = Request.Host.Value;
        if (Request.Host.Port is { } hostPort && localKind != LocalHttpPortKind.None &&
            hostPort == HttpContext.Connection.LocalPort)
        {
            // Direct access to a dedicated local-only port: advertise the main listener instead.
            endpointHost = $"{formattedHost}:{_mcpOptions.HttpPort}";
        }

        var origin = $"{scheme}://{Request.Host.Value}";
        var endpointOrigin = $"{scheme}://{endpointHost}";
        McpUrl = $"{endpointOrigin}/mcp";
        AdminUrl = $"{origin}{Request.PathBase}/Admin/Keys";
    }

    private static string FormatHost(string host)
    {
        var trimmed = host.Trim('[', ']');
        return IPAddress.TryParse(trimmed, out var address) && address.AddressFamily == AddressFamily.InterNetworkV6
            ? $"[{trimmed}]"
            : trimmed;
    }

    private Task RecordAsync(string outcome, string operation)
    {
        return _activity.RecordAsync(new ActivityEvent
        {
            TimestampUtc = DateTimeOffset.UtcNow,
            Category = "KeyManagement",
            ApiKeyId = User.FindFirst(BearerAuthenticationHandler.KeyIdClaim)?.Value ?? "unknown",
            ApiKeyName = User.Identity?.Name ?? "Unknown",
            RemoteAddress = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            McpMethod = operation,
            HttpStatus = StatusCodes.Status200OK,
            Outcome = outcome
        });
    }
}
