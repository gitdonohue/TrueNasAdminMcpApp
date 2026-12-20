using System.Security.Claims;
using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;

namespace TrueNasAdminMcp.Security;

public sealed class PlaintextRequestGateMiddleware
{
    private readonly RequestDelegate _next;

    public PlaintextRequestGateMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context, IMcpAccessPolicy access, IOptions<McpOptions> options)
    {
        if (!context.Request.IsHttps)
        {
            if (context.Request.Path.StartsWithSegments("/mcp"))
            {
                if (!access.AllowHttpMcp)
                {
                    await McpGateResponse.WriteJsonAsync(
                        context,
                        StatusCodes.Status403Forbidden,
                        "HTTP MCP access is disabled. Use HTTPS or enable HTTP access in the admin UI.").ConfigureAwait(false);
                    return;
                }
            }
            else if (!options.Value.AllowInsecureWebCookies)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
        }

        await _next(context).ConfigureAwait(false);
    }
}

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
