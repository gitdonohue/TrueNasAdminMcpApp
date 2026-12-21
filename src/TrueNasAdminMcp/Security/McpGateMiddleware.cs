using System.Security.Claims;

namespace TrueNasAdminMcp.Security;

public sealed class McpAuthenticationGateMiddleware
{
    private readonly RequestDelegate _next;

    public McpAuthenticationGateMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context, IMcpAccessPolicy access)
    {
        if (!context.Request.Path.StartsWithSegments("/mcp"))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        if (access.Lockdown)
        {
            await McpGateResponse.WriteLockdownAsync(context).ConfigureAwait(false);
            return;
        }

        var hasAuthorization = !string.IsNullOrWhiteSpace(context.Request.Headers.Authorization);
        if (hasAuthorization)
        {
            if (context.User.Identity?.IsAuthenticated != true)
            {
                await McpGateResponse.WriteUnauthorizedAsync(context).ConfigureAwait(false);
                return;
            }
        }
        else if (access.AllowAnonymousMcp)
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity());
        }
        else
        {
            await McpGateResponse.WriteUnauthorizedAsync(context).ConfigureAwait(false);
            return;
        }

        await _next(context).ConfigureAwait(false);
    }
}

internal static class McpGateResponse
{
    public const string LockdownMessage = "MCP access is locked down. Lift the lockdown in the TrueNAS Admin MCP admin page at /Admin/Keys before retrying.";

    public static Task WriteLockdownAsync(HttpContext context)
    {
        return WriteJsonAsync(context, StatusCodes.Status503ServiceUnavailable, LockdownMessage);
    }

    public static Task WriteUnauthorizedAsync(HttpContext context)
    {
        context.Response.Headers.WWWAuthenticate = "Bearer realm=\"truenas-admin-mcp\"";
        return WriteJsonAsync(context, StatusCodes.Status401Unauthorized, "A valid MCP bearer token is required.");
    }

    public static Task WriteJsonAsync(HttpContext context, int statusCode, string error)
    {
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json";
        return context.Response.WriteAsJsonAsync(new { error });
    }
}
