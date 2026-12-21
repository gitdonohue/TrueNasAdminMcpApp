using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;
using TrueNasAdminMcp.Nginx;
using TrueNasAdminMcp.Security;
using TrueNasAdminMcp.TrueNas;

namespace TrueNasAdminMcp.Pages.Admin;

public sealed class KeysModel : PageModel
{
    private readonly IApiKeyService _apiKeys;
    private readonly IAdminCredentialService _adminCredentials;
    private readonly IActivityLog _activity;
    private readonly IMcpAccessPolicy _accessPolicy;
    private readonly TrueNasOptionsProvider _trueNasOptions;
    private readonly NginxDetectionService _nginxDetection;
    private readonly NginxProxyManagerService _nginxService;
    private readonly AllowedHostsStore _allowedHostsStore;
    private readonly IConfiguration _configuration;
    private readonly McpOptions _mcpOptions;
    private readonly NginxOptions _nginxOptions;
    private bool _preserveTrueNasInput;
    private bool _preserveNginxInput;
    private bool _preserveLocalAdminInput;
    private bool _preserveAllowedHostsInput;
    private IReadOnlyList<NginxProxyHost>? _preloadedNginxHosts;

    public KeysModel(
        IApiKeyService apiKeys,
        IAdminCredentialService adminCredentials,
        IActivityLog activity,
        IMcpAccessPolicy accessPolicy,
        TrueNasOptionsProvider trueNasOptions,
        NginxDetectionService nginxDetection,
        NginxProxyManagerService nginxService,
        AllowedHostsStore allowedHostsStore,
        IConfiguration configuration,
        IOptions<McpOptions> mcpOptions,
        IOptions<NginxOptions> nginxOptions)
    {
        _apiKeys = apiKeys;
        _adminCredentials = adminCredentials;
        _activity = activity;
        _accessPolicy = accessPolicy;
        _trueNasOptions = trueNasOptions;
        _nginxDetection = nginxDetection;
        _nginxService = nginxService;
        _allowedHostsStore = allowedHostsStore;
        _configuration = configuration;
        _mcpOptions = mcpOptions.Value;
        _nginxOptions = nginxOptions.Value;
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
    public string? TrueNasHost { get; set; }

    [BindProperty]
    public string? TrueNasApiKey { get; set; }

    [BindProperty]
    public bool TrueNasAllowInsecureCertificate { get; set; }

    [BindProperty]
    public bool TrueNasReadOnly { get; set; }

    [BindProperty]
    public string? LocalAdminUsername { get; set; }

    [BindProperty]
    public string? LocalAdminPassword { get; set; }

    [BindProperty]
    public string? NginxUrl { get; set; }

    [BindProperty]
    public string? NginxIdentity { get; set; }

    [BindProperty]
    public string? NginxPassword { get; set; }

    [BindProperty]
    public string? NginxForwardHost { get; set; }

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

    public bool LocalAdminConfigured { get; private set; }

    public bool LocalAdminManagedByConfiguration { get; private set; }

    public string? LocalAdminConfiguredUsername { get; private set; }

    public string McpUrl { get; private set; } = string.Empty;

    public string AdminUrl { get; private set; } = string.Empty;

    public string LocalProxyPortSummary { get; private set; } = string.Empty;

    public bool NginxDetected { get; private set; }

    public string NginxDetectionName { get; private set; } = "Nginx";

    public bool NginxAvailable { get; private set; }

    public bool NginxPasswordConfigured { get; private set; }

    public string? NginxErrorMessage { get; private set; }

    public string? NginxStatusMessage { get; private set; }

    public IReadOnlyList<NginxProxyHost> NginxProxyHosts { get; private set; } = Array.Empty<NginxProxyHost>();

    public int? SavedProxyHostId { get; private set; }

    public string NginxProxyHostDomain { get; private set; } = string.Empty;

    public string NginxMcpEndpointUrl { get; private set; } = string.Empty;

    public string NginxAdminEndpointUrl { get; private set; } = string.Empty;

    public DateTimeOffset? NginxLocationsUpdatedUtc { get; private set; }

    public int LocalMcpHttpPort => _mcpOptions.LocalMcpHttpPort;

    public int LocalAdminHttpPort => _mcpOptions.LocalAdminHttpPort;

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

    public async Task<IActionResult> OnPostSaveTrueNasConnectionAsync()
    {
        var current = _trueNasOptions.Current;
        var submittedHost = TrueNasHost;
        var submittedApiKey = TrueNasApiKey;
        try
        {
            if (!TrueNasEndpoint.TryBuildUri(submittedHost, out var trueNasUri, out var trueNasError))
            {
                throw new ArgumentException(trueNasError);
            }

            var candidate = current.Clone();
            candidate.Uri = trueNasUri;
            if (!string.IsNullOrWhiteSpace(submittedApiKey))
            {
                candidate.ApiKey = submittedApiKey.Trim();
            }

            candidate.ApiKeyFile = string.Empty;
            candidate.AllowInsecureCertificate = TrueNasAllowInsecureCertificate;
            candidate.ReadOnly = TrueNasReadOnly;
            OptionsValidation.ValidateTrueNas(candidate);

            FirstRunSettings.Save(
                _mcpOptions.DataDirectory,
                new FirstRunSettings
                {
                    Uri = candidate.Uri,
                    Username = candidate.Username,
                    AllowInsecureCertificate = candidate.AllowInsecureCertificate,
                    ReadOnly = candidate.ReadOnly
                },
                candidate.ApiKey);
            _trueNasOptions.Update(candidate);
            TrueNasApiKey = string.Empty;
            StatusMessage = "TrueNAS connection settings saved. New MCP calls use the updated connection.";
            await RecordAsync("Updated", $"Updated TrueNAS connection settings for {TrueNasEndpoint.FormatHostAddress(candidate.Uri)}.").ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is OptionsValidationException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            _preserveTrueNasInput = true;
            TrueNasHost = submittedHost;
            TrueNasApiKey = string.Empty;
            ErrorMessage = exception.Message;
            await RecordAsync("Failed", "TrueNAS connection settings update failed.").ConfigureAwait(false);
        }

        await LoadStateAsync().ConfigureAwait(false);
        return Page();
    }

    public async Task<IActionResult> OnPostSaveLocalAdminAsync()
    {
        var submittedUsername = LocalAdminUsername ?? string.Empty;
        var submittedPassword = LocalAdminPassword ?? string.Empty;
        ModelState.Remove(nameof(LocalAdminPassword));
        LocalAdminPassword = string.Empty;

        try
        {
            var snapshot = await _adminCredentials.SetAsync(
                submittedUsername,
                submittedPassword,
                HttpContext.RequestAborted).ConfigureAwait(false);
            LocalAdminUsername = snapshot.Username;
            LocalAdminPassword = string.Empty;
            _preserveLocalAdminInput = false;
            StatusMessage = $"Local administrator sign-in updated for '{snapshot.Username}'. Older sessions using the previous password were signed out.";
            await RecordAsync("Updated", $"Updated local administrator sign-in for '{snapshot.Username}'.").ConfigureAwait(false);
            if (User.FindFirstValue(BearerAuthenticationHandler.KeyIdClaim) == AdminCredentialService.LocalAdminKeyId)
            {
                await RefreshLocalAdminSessionAsync(snapshot.Username).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            _preserveLocalAdminInput = true;
            LocalAdminPassword = string.Empty;
            ErrorMessage = exception.Message;
            await RecordAsync("Failed", "Local administrator sign-in update failed.").ConfigureAwait(false);
        }

        await LoadStateAsync().ConfigureAwait(false);
        return Page();
    }

    public async Task<IActionResult> OnPostSaveNginxConnectionAsync()
    {
        NginxStatusMessage = null;
        NginxErrorMessage = null;
        var submittedUrl = NginxUrl?.Trim() ?? string.Empty;
        var submittedIdentity = NginxIdentity?.Trim() ?? string.Empty;
        var submittedForwardHost = NginxForwardHost?.Trim() ?? string.Empty;
        var submittedPassword = NginxPassword ?? string.Empty;
        var savedPassword = NginxProxyManagerSettings.ReadPassword(_mcpOptions.DataDirectory) ?? string.Empty;
        var password = string.IsNullOrEmpty(submittedPassword) ? savedPassword : submittedPassword;
        ModelState.Remove(nameof(NginxPassword));
        NginxPassword = string.Empty;

        try
        {
            NginxProxyManagerService.ValidateForwardHost(submittedForwardHost);
            if (string.IsNullOrEmpty(password))
            {
                throw new ArgumentException("Enter the Nginx Proxy Manager admin password.");
            }

            var normalizedUrl = NormalizeNginxUrl(submittedUrl);
            var hosts = await _nginxService.GetProxyHostsAsync(normalizedUrl, submittedIdentity, password, HttpContext.RequestAborted).ConfigureAwait(false);
            var saved = NginxProxyManagerSettings.Load(_mcpOptions.DataDirectory);
            var sameTarget = string.Equals(saved.Url, normalizedUrl, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(saved.Identity, submittedIdentity, StringComparison.OrdinalIgnoreCase);
            if (!sameTarget)
            {
                saved.ProxyHostId = null;
                saved.ProxyHostDomain = string.Empty;
                saved.McpEndpointUrl = string.Empty;
                saved.AdminEndpointUrl = string.Empty;
                saved.LocationsUpdatedUtc = null;
            }

            saved.Url = normalizedUrl;
            saved.Identity = submittedIdentity;
            saved.ForwardHost = submittedForwardHost;
            NginxProxyManagerSettings.Save(_mcpOptions.DataDirectory, saved, password);
            _preloadedNginxHosts = hosts;
            _preserveNginxInput = false;
            NginxStatusMessage = hosts.Count == 0
                ? "Connected to Nginx Proxy Manager, but no existing proxy hosts were found. Create a proxy host in Nginx Proxy Manager first."
                : $"Connected to Nginx Proxy Manager and loaded {hosts.Count} proxy host(s).";
            await RecordAsync("Updated", $"Saved Nginx Proxy Manager connection to {new Uri(normalizedUrl).Host}.").ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is NginxProxyManagerException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            _preserveNginxInput = true;
            _preloadedNginxHosts = Array.Empty<NginxProxyHost>();
            NginxPassword = string.Empty;
            NginxErrorMessage = exception.Message;
            await RecordAsync("Failed", "Nginx Proxy Manager connection update failed.").ConfigureAwait(false);
        }

        await LoadStateAsync().ConfigureAwait(false);
        return Page();
    }

    public async Task<IActionResult> OnPostAddNginxLocationsAsync(int? proxyHostId)
    {
        NginxStatusMessage = null;
        NginxErrorMessage = null;
        var saved = NginxProxyManagerSettings.Load(_mcpOptions.DataDirectory);
        var password = NginxProxyManagerSettings.ReadPassword(_mcpOptions.DataDirectory) ?? string.Empty;
        try
        {
            if (proxyHostId is null or <= 0)
            {
                throw new ArgumentException("Select an existing Nginx Proxy Manager proxy host.");
            }

            if (string.IsNullOrWhiteSpace(saved.Url) || string.IsNullOrWhiteSpace(saved.Identity) || string.IsNullOrEmpty(password))
            {
                throw new InvalidOperationException("Save the Nginx Proxy Manager connection before adding custom locations.");
            }

            var forwardHost = string.IsNullOrWhiteSpace(saved.ForwardHost) ? _nginxOptions.ForwardHost : saved.ForwardHost;
            var host = await _nginxService.AddMcpLocationsAsync(
                saved.Url,
                saved.Identity,
                password,
                proxyHostId.Value,
                forwardHost,
                HttpContext.RequestAborted).ConfigureAwait(false);
            var domain = host.PrimaryDomain;
            if (string.IsNullOrWhiteSpace(domain))
            {
                throw new NginxProxyManagerException($"Proxy host {proxyHostId.Value} does not have a domain name.");
            }

            var mcpEndpoint = NginxProxyManagerService.BuildEndpointUrl(host, "/mcp");
            var adminEndpoint = NginxProxyManagerService.BuildEndpointUrl(host, "/mcp-admin");
            saved.ProxyHostId = host.Id;
            saved.ProxyHostDomain = domain;
            saved.McpEndpointUrl = mcpEndpoint;
            saved.AdminEndpointUrl = adminEndpoint;
            saved.LocationsUpdatedUtc = DateTimeOffset.UtcNow;
            NginxProxyManagerSettings.Save(_mcpOptions.DataDirectory, saved, password);
            _preloadedNginxHosts = await TryLoadNginxHostsAsync(saved.Url, saved.Identity, password).ConfigureAwait(false);
            NginxStatusMessage = $"Added /mcp and /mcp-admin custom locations to {domain} in Nginx Proxy Manager.";
            await RecordAsync("Updated", $"Added /mcp and /mcp-admin Nginx custom locations to proxy host {domain}.").ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is NginxProxyManagerException or ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            NginxErrorMessage = exception.Message;
            if (!string.IsNullOrWhiteSpace(saved.Url) && !string.IsNullOrWhiteSpace(saved.Identity) && !string.IsNullOrEmpty(password))
            {
                _preloadedNginxHosts = await TryLoadNginxHostsAsync(saved.Url, saved.Identity, password).ConfigureAwait(false);
            }

            await RecordAsync("Failed", "Adding Nginx custom locations failed.").ConfigureAwait(false);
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
        var localAdmin = _adminCredentials.Current;
        LocalAdminConfigured = localAdmin is not null;
        LocalAdminManagedByConfiguration = localAdmin?.ManagedByConfiguration == true;
        LocalAdminConfiguredUsername = localAdmin?.Username;
        if (!_preserveLocalAdminInput)
        {
            LocalAdminUsername = localAdmin?.Username ?? string.Empty;
        }

        ModelState.Remove(nameof(LocalAdminPassword));
        LocalAdminPassword = string.Empty;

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

        if (!_preserveTrueNasInput)
        {
            var trueNas = _trueNasOptions.Current;
            TrueNasHost = TrueNasEndpoint.FormatHostAddress(trueNas.Uri);
            TrueNasApiKey = string.Empty;
            TrueNasAllowInsecureCertificate = trueNas.AllowInsecureCertificate;
            TrueNasReadOnly = trueNas.ReadOnly;
        }

        await LoadNginxStateAsync().ConfigureAwait(false);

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

    private async Task LoadNginxStateAsync()
    {
        var detection = await _nginxDetection.DetectAsync(HttpContext.RequestAborted).ConfigureAwait(false);
        NginxDetected = detection.IsRunning;
        NginxDetectionName = detection.Name ?? "Nginx";
        var saved = NginxProxyManagerSettings.Load(_mcpOptions.DataDirectory);
        var password = NginxProxyManagerSettings.ReadPassword(_mcpOptions.DataDirectory);
        NginxPasswordConfigured = !string.IsNullOrEmpty(password);
        var hasSavedConnection = !string.IsNullOrWhiteSpace(saved.Url) && !string.IsNullOrWhiteSpace(saved.Identity);
        NginxAvailable = NginxDetected || hasSavedConnection;
        if (!_preserveNginxInput)
        {
            NginxUrl = !string.IsNullOrWhiteSpace(saved.Url)
                ? saved.Url
                : detection.SuggestedUrl ?? "http://host.docker.internal:81";
            NginxIdentity = saved.Identity;
            NginxForwardHost = !string.IsNullOrWhiteSpace(saved.ForwardHost) ? saved.ForwardHost : _nginxOptions.ForwardHost;
        }

        SavedProxyHostId = saved.ProxyHostId;
        NginxProxyHostDomain = saved.ProxyHostDomain;
        NginxMcpEndpointUrl = saved.McpEndpointUrl;
        NginxAdminEndpointUrl = saved.AdminEndpointUrl;
        NginxLocationsUpdatedUtc = saved.LocationsUpdatedUtc;

        if (_preloadedNginxHosts is not null)
        {
            NginxProxyHosts = _preloadedNginxHosts;
            return;
        }

        if (NginxAvailable && hasSavedConnection && !string.IsNullOrEmpty(password))
        {
            try
            {
                NginxProxyHosts = await _nginxService.GetProxyHostsAsync(
                    saved.Url,
                    saved.Identity,
                    password,
                    HttpContext.RequestAborted).ConfigureAwait(false);
            }
            catch (NginxProxyManagerException exception)
            {
                NginxErrorMessage ??= exception.Message;
            }
        }
    }

    private async Task<IReadOnlyList<NginxProxyHost>> TryLoadNginxHostsAsync(string url, string identity, string password)
    {
        try
        {
            return await _nginxService.GetProxyHostsAsync(url, identity, password, HttpContext.RequestAborted).ConfigureAwait(false);
        }
        catch (NginxProxyManagerException)
        {
            return Array.Empty<NginxProxyHost>();
        }
    }

    private static string NormalizeNginxUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new ArgumentException("Enter an absolute http:// or https:// URL for the Nginx Proxy Manager admin interface, without credentials, a query string, or a fragment.");
        }

        return uri.GetLeftPart(UriPartial.Authority) + uri.AbsolutePath.TrimEnd('/');
    }

    private static string FormatHost(string host)
    {
        var trimmed = host.Trim('[', ']');
        return IPAddress.TryParse(trimmed, out var address) && address.AddressFamily == AddressFamily.InterNetworkV6
            ? $"[{trimmed}]"
            : trimmed;
    }

    private async Task RefreshLocalAdminSessionAsync(string username)
    {
        var sessionStamp = _adminCredentials.GetSessionStamp();
        if (sessionStamp is null)
        {
            await HttpContext.SignOutAsync(WebCookieAuthentication.SchemeName).ConfigureAwait(false);
            return;
        }

        var identity = new ClaimsIdentity(WebCookieAuthentication.SchemeName);
        identity.AddClaim(new Claim(ClaimTypes.Name, username));
        identity.AddClaim(new Claim(ClaimTypes.Role, ApiKeyRoles.Administrator));
        identity.AddClaim(new Claim(BearerAuthenticationHandler.KeyIdClaim, AdminCredentialService.LocalAdminKeyId));
        identity.AddClaim(new Claim(BearerAuthenticationHandler.KeyNameClaim, username));
        identity.AddClaim(new Claim(WebCookieAuthentication.LocalAdminSessionClaim, sessionStamp));
        await HttpContext.SignInAsync(
            WebCookieAuthentication.SchemeName,
            new ClaimsPrincipal(identity),
            new AuthenticationProperties { IsPersistent = false, AllowRefresh = true }).ConfigureAwait(false);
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
