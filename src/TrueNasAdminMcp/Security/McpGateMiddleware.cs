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

    public async Task InvokeAsync(HttpContext context, IMcpAccessPolicy access, IOptions<McpOptions> options, IFirstRunService firstRun)
    {
        if (!context.Request.IsHttps)
        {
            // The dedicated loopback-only ports are expected to receive plain HTTP from a local
            // TLS-terminating reverse proxy. LocalHttpPortGateMiddleware restricts each port to
            // its intended routes; authentication and MCP lockdown still apply.
            if (LocalHttpPortRouting.GetKind(context, options.Value) != LocalHttpPortKind.None)
            {
                await _next(context).ConfigureAwait(false);
                return;
            }

            var path = context.Request.Path;
            if (path.StartsWithSegments("/mcp"))
            {
                // A lockdown takes precedence over the transport policy. Let it reach the
                // authentication gate so the rejected call is recorded in activity history.
                if (!access.Lockdown && !access.AllowHttpMcp)
                {
                    await McpGateResponse.WriteJsonAsync(
                        context,
                        StatusCodes.Status403Forbidden,
                        "HTTP MCP access is disabled. Use HTTPS or enable HTTP access in the admin UI.").ConfigureAwait(false);
                    return;
                }
            }
            else if (options.Value.AllowInsecureWebCookies || IsStaticAssetPath(path) ||
                (firstRun.IsSetupRequired() && IsSetupHttpPath(path)))
            {
                // Development override allows the web UI over HTTP. In production, plain HTTP
                // is allowed only for the first-run setup wizard and its static assets, and
                // only until setup completes. Static assets stay reachable after completion
                // because the setup POST flips setup to complete before the browser loads the
                // completion page's stylesheet and script from the same HTTP listener.
            }
            else
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
        }

        await _next(context).ConfigureAwait(false);
    }

    private static bool IsSetupHttpPath(PathString path)
    {
        return path == "/" || path.StartsWithSegments("/Setup");
    }

    private static bool IsStaticAssetPath(PathString path)
    {
        return path.StartsWithSegments("/css") || path.StartsWithSegments("/js");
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
