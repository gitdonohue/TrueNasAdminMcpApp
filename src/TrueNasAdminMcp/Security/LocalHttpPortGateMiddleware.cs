using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;

namespace TrueNasAdminMcp.Security;

public enum LocalHttpPortKind
{
    None,
    Mcp,
    Admin
}

public static class LocalHttpPortRouting
{
    public static LocalHttpPortKind GetKind(HttpContext context, McpOptions options)
    {
        var port = context.Connection.LocalPort;
        if (port <= 0)
        {
            return LocalHttpPortKind.None;
        }

        if (options.LocalMcpHttpPort > 0 && port == options.LocalMcpHttpPort)
        {
            return LocalHttpPortKind.Mcp;
        }

        if (options.LocalAdminHttpPort > 0 && port == options.LocalAdminHttpPort)
        {
            return LocalHttpPortKind.Admin;
        }

        return LocalHttpPortKind.None;
    }

    public static bool IsMcpPath(PathString path)
    {
        return path.StartsWithSegments("/mcp");
    }

    public static bool IsAdminPath(PathString path)
    {
        return path.StartsWithSegments("/Admin") ||
            path.StartsWithSegments("/mcp-admin") ||
            path.StartsWithSegments("/css") ||
            path.StartsWithSegments("/js") ||
            path.StartsWithSegments("/Setup") ||
            IsHealthPath(path);
    }

    public static bool IsHealthPath(PathString path)
    {
        return path.StartsWithSegments("/health/live") || path.StartsWithSegments("/health/ready");
    }
}

/// <summary>
/// Isolates the dedicated local-only HTTP listeners used by a local TLS-terminating reverse proxy.
/// The MCP port serves only MCP routes and the admin port serves only admin UI routes.
/// </summary>
public sealed class LocalHttpPortGateMiddleware
{
    private readonly RequestDelegate _next;

    public LocalHttpPortGateMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context, IOptions<McpOptions> options)
    {
        var kind = LocalHttpPortRouting.GetKind(context, options.Value);
        if (kind == LocalHttpPortKind.None)
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        var path = context.Request.Path;
        if (kind == LocalHttpPortKind.Mcp)
        {
            if (!LocalHttpPortRouting.IsMcpPath(path) && !LocalHttpPortRouting.IsHealthPath(path))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            await _next(context).ConfigureAwait(false);
            return;
        }

        if (path == "/")
        {
            context.Response.Redirect($"{context.Request.PathBase}/Admin/Keys");
            return;
        }

        if (!LocalHttpPortRouting.IsAdminPath(path))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        await _next(context).ConfigureAwait(false);
    }
}
