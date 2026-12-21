using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;
using TrueNasAdminMcp.Security;
using TrueNasAdminMcp.TrueNas;

namespace TrueNasAdminMcp.Pages.Admin;

public sealed class LoginModel : PageModel
{
    private readonly IApiKeyService _apiKeys;
    private readonly IAdminCredentialService _adminCredentials;
    private readonly ITrueNasAdminAuthenticator _trueNasAuthenticator;
    private readonly IActivityLog _activity;
    private readonly TrueNasOptionsProvider _trueNasOptions;
    private readonly ITrueNasEndpointDiscovery _endpointDiscovery;
    private readonly McpOptions _mcpOptions;

    public LoginModel(
        IApiKeyService apiKeys,
        IAdminCredentialService adminCredentials,
        ITrueNasAdminAuthenticator trueNasAuthenticator,
        IActivityLog activity,
        TrueNasOptionsProvider trueNasOptions,
        ITrueNasEndpointDiscovery endpointDiscovery,
        IOptions<McpOptions> mcpOptions)
    {
        _apiKeys = apiKeys;
        _adminCredentials = adminCredentials;
        _trueNasAuthenticator = trueNasAuthenticator;
        _activity = activity;
        _trueNasOptions = trueNasOptions;
        _endpointDiscovery = endpointDiscovery;
        _mcpOptions = mcpOptions.Value;
    }

    [BindProperty]
    public string Username { get; set; } = string.Empty;

    [BindProperty]
    public string Password { get; set; } = string.Empty;

    [BindProperty]
    public string ApiKeyUsername { get; set; } = string.Empty;

    [BindProperty]
    public string ApiKey { get; set; } = string.Empty;

    [BindProperty]
    public string Token { get; set; } = string.Empty;

    [BindProperty]
    public string TrueNasHost { get; set; } = string.Empty;

    public string? ErrorMessage { get; private set; }

    public string? ConnectionErrorMessage { get; private set; }

    public string? ConnectionStatusMessage { get; private set; }

    public bool Denied { get; private set; }

    public bool AdvancedOpen { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        Denied = Request.Query["denied"] == "1";
        TrueNasHost = await GetDisplayedTrueNasHostAsync().ConfigureAwait(false);
        return User.Identity?.IsAuthenticated == true ? RedirectToPage("/Admin/Keys") : Page();
    }

    public async Task<IActionResult> OnPostAsync(string? returnUrl)
    {
        TrueNasHost = await GetDisplayedTrueNasHostAsync().ConfigureAwait(false);
        AdvancedOpen = !string.IsNullOrWhiteSpace(ApiKey) || !string.IsNullOrWhiteSpace(Token);

        if (!string.IsNullOrWhiteSpace(ApiKey))
        {
            return await SignInWithTrueNasApiKeyAsync(returnUrl).ConfigureAwait(false);
        }

        if (!string.IsNullOrEmpty(Username) || !string.IsNullOrEmpty(Password))
        {
            return await SignInWithPasswordAsync(returnUrl).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(Token))
        {
            return await SignInWithTokenAsync(returnUrl).ConfigureAwait(false);
        }

        ErrorMessage = "Enter your TrueNAS username and password, a TrueNAS API key, or an app administrator recovery key.";
        return Page();
    }

    private async Task<string> GetDisplayedTrueNasHostAsync()
    {
        var current = _trueNasOptions.Current;
        var savedHost = TrueNasEndpoint.FormatHostAddress(current.Uri);
        var discovered = await _endpointDiscovery.DiscoverAsync(Request.Host.Host, HttpContext.RequestAborted).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(discovered))
        {
            return savedHost;
        }

        if (Uri.TryCreate(current.Uri, UriKind.Absolute, out var savedUri) && savedUri.Port != 443)
        {
            return savedHost;
        }

