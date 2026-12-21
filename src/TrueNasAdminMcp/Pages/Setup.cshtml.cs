using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;
using TrueNasAdminMcp.Security;

namespace TrueNasAdminMcp.Pages;

public sealed class SetupModel : PageModel
{
    private readonly IFirstRunService _firstRun;
    private readonly IActivityLog _activity;
    private readonly ITrueNasEndpointDiscovery _endpointDiscovery;
    private readonly McpOptions _mcpOptions;

    public SetupModel(
        IFirstRunService firstRun,
        IActivityLog activity,
        ITrueNasEndpointDiscovery endpointDiscovery,
        IOptions<McpOptions> mcpOptions)
    {
        _firstRun = firstRun;
        _activity = activity;
        _endpointDiscovery = endpointDiscovery;
        _mcpOptions = mcpOptions.Value;
    }

    [BindProperty]
    [Required]
    public string SetupCode { get; set; } = string.Empty;

    [BindProperty]
    public string TrueNasHost { get; set; } = string.Empty;

    [BindProperty]
    [Required]
    public string ApiKey { get; set; } = string.Empty;

    [BindProperty]
    [Range(McpAccessPolicy.MinAutoLockdownMinutes, McpAccessPolicy.MaxAutoLockdownMinutes)]
    public int? AutoLockdownMinutes { get; set; } = McpAccessPolicy.DefaultAutoLockdownMinutes;

    [BindProperty]
    public bool AllowInsecureCertificate { get; set; } = true;

    [BindProperty]
    public bool ReadOnly { get; set; }

    public string? CreatedToken { get; private set; }

    public string? ErrorMessage { get; private set; }

    public string AutoLockdownSummary { get; private set; } = string.Empty;

    public string AdminUrl { get; private set; } = "/Admin/Login";

    public bool IsSecureRequest =>
        HttpContext.Request.IsHttps || LocalHttpPortRouting.GetKind(HttpContext, _mcpOptions) == LocalHttpPortKind.Admin;

    public bool AdvancedExpanded =>
        HasErrors(nameof(SetupCode)) || HasErrors(nameof(AutoLockdownMinutes));

    public async Task<IActionResult> OnGetAsync()
    {
        if (!_firstRun.IsSetupRequired())
        {
            return RedirectToPage("/Admin/Login");
        }

        TrueNasHost = await _endpointDiscovery.DiscoverAsync(Request.Host.Host, HttpContext.RequestAborted).ConfigureAwait(false)
            ?? TrueNasEndpoint.FormatIpLiteral(Request.Host.Host)
            ?? string.Empty;

        if (Request.Query.TryGetValue("code", out var code) && !string.IsNullOrWhiteSpace(code))
        {
            SetupCode = code.ToString().Trim();
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!TrueNasEndpoint.TryBuildUri(TrueNasHost, out var trueNasUri, out var trueNasError))
        {
            ModelState.AddModelError(nameof(TrueNasHost), trueNasError!);
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        try
        {
            var created = await _firstRun.CompleteAsync(new FirstRunSetupInput
            {
                SetupCode = SetupCode,
                TrueNasUri = trueNasUri,
                ApiKey = ApiKey,
                AutoLockdownMinutes = AutoLockdownMinutes,
                AllowInsecureCertificate = AllowInsecureCertificate,
                ReadOnly = ReadOnly
            }, HttpContext.RequestAborted);
            CreatedToken = created.Token;

            AutoLockdownSummary = AutoLockdownMinutes is { } minutes
                ? $"MCP will lock down automatically after {McpAccessPolicy.FormatDuration(minutes)} unlocked. You can change the timer under Access keys."
                : "MCP will stay on indefinitely until you lock it down manually. You can change the timer under Access keys.";

            SetupCode = string.Empty;
            ApiKey = string.Empty;
            var requestIsSecure = HttpContext.Request.IsHttps ||
                LocalHttpPortRouting.GetKind(HttpContext, _mcpOptions) == LocalHttpPortKind.Admin;
            AdminUrl = requestIsSecure
                ? Url.Page("/Admin/Login") ?? "/Admin/Login"
                : BuildHttpsAdminUrl();
            await _activity.RecordAsync(new ActivityEvent
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                Category = "Setup",
                ApiKeyId = created.Record.Id.ToString("N"),
                ApiKeyName = created.Record.Name,
                RemoteAddress = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                McpMethod = "First-run configuration completed",
                HttpStatus = StatusCodes.Status200OK,
                Outcome = "Succeeded"
            }).ConfigureAwait(false);
            return Page();
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or ArgumentException or InvalidOperationException or OptionsValidationException or IOException)
        {
            ErrorMessage = exception.Message;
            ApiKey = string.Empty;
            return Page();
        }
    }

    private bool HasErrors(string key)
    {
        return ModelState.TryGetValue(key, out var entry) && entry.Errors.Count > 0;
    }

    private string BuildHttpsAdminUrl()
    {
        var host = Request.Host.Host;
        if (string.IsNullOrWhiteSpace(host) || Uri.CheckHostName(host.Trim('[', ']')) == UriHostNameType.Unknown)
        {
            host = "localhost";
        }

        var trimmed = host.Trim('[', ']');
        var formatted = IPAddress.TryParse(trimmed, out var address) && address.AddressFamily == AddressFamily.InterNetworkV6
            ? $"[{trimmed}]"
            : trimmed;
        return $"https://{formatted}:{_mcpOptions.HttpsPort}{Request.PathBase}/Admin/Login";
    }
}
