using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;
using TrueNasAdminMcp.LetsEncrypt;
using TrueNasAdminMcp.Security;
using TrueNasAdminMcp.TrueNas;

namespace TrueNasAdminMcp.Pages.Admin;

public sealed class KeysModel : PageModel
{
    private readonly IApiKeyService _apiKeys;
    private readonly IActivityLog _activity;
    private readonly IMcpAccessPolicy _accessPolicy;
    private readonly ILetsEncryptService _letsEncrypt;
    private readonly TrueNasOptionsProvider _trueNasOptions;
    private readonly McpOptions _mcpOptions;
    private bool _preserveCertificateInput;
    private bool _preserveTrueNasInput;

    public KeysModel(
        IApiKeyService apiKeys,
        IActivityLog activity,
        IMcpAccessPolicy accessPolicy,
        ILetsEncryptService letsEncrypt,
        TrueNasOptionsProvider trueNasOptions,
        IOptions<McpOptions> mcpOptions)
    {
        _apiKeys = apiKeys;
        _activity = activity;
        _accessPolicy = accessPolicy;
        _letsEncrypt = letsEncrypt;
        _trueNasOptions = trueNasOptions;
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
    public string? CertificateDomain { get; set; }

    [BindProperty]
    public string? CertificateEmail { get; set; }

    [BindProperty]
    public bool AgreeToLetsEncryptTerms { get; set; }

    [BindProperty]
    public string? TrueNasUri { get; set; }

    [BindProperty]
    public string? TrueNasUsername { get; set; }

    [BindProperty]
    public string? TrueNasApiKey { get; set; }

    [BindProperty]
    public bool TrueNasAllowInsecureCertificate { get; set; }

    [BindProperty]
    public bool TrueNasReadOnly { get; set; }

    public string? CreatedToken { get; private set; }

    public string? CreatedKeyName { get; private set; }

    public string? ErrorMessage { get; private set; }

    public string? StatusMessage { get; private set; }

    public bool AllowHttpMcp { get; private set; }

    public bool AllowAnonymousMcp { get; private set; }

    public bool Lockdown { get; private set; }

    public string McpHttpsUrl { get; private set; } = string.Empty;

    public string McpHttpUrl { get; private set; } = string.Empty;

    public string AdminUrl { get; private set; } = string.Empty;

    public string LocalProxyPortSummary { get; private set; } = string.Empty;

    public LetsEncryptStatus CertificateStatus { get; private set; } = new(string.Empty, string.Empty, null, false, null, null, null, null, null, null, false);

    public string CertificateStatusLabel => CertificateStatus.IsBusy
        ? "Requesting"
        : CertificateStatus.HasActiveCertificate
            ? "Active"
            : !string.IsNullOrWhiteSpace(CertificateStatus.LastError) ? "Error" : "Not configured";

    public string CertificateStatusClass => CertificateStatus.IsBusy
        ? "status-expired"
        : CertificateStatus.HasActiveCertificate
            ? "status-active"
            : !string.IsNullOrWhiteSpace(CertificateStatus.LastError) ? "status-revoked" : "status-neutral";

    public int HttpPort => _mcpOptions.HttpPort;

    public int HttpsPort => _mcpOptions.HttpsPort;

    public int ActiveCount => Keys.Count(key => GetStatus(key) == "Active");

    public int ClientCount => Keys.Count(key => key.Role == ApiKeyRoles.McpClient && key.RevokedUtc is null);

    public int AdministratorCount => Keys.Count(key => key.Role == ApiKeyRoles.Administrator && key.RevokedUtc is null);

    public void OnGet()
    {
        LoadState();
    }

    public async Task<IActionResult> OnPostCreateAsync()
    {
        if (!ApiKeyRoles.IsValid(Role))
        {
            ModelState.AddModelError(nameof(Role), "Select a valid role.");
        }

        if (!ModelState.IsValid)
        {
            LoadState();
            return Page();
        }

        try
        {
            var created = await _apiKeys.CreateAsync(Name, Role, ExpiresInDays, HttpContext.RequestAborted);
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

        LoadState();
        return Page();
    }

    public async Task<IActionResult> OnPostRevokeAsync(Guid id)
    {
        var key = _apiKeys.GetKeys().FirstOrDefault(candidate => candidate.Id == id);
        if (await _apiKeys.RevokeAsync(id, HttpContext.RequestAborted))
        {
            StatusMessage = $"Key '{key?.Name ?? id.ToString("N")}' was revoked. New requests using it will be rejected.";
            await RecordAsync("Revoked", $"Revoked key '{key?.Name ?? id.ToString("N")}'.").ConfigureAwait(false);
        }
        else
        {
            ErrorMessage = "The key was already revoked or does not exist.";
        }

        LoadState();
        return Page();
    }

    public async Task<IActionResult> OnPostSetHttpAccessAsync(bool enabled)
    {
        if (enabled == _accessPolicy.AllowHttpMcp)
        {
            StatusMessage = $"HTTP MCP access is already {(enabled ? "enabled" : "disabled")}.";
            LoadState();
            return Page();
        }

        await _accessPolicy.SetHttpAsync(enabled, HttpContext.RequestAborted).ConfigureAwait(false);
        StatusMessage = enabled
            ? "HTTP MCP access enabled. Plain HTTP requests to /mcp are now accepted; bearer tokens and tool traffic are unencrypted."
            : "HTTP MCP access disabled. Plain HTTP requests to /mcp are rejected.";
        await RecordAsync("Updated", $"HTTP MCP access {(enabled ? "enabled" : "disabled")}.").ConfigureAwait(false);
        LoadState();
        return Page();
    }

    public async Task<IActionResult> OnPostSetAnonymousAccessAsync(bool enabled)
    {
        if (enabled == _accessPolicy.AllowAnonymousMcp)
        {
            StatusMessage = $"Anonymous MCP access is already {(enabled ? "enabled" : "disabled")}.";
            LoadState();
            return Page();
        }

        await _accessPolicy.SetAnonymousAsync(enabled, HttpContext.RequestAborted).ConfigureAwait(false);
        StatusMessage = enabled
            ? "Anonymous MCP access enabled. Requests without an Authorization header are accepted with the server's TrueNAS permissions."
            : "Anonymous MCP access disabled. A valid bearer token is now required for MCP.";
        await RecordAsync("Updated", $"Anonymous MCP access {(enabled ? "enabled" : "disabled")}.").ConfigureAwait(false);
        LoadState();
        return Page();
    }

    public async Task<IActionResult> OnPostSetLockdownAsync(bool enabled)
    {
        if (enabled == _accessPolicy.Lockdown)
        {
            StatusMessage = $"MCP lockdown is already {(enabled ? "active" : "lifted")}.";
            LoadState();
            return Page();
        }

        await _accessPolicy.SetLockdownAsync(enabled, HttpContext.RequestAborted).ConfigureAwait(false);
        StatusMessage = enabled
            ? "MCP lockdown enabled. All MCP calls now return HTTP 503 with instructions to lift the lockdown in this admin page."
            : "MCP lockdown lifted. MCP access is available again under the configured transport and authentication rules.";
        await RecordAsync("Updated", $"MCP lockdown {(enabled ? "enabled" : "lifted")}.").ConfigureAwait(false);
        LoadState();
        return Page();
    }

    public async Task<IActionResult> OnPostRequestCertificateAsync()
    {
        var submittedDomain = CertificateDomain;
        var submittedEmail = CertificateEmail;
        try
        {
            var status = await _letsEncrypt
                .RequestCertificateAsync(submittedDomain, submittedEmail, AgreeToLetsEncryptTerms, HttpContext.RequestAborted)
                .ConfigureAwait(false);
            CertificateDomain = status.RequestedDomain;
            CertificateEmail = status.Email;
            AgreeToLetsEncryptTerms = false;
            StatusMessage = $"Let's Encrypt certificate issued for {status.ActiveDomain}. HTTPS MCP and admin page URLs now use https://{status.ActiveDomain}:{_mcpOptions.HttpsPort}.";
            await RecordAsync("Updated", $"Let's Encrypt certificate issued for '{status.ActiveDomain}'.").ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            _preserveCertificateInput = true;
            CertificateDomain = submittedDomain;
            CertificateEmail = submittedEmail;
            AgreeToLetsEncryptTerms = false;
            ErrorMessage = exception.Message;
            await RecordAsync("Failed", "Let's Encrypt certificate request failed.").ConfigureAwait(false);
        }

        LoadState();
        return Page();
    }

    public async Task<IActionResult> OnPostSaveTrueNasConnectionAsync()
    {
        var current = _trueNasOptions.Current;
        var submittedUri = TrueNasUri;
        var submittedUsername = TrueNasUsername;
        var submittedApiKey = TrueNasApiKey;
        try
        {
            var candidate = current.Clone();
            candidate.Uri = submittedUri?.Trim() ?? string.Empty;
            candidate.Username = submittedUsername?.Trim() ?? string.Empty;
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
            await RecordAsync("Updated", $"Updated TrueNAS connection settings for {new Uri(candidate.Uri).Host}.").ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is OptionsValidationException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            _preserveTrueNasInput = true;
            TrueNasUri = submittedUri;
            TrueNasUsername = submittedUsername;
            TrueNasApiKey = string.Empty;
            ErrorMessage = exception.Message;
            await RecordAsync("Failed", "TrueNAS connection settings update failed.").ConfigureAwait(false);
        }

        LoadState();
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

    private void LoadState()
    {
        Keys = _apiKeys.GetKeys();
        AllowHttpMcp = _accessPolicy.AllowHttpMcp;
        AllowAnonymousMcp = _accessPolicy.AllowAnonymousMcp;
        Lockdown = _accessPolicy.Lockdown;
        CertificateStatus = _letsEncrypt.GetStatus();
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
        if (!_preserveCertificateInput)
        {
            if (string.IsNullOrEmpty(CertificateDomain))
            {
                CertificateDomain = CertificateStatus.RequestedDomain;
            }

            if (string.IsNullOrEmpty(CertificateEmail))
            {
                CertificateEmail = CertificateStatus.Email;
            }
        }

        if (!_preserveTrueNasInput)
        {
            var trueNas = _trueNasOptions.Current;
            TrueNasUri = trueNas.Uri;
            TrueNasUsername = trueNas.Username;
            TrueNasApiKey = string.Empty;
            TrueNasAllowInsecureCertificate = trueNas.AllowInsecureCertificate;
            TrueNasReadOnly = trueNas.ReadOnly;
        }

        var host = Request.Host.Host;
        if (string.IsNullOrWhiteSpace(host) || Uri.CheckHostName(host.Trim('[', ']')) == UriHostNameType.Unknown)
        {
            host = "localhost";
        }

        var formattedHost = FormatHost(host);
        if (CertificateStatus.HasActiveCertificate && !string.IsNullOrWhiteSpace(CertificateStatus.ActiveDomain))
        {
            var domain = CertificateStatus.ActiveDomain;
            McpHttpsUrl = $"https://{domain}:{_mcpOptions.HttpsPort}/mcp";
            McpHttpUrl = $"http://{domain}:{_mcpOptions.HttpPort}/mcp";
            AdminUrl = $"https://{domain}:{_mcpOptions.HttpsPort}/Admin/Keys";
        }
        else
        {
            var isLocalAdminProxy = LocalHttpPortRouting.GetKind(HttpContext, _mcpOptions) == LocalHttpPortKind.Admin;
            var httpsHost = Request.IsHttps || isLocalAdminProxy ? Request.Host.Value : $"{formattedHost}:{_mcpOptions.HttpsPort}";
            McpHttpsUrl = $"https://{httpsHost}/mcp";
            McpHttpUrl = $"http://{formattedHost}:{_mcpOptions.HttpPort}/mcp";
            AdminUrl = $"https://{httpsHost}/Admin/Keys";
        }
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