        return discovered;
    }

    public async Task<IActionResult> OnPostSaveTrueNasHostAsync()
    {
        ModelState.Remove(nameof(TrueNasHost));
        var submittedHost = (TrueNasHost ?? string.Empty).Trim();
        if (!TrueNasEndpoint.TryBuildUri(submittedHost, out var trueNasUri, out var trueNasError))
        {
            TrueNasHost = submittedHost;
            ConnectionErrorMessage = trueNasError;
            await RecordConnectionUpdateAsync("Failed", "TrueNAS IP address update from sign-in page failed.").ConfigureAwait(false);
            return Page();
        }

        var current = _trueNasOptions.Current;
        try
        {
            var candidate = current.Clone();
            candidate.Uri = trueNasUri;
            candidate.ApiKeyFile = string.Empty;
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

            TrueNasHost = TrueNasEndpoint.FormatHostAddress(candidate.Uri);
            ConnectionStatusMessage = "TrueNAS IP address saved. Try signing in again.";
            await RecordConnectionUpdateAsync("Succeeded", $"Updated TrueNAS IP address to {TrueNasHost}.").ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is OptionsValidationException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            TrueNasHost = submittedHost;
            ConnectionErrorMessage = exception.Message;
            await RecordConnectionUpdateAsync("Failed", "TrueNAS IP address update from sign-in page failed.").ConfigureAwait(false);
        }

        return Page();
    }

    private Task RecordConnectionUpdateAsync(string outcome, string method)
    {
        return _activity.RecordAsync(new ActivityEvent
        {
            TimestampUtc = DateTimeOffset.UtcNow,
            Category = "WebAdmin",
            ApiKeyId = "anonymous",
            ApiKeyName = "Sign-in page",
            RemoteAddress = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            McpMethod = method,
            HttpStatus = outcome == "Succeeded" ? StatusCodes.Status200OK : StatusCodes.Status400BadRequest,
            Outcome = outcome
        });
    }

    private async Task<IActionResult> SignInWithPasswordAsync(string? returnUrl)
    {
        var submittedUsername = (Username ?? string.Empty).Trim();
        var submittedPassword = Password ?? string.Empty;
        if (submittedUsername.Length == 0 || submittedPassword.Length == 0)
        {
            Password = string.Empty;
            Username = submittedUsername;
            ErrorMessage = "Enter both your username and password.";
            return Page();
        }

        if (_adminCredentials.IsPasswordSignInEnabled)
        {
            var localCredential = await _adminCredentials
                .ValidateAsync(submittedUsername, submittedPassword, HttpContext.RequestAborted)
                .ConfigureAwait(false);
            if (localCredential is not null)
            {
                Password = string.Empty;
                var localIdentity = new ClaimsIdentity(WebCookieAuthentication.SchemeName);
                localIdentity.AddClaim(new Claim(ClaimTypes.Name, localCredential.Username));
                localIdentity.AddClaim(new Claim(ClaimTypes.Role, ApiKeyRoles.Administrator));
                localIdentity.AddClaim(new Claim(BearerAuthenticationHandler.KeyIdClaim, localCredential.Id));
                localIdentity.AddClaim(new Claim(BearerAuthenticationHandler.KeyNameClaim, localCredential.Username));
                localIdentity.AddClaim(new Claim(WebCookieAuthentication.LocalAdminSessionClaim, localCredential.SessionStamp));
                return await CompleteSignInAsync(localIdentity, localCredential.Id, localCredential.Username, returnUrl).ConfigureAwait(false);
            }
        }

        var result = await _trueNasAuthenticator
            .AuthenticateWithPasswordAsync(submittedUsername, submittedPassword, HttpContext.RequestAborted)
            .ConfigureAwait(false);
        Password = string.Empty;
        Username = submittedUsername;
        if (result.Succeeded && !string.IsNullOrWhiteSpace(result.Username))
        {
            var identity = CreateTrueNasIdentity(result.Username, "password");
            return await CompleteSignInAsync(identity, TrueNasAdminAuthenticator.SessionKeyId, result.Username, returnUrl).ConfigureAwait(false);
        }

        ErrorMessage = result.Outcome switch
        {
            TrueNasAdminAuthOutcome.NotAdministrator => "This TrueNAS account does not have full administrator privileges for this app.",
            TrueNasAdminAuthOutcome.OtpRequired => "This TrueNAS account requires a one-time password (two-factor authentication). Sign in with a TrueNAS API key or an app recovery key instead.",
            TrueNasAdminAuthOutcome.CredentialExpired => "This TrueNAS account password is expired and must be changed before signing in.",
            TrueNasAdminAuthOutcome.Redirected => "TrueNAS redirected authentication to another server. Sign in there or use an app recovery key.",
            TrueNasAdminAuthOutcome.Unavailable => WithDetail(
                "Unable to verify your TrueNAS credentials because TrueNAS could not be reached. Sign in with an app administrator recovery key or check the TrueNAS connection settings.",
                result.Detail),
            _ => "The username or password is incorrect."
        };
        await RecordLoginAsync("Failed", TrueNasAdminAuthenticator.SessionKeyId, Truncate(submittedUsername, 80)).ConfigureAwait(false);
        return Page();
    }

    private async Task<IActionResult> SignInWithTrueNasApiKeyAsync(string? returnUrl)
    {
        var submittedKey = (ApiKey ?? string.Empty).Trim();
        var owner = (ApiKeyUsername ?? string.Empty).Trim();
        if (submittedKey.Length == 0)
        {
            ApiKey = string.Empty;
            ErrorMessage = "Enter a TrueNAS user API key.";
            return Page();
        }

        var result = await _trueNasAuthenticator
            .AuthenticateWithApiKeyAsync(submittedKey, owner.Length > 0 ? owner : null, HttpContext.RequestAborted)
            .ConfigureAwait(false);
        ApiKey = string.Empty;
        if (result.Succeeded && !string.IsNullOrWhiteSpace(result.Username))
        {
            var identity = CreateTrueNasIdentity(result.Username, "api_key");
            return await CompleteSignInAsync(identity, TrueNasAdminAuthenticator.SessionKeyId, result.Username, returnUrl).ConfigureAwait(false);
        }

        ErrorMessage = result.Outcome switch
        {
            TrueNasAdminAuthOutcome.InvalidCredentials => owner.Length > 0
                ? "The TrueNAS username or API key is incorrect, or the key is expired or revoked."
                : "The TrueNAS API key is invalid, expired, or revoked.",
            TrueNasAdminAuthOutcome.UsernameRequired => "Enter the TrueNAS username that owns this API key, or use an app recovery key.",
            TrueNasAdminAuthOutcome.NotAdministrator => "The TrueNAS user linked to this API key does not have full administrator privileges for this app.",
            TrueNasAdminAuthOutcome.CredentialExpired => "The TrueNAS API key is expired or revoked.",
            TrueNasAdminAuthOutcome.OtpRequired => "This TrueNAS account requires two-factor authentication. Sign in with an app recovery key instead.",
            TrueNasAdminAuthOutcome.Redirected => "TrueNAS redirected authentication to another server. Sign in there or use an app recovery key.",
            TrueNasAdminAuthOutcome.Unavailable => WithDetail(
                "Unable to verify the TrueNAS API key because TrueNAS could not be reached. Use an app administrator recovery key or check the TrueNAS connection settings.",
                result.Detail),
            _ => "The TrueNAS API key could not be verified."
        };
        await RecordLoginAsync("Failed", TrueNasAdminAuthenticator.SessionKeyId, Truncate(owner.Length > 0 ? owner : "TrueNAS API key", 80)).ConfigureAwait(false);
        return Page();
    }

    private async Task<IActionResult> SignInWithTokenAsync(string? returnUrl)
    {
        var key = await _apiKeys.ValidateAsync(Token, HttpContext.RequestAborted).ConfigureAwait(false);
        if (key is null || key.Role != ApiKeyRoles.Administrator)
        {
            ErrorMessage = key is null
                ? "The key is invalid, expired, or revoked."
                : "This is a client-only key. An administrator key is required.";
            await RecordLoginAsync("Failed", key?.Id ?? "anonymous", key?.Name ?? "Anonymous").ConfigureAwait(false);
            Token = string.Empty;
            return Page();
        }

        var identity = new ClaimsIdentity(WebCookieAuthentication.SchemeName);
        identity.AddClaim(new Claim(ClaimTypes.Name, key.Name));
        identity.AddClaim(new Claim(ClaimTypes.Role, key.Role));
        identity.AddClaim(new Claim(BearerAuthenticationHandler.KeyIdClaim, key.Id));
        identity.AddClaim(new Claim(BearerAuthenticationHandler.KeyNameClaim, key.Name));
        identity.AddClaim(new Claim(
            WebCookieAuthentication.TokenFingerprintClaim,
            Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(Token)))));
        Token = string.Empty;
        return await CompleteSignInAsync(identity, key.Id, key.Name, returnUrl).ConfigureAwait(false);
    }

    private static string WithDetail(string message, string? detail)
    {
        return string.IsNullOrWhiteSpace(detail) ? message : $"{message} Details: {detail}";
    }

    private static ClaimsIdentity CreateTrueNasIdentity(string username, string mechanism)
    {
        var identity = new ClaimsIdentity(WebCookieAuthentication.SchemeName);
        identity.AddClaim(new Claim(ClaimTypes.Name, username));
        identity.AddClaim(new Claim(ClaimTypes.Role, ApiKeyRoles.Administrator));
        identity.AddClaim(new Claim(BearerAuthenticationHandler.KeyIdClaim, TrueNasAdminAuthenticator.SessionKeyId));
        identity.AddClaim(new Claim(BearerAuthenticationHandler.KeyNameClaim, username));
        identity.AddClaim(new Claim(WebCookieAuthentication.TrueNasAdminSessionClaim, mechanism));
        return identity;
    }

    private async Task<IActionResult> CompleteSignInAsync(
        ClaimsIdentity identity,
        string keyId,
        string keyName,
        string? returnUrl)
    {
        await HttpContext.SignInAsync(
            WebCookieAuthentication.SchemeName,
            new ClaimsPrincipal(identity),
            new AuthenticationProperties { IsPersistent = false, AllowRefresh = true }).ConfigureAwait(false);
        await RecordLoginAsync("Succeeded", keyId, keyName).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
        {
            return LocalRedirect(returnUrl);
        }

        return RedirectToPage("/Admin/Keys");
    }

    private Task RecordLoginAsync(string outcome, string keyId, string keyName)
    {
        return _activity.RecordAsync(new ActivityEvent
        {
            TimestampUtc = DateTimeOffset.UtcNow,
            Category = "WebAdmin",
            ApiKeyId = keyId,
            ApiKeyName = keyName,
            RemoteAddress = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            McpMethod = "Administrator login",
            HttpStatus = outcome == "Succeeded" ? StatusCodes.Status200OK : StatusCodes.Status401Unauthorized,
            Outcome = outcome
        });
    }

    private static string Truncate(string value, int maximumLength)
    {
        return value.Length <= maximumLength ? value : value[..maximumLength];
    }
}
