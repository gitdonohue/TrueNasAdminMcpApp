using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TrueNasAdminMcp.Security;

namespace TrueNasAdminMcp.Pages.Admin;

public sealed class LoginModel : PageModel
{
    private readonly IApiKeyService _apiKeys;
    private readonly IAdminCredentialService _adminCredentials;
    private readonly IActivityLog _activity;

    public LoginModel(IApiKeyService apiKeys, IAdminCredentialService adminCredentials, IActivityLog activity)
    {
        _apiKeys = apiKeys;
        _adminCredentials = adminCredentials;
        _activity = activity;
    }

    [BindProperty]
    public string Username { get; set; } = string.Empty;

    [BindProperty]
    public string Password { get; set; } = string.Empty;

    [BindProperty]
    public string Token { get; set; } = string.Empty;

    public string? ErrorMessage { get; private set; }

    public bool Denied { get; private set; }

    public bool PasswordSignInAvailable { get; private set; }

    public IActionResult OnGet()
    {
        Denied = Request.Query["denied"] == "1";
        PasswordSignInAvailable = _adminCredentials.IsPasswordSignInEnabled;
        return User.Identity?.IsAuthenticated == true ? RedirectToPage("/Admin/Keys") : Page();
    }

    public async Task<IActionResult> OnPostAsync(string? returnUrl)
    {
        PasswordSignInAvailable = _adminCredentials.IsPasswordSignInEnabled;
        if (!string.IsNullOrEmpty(Username) || !string.IsNullOrEmpty(Password))
        {
            return await SignInWithPasswordAsync(returnUrl).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(Token))
        {
            return await SignInWithTokenAsync(returnUrl).ConfigureAwait(false);
        }

        ErrorMessage = PasswordSignInAvailable
            ? "Enter your username and password, or sign in with an administrator bearer key."
            : "Password sign-in is not configured yet. Sign in with an administrator bearer key, then set a local administrator username and password on the Access keys page.";
        return Page();
    }

    private async Task<IActionResult> SignInWithPasswordAsync(string? returnUrl)
    {
        var submittedUsername = Username.Trim();
        if (submittedUsername.Length == 0 || string.IsNullOrEmpty(Password))
        {
            Password = string.Empty;
            Username = submittedUsername;
            ErrorMessage = "Enter both your username and password.";
            return Page();
        }

        var credential = await _adminCredentials.ValidateAsync(submittedUsername, Password, HttpContext.RequestAborted).ConfigureAwait(false);
        if (credential is null)
        {
            Password = string.Empty;
            Username = submittedUsername;
            ErrorMessage = "The username or password is incorrect.";
            await RecordLoginAsync("Failed", AdminCredentialService.LocalAdminKeyId, Truncate(submittedUsername, 80)).ConfigureAwait(false);
            return Page();
        }

        var identity = new ClaimsIdentity(WebCookieAuthentication.SchemeName);
        identity.AddClaim(new Claim(ClaimTypes.Name, credential.Username));
        identity.AddClaim(new Claim(ClaimTypes.Role, ApiKeyRoles.Administrator));
        identity.AddClaim(new Claim(BearerAuthenticationHandler.KeyIdClaim, credential.Id));
        identity.AddClaim(new Claim(BearerAuthenticationHandler.KeyNameClaim, credential.Username));
        identity.AddClaim(new Claim(WebCookieAuthentication.LocalAdminSessionClaim, credential.SessionStamp));
        return await CompleteSignInAsync(identity, credential.Id, credential.Username, returnUrl).ConfigureAwait(false);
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
