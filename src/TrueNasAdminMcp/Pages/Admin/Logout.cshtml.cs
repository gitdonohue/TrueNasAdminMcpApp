using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TrueNasAdminMcp.Security;

namespace TrueNasAdminMcp.Pages.Admin;

public sealed class LogoutModel : PageModel
{
    public IActionResult OnGet()
    {
        return RedirectToPage("/Admin/Keys");
    }

    public async Task<IActionResult> OnPostAsync()
    {
        await HttpContext.SignOutAsync(WebCookieAuthentication.SchemeName);
        return RedirectToPage("/Admin/Login");
    }
}
