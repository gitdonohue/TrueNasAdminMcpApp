using System.Diagnostics;
using System.Security.Claims;
using System.Text.Json;

namespace TrueNasAdminMcp.Security;

public sealed class ActivityMiddleware
{
    private readonly RequestDelegate _next;

    public ActivityMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context, IActivityLog activityLog)
    {
        if (!HttpMethods.IsPost(context.Request.Method) || !context.Request.Path.StartsWithSegments("/mcp"))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        var stopwatch = Stopwatch.StartNew();
        var (mcpMethod, toolName, targetMethod) = await CaptureRequestAsync(context.Request).ConfigureAwait(false);
        try
        {
            await _next(context).ConfigureAwait(false);
        }
        finally
        {
            stopwatch.Stop();
            var status = context.Response.StatusCode;
            await activityLog.RecordAsync(new ActivityEvent
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                Category = "MCP",
                ApiKeyId = context.User.FindFirstValue(BearerAuthenticationHandler.KeyIdClaim) ?? "anonymous",
                ApiKeyName = context.User.FindFirstValue(BearerAuthenticationHandler.KeyNameClaim) ?? "Anonymous",
                RemoteAddress = context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                McpMethod = mcpMethod,
                ToolName = toolName,
                TargetMethod = targetMethod,
                HttpStatus = status,
                DurationMs = stopwatch.ElapsedMilliseconds,
                Outcome = status >= 400 ? "Rejected" : "Accepted"
            }, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task<(string Method, string Tool, string Target)> CaptureRequestAsync(HttpRequest request)
    {
        request.EnableBuffering();
        request.Body.Position = 0;
        try
        {
            using var document = await JsonDocument.ParseAsync(request.Body).ConfigureAwait(false);
            var root = document.RootElement;
            var method = GetString(root, "method");
            var tool = string.Empty;
            var target = string.Empty;
            if (root.TryGetProperty("params", out var parameters) && parameters.ValueKind == JsonValueKind.Object)
            {
                tool = GetString(parameters, "name");
                if ((tool is "truenas_call" or "truenas_query") &&
                    parameters.TryGetProperty("arguments", out var arguments) &&
                    arguments.ValueKind == JsonValueKind.Object)
                {
                    target = GetString(arguments, "method");
                }
            }

            return (method, tool, target);
        }
        catch (JsonException)
        {
            return ("invalid-json", string.Empty, string.Empty);
        }
        finally
        {
            request.Body.Position = 0;
        }
    }

    private static string GetString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var property) || property.ValueKind != JsonValueKind.String)
        {
            return string.Empty;
        }

        var value = property.GetString() ?? string.Empty;
        return value.Length <= 256 ? value : value[..256];
    }
}
