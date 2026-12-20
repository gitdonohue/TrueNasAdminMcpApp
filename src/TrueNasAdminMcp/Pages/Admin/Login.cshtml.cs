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
    private readonly IActivityLog _activity;

    public LoginModel(IApiKeyService apiKeys, IActivityLog activity)
    {
        _apiKeys = apiKeys;
        _activity = activity;
    }

    [BindProperty]
    [Required]
    public string Token { get; set; } = string.Empty;

    public string? ErrorMessage { get; private set; }

    public bool Denied { get; private set; }

    public IActionResult OnGet()
    {
        Denied = Request.Query["denied"] == "1";
        return User.Identity?.IsAuthenticated == true ? RedirectToPage("/Admin/Keys") : Page();
    }

    public async Task<IActionResult> OnPostAsync(string? returnUrl)
    {
        var key = await _apiKeys.ValidateAsync(Token, HttpContext.RequestAborted);
        if (key is null || key.Role != ApiKeyRoles.Administrator)
        {
            Token = string.Empty;
            ErrorMessage = key is null
                ? "The key is invalid, expired, or revoked."
                : "This is a client-only key. An administrator key is required.";
            await RecordLoginAsync("Failed", key).ConfigureAwait(false);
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
        await HttpContext.SignInAsync(
            WebCookieAuthentication.SchemeName,
            new ClaimsPrincipal(identity),
            new AuthenticationProperties { IsPersistent = false, AllowRefresh = true });
        await RecordLoginAsync("Succeeded", key).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
        {
            return LocalRedirect(returnUrl);
        }

        return RedirectToPage("/Admin/Keys");
    }

    private Task RecordLoginAsync(string outcome, ValidatedApiKey? key)
    {
        return _activity.RecordAsync(new ActivityEvent
        {
            TimestampUtc = DateTimeOffset.UtcNow,
            Category = "WebAdmin",
            ApiKeyId = key?.Id ?? "anonymous",
            ApiKeyName = key?.Name ?? "Anonymous",
            RemoteAddress = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            McpMethod = "Administrator login",
            HttpStatus = outcome == "Succeeded" ? StatusCodes.Status200OK : StatusCodes.Status401Unauthorized,
            Outcome = outcome
        });
    }
}
