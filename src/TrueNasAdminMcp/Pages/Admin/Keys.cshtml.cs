using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TrueNasAdminMcp.Security;

namespace TrueNasAdminMcp.Pages.Admin;

public sealed class KeysModel : PageModel
{
    private readonly IApiKeyService _apiKeys;
    private readonly IActivityLog _activity;

    public KeysModel(IApiKeyService apiKeys, IActivityLog activity)
    {
        _apiKeys = apiKeys;
        _activity = activity;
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

    public string? CreatedToken { get; private set; }

    public string? CreatedKeyName { get; private set; }

    public string? ErrorMessage { get; private set; }

    public string? StatusMessage { get; private set; }

    public int ActiveCount => Keys.Count(key => GetStatus(key) == "Active");

    public int ClientCount => Keys.Count(key => key.Role == ApiKeyRoles.McpClient && key.RevokedUtc is null);

    public int AdministratorCount => Keys.Count(key => key.Role == ApiKeyRoles.Administrator && key.RevokedUtc is null);

    public void OnGet()
    {
        LoadKeys();
    }

    public async Task<IActionResult> OnPostCreateAsync()
    {
        if (!ApiKeyRoles.IsValid(Role))
        {
            ModelState.AddModelError(nameof(Role), "Select a valid role.");
        }

        if (!ModelState.IsValid)
        {
            LoadKeys();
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

        LoadKeys();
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

        LoadKeys();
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

    private void LoadKeys()
    {
        Keys = _apiKeys.GetKeys();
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
