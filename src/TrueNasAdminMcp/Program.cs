using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Options;
using ModelContextProtocol.AspNetCore;
using TrueNasAdminMcp;
using TrueNasAdminMcp.Configuration;
using TrueNasAdminMcp.Nginx;
using TrueNasAdminMcp.Security;
using TrueNasAdminMcp.Tools;
using TrueNasAdminMcp.TrueNas;

if (args.Length > 0 && args[0] == "--health-check")
{
    return await HealthCheckCommand.RunAsync(args.Length > 1 ? args[1] : null);
}

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<AllowedHostsStore>();
builder.Services.AddSingleton<IOptionsChangeTokenSource<HostFilteringOptions>, AllowedHostsChangeTokenSource>();
builder.Services.AddOptions<HostFilteringOptions>()
    .PostConfigure<AllowedHostsStore>((options, store) =>
    {
        var allowedHosts = AllowedHostsConfiguration.GetCombinedHosts(builder.Configuration, store.Hosts);
        if (allowedHosts.Length > 0)
        {
            options.AllowedHosts = allowedHosts;
        }
    });
builder.Services.AddOptions<McpOptions>()
    .Bind(builder.Configuration.GetSection(McpOptions.SectionName))
    .Configure(OptionsValidation.ValidateMcp);
builder.Services.AddOptions<NginxOptions>()
    .Bind(builder.Configuration.GetSection(NginxOptions.SectionName))
    .Configure(OptionsValidation.ValidateNginx);
builder.Services.AddOptions<TrueNasOptions>()
    .Bind(builder.Configuration.GetSection(TrueNasOptions.SectionName))
    .Configure<IOptions<McpOptions>>((options, mcpOptions) =>
        FirstRunSettings.ApplySavedSettings(options, mcpOptions.Value.DataDirectory))
    .Configure(OptionsValidation.ValidateTrueNas);
builder.Services.AddDataProtection().SetApplicationName("TrueNasAdminMcp");
builder.Services.AddSingleton<IConfigureOptions<KeyManagementOptions>, ConfigureDataProtectionKeys>();

builder.Services.AddAuthentication(BearerAuthenticationHandler.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, BearerAuthenticationHandler>(BearerAuthenticationHandler.SchemeName, null)
    .AddCookie(WebCookieAuthentication.SchemeName, options =>
    {
        options.Cookie.Name = "truenas-admin-session";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.Cookie.IsEssential = true;
        options.LoginPath = "/Admin/Login";
        options.LogoutPath = "/Admin/Logout";
        options.AccessDeniedPath = "/Admin/Login?denied=1";
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
        options.Events.OnValidatePrincipal = context =>
        {
            var keyId = context.Principal?.FindFirst(BearerAuthenticationHandler.KeyIdClaim)?.Value;
            if (keyId == AdminCredentialService.LocalAdminKeyId)
            {
                var sessionStamp = context.Principal?.FindFirst(WebCookieAuthentication.LocalAdminSessionClaim)?.Value;
                if (context.HttpContext.RequestServices.GetRequiredService<IAdminCredentialService>().ValidateSessionStamp(sessionStamp))
                {
                    return Task.CompletedTask;
                }
            }
            else if (keyId == TrueNasAdminAuthenticator.SessionKeyId)
            {
                var mechanism = context.Principal?.FindFirst(WebCookieAuthentication.TrueNasAdminSessionClaim)?.Value;
                if (mechanism is "password" or "api_key")
                {
                    return Task.CompletedTask;
                }
            }
            else if (keyId == "bootstrap")
            {
                var expected = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(
                    context.HttpContext.RequestServices.GetRequiredService<IOptions<McpOptions>>().Value.BearerToken)));
                var supplied = context.Principal?.FindFirst(WebCookieAuthentication.TokenFingerprintClaim)?.Value;
                if (supplied == expected)
                {
                    return Task.CompletedTask;
                }
            }
            else if (Guid.TryParse(keyId, out var managedId))
            {
                var key = context.HttpContext.RequestServices.GetRequiredService<IApiKeyService>()
                    .GetKeys()
                    .FirstOrDefault(candidate => candidate.Id == managedId);
                if (key is not null && key.Role == ApiKeyRoles.Administrator && key.RevokedUtc is null &&
                    (!key.ExpiresUtc.HasValue || key.ExpiresUtc.Value > DateTimeOffset.UtcNow))
                {
                    return Task.CompletedTask;
                }
            }

            context.RejectPrincipal();
            return Task.CompletedTask;
        };
    });
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("McpAccess", policy =>
    {
        policy.AuthenticationSchemes.Add(BearerAuthenticationHandler.SchemeName);
        policy.RequireAuthenticatedUser();
    });
    options.AddPolicy("WebAdmin", policy =>
    {
        policy.AuthenticationSchemes.Add(WebCookieAuthentication.SchemeName);
        policy.RequireRole(ApiKeyRoles.Administrator);
    });
});
builder.Services.AddRazorPages(options =>
{
    options.Conventions.AuthorizeFolder("/Admin", "WebAdmin");
    options.Conventions.AllowAnonymousToPage("/Admin/Login");
});
builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
builder.Services.AddSingleton<IApiKeyService, ApiKeyService>();
builder.Services.AddSingleton<IAdminCredentialService, AdminCredentialService>();
builder.Services.AddSingleton<IActivityLog, ActivityLog>();
builder.Services.AddSingleton<IFirstRunService, FirstRunService>();
builder.Services.AddSingleton<IMcpAccessPolicy, McpAccessPolicy>();
builder.Services.AddSingleton<HostAddressMatcher>();
builder.Services.AddHostedService<AutoLockdownService>();
builder.Services.AddSingleton<IConfigureOptions<KestrelServerOptions>, ConfigureKestrelOptions>();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("mcp", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 120,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
    options.AddPolicy("web", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 60,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
});

builder.Services.AddSingleton<TrueNasOptionsProvider>();
builder.Services.AddSingleton<ITrueNasEndpointDiscovery, TrueNasEndpointDiscovery>();
builder.Services.AddSingleton<ITrueNasClient, TrueNasClient>();
builder.Services.AddSingleton<ITrueNasAdminAuthenticator, TrueNasAdminAuthenticator>();
builder.Services.AddHttpClient<INginxProxyManagerClient, NginxProxyManagerClient>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddSingleton<NginxDetectionService>();
builder.Services.AddTransient<NginxProxyManagerService>();
builder.Services
    .AddMcpServer()
    .WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless)
    .WithTools<TrueNasTools>()
    .WithPrompts<TrueNasPrompts>();

var app = builder.Build();

// Resolve options before accepting traffic so missing or unsafe secrets fail fast.
var mcpOptions = app.Services.GetRequiredService<IOptions<McpOptions>>().Value;
_ = app.Services.GetRequiredService<IApiKeyService>();
_ = app.Services.GetRequiredService<IAdminCredentialService>();
_ = app.Services.GetRequiredService<IActivityLog>();
_ = app.Services.GetRequiredService<TrueNasOptionsProvider>();
var mcpAccess = app.Services.GetRequiredService<IMcpAccessPolicy>();
if (mcpAccess.HostOnly)
{
    app.Logger.LogInformation("Host-only access is enabled. Only MCP requests from this host or its local reverse proxy are accepted.");
}
else
{
    app.Logger.LogWarning("Host-only access is disabled. Put this app behind an HTTPS reverse proxy such as Nginx and enable host-only MCP access in the admin UI.");
}

if (mcpAccess.AllowAnonymousMcp)
{
    app.Logger.LogWarning("Anonymous MCP access is enabled. MCP clients can use tools without a bearer token.");
}

if (mcpAccess.Lockdown)
{
    app.Logger.LogWarning("MCP lockdown is active. All MCP calls will be rejected until the lockdown is lifted in the admin page.");
}
else if (mcpAccess.AutoLockdownMinutes is { } autoLockdownMinutes)
{
    app.Logger.LogInformation(
        "MCP auto-lockdown is set to {AutoLockdownMinutes} minutes. Next automatic lockdown: {AutoLockdownAtUtc:O}.",
        autoLockdownMinutes,
        mcpAccess.AutoLockdownAtUtc);
}
else
{
    app.Logger.LogInformation("MCP auto-lockdown is disabled; MCP will stay on until locked down manually.");
}

if (mcpOptions.LocalMcpHttpPort > 0 || mcpOptions.LocalAdminHttpPort > 0)
{
    app.Logger.LogInformation(
        "Dedicated reverse-proxy HTTP ports configured: MCP-only {LocalMcpHttpPort}, admin-only {LocalAdminHttpPort}. Publish these listeners on loopback (127.0.0.1) only and include them in ASPNETCORE_URLS.",
        mcpOptions.LocalMcpHttpPort,
        mcpOptions.LocalAdminHttpPort);
}

var firstRun = app.Services.GetRequiredService<IFirstRunService>();
if (firstRun.IsSetupRequired())
{
    var setupCode = firstRun.SetupCode ?? string.Empty;
    app.Logger.LogWarning(
        """

        ================================================================================
        FIRST-RUN SETUP REQUIRED
        Open this setup URL: {SetupUrl}
        ================================================================================

        """,
        SetupUrlBuilder.Build(app.Configuration, setupCode));
}

var trueNasOptions = app.Services.GetRequiredService<TrueNasOptionsProvider>().Current;
app.Logger.LogInformation(
    "TrueNAS MCP security: ReadOnly={ReadOnly}, RequireConfirmationForWrites={Confirmation}, RedactSecrets={Redaction}.",
    trueNasOptions.ReadOnly,
    trueNasOptions.RequireConfirmationForWrites,
    trueNasOptions.RedactSecrets);

app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
    context.Response.StatusCode = StatusCodes.Status500InternalServerError;
    context.Response.ContentType = "application/problem+json";
    await context.Response.WriteAsJsonAsync(new
    {
        title = "Internal server error",
        status = StatusCodes.Status500InternalServerError
    });
}));

app.Use(async (context, next) =>
{
    try
    {
        await next();
    }
    catch (JsonException exception) when (context.Request.Path.StartsWithSegments("/mcp") && !context.Response.HasStarted)
    {
        app.Logger.LogWarning("Rejected malformed MCP request: {Message}", exception.Message);
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(new
        {
            jsonrpc = "2.0",
            id = (string?)null,
            error = new { code = -32600, message = "Invalid Request" }
        });
    }
});

// Trust forwarding headers only from local proxies (loopback and the Docker host gateway).
// Host-only access is evaluated against the direct peer address before forwarded headers rewrite it.
var hostAddressMatcher = app.Services.GetRequiredService<HostAddressMatcher>();
var forwardedHeaders = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
};
foreach (var localAddress in hostAddressMatcher.GetLocalAddresses())
{
    if (!forwardedHeaders.KnownProxies.Contains(localAddress))
    {
        forwardedHeaders.KnownProxies.Add(localAddress);
    }
}

app.UseMiddleware<HostOnlyGateMiddleware>();
app.UseForwardedHeaders(forwardedHeaders);

// Nginx Proxy Manager custom location /mcp-admin forwards the admin UI unchanged to
// the admin-only local port. Redirect the bare prefix into the admin pages, then
// treat /mcp-admin as the admin UI path base so forms, links, and assets stay under it.
// Applying the path base before the local-port gate ensures /mcp-admin/mcp is still
// rejected on the admin-only listener.
app.Use(async (context, next) =>
{
    var path = context.Request.Path;
    if (path == "/mcp-admin" || path == "/mcp-admin/")
    {
        context.Response.Redirect("/mcp-admin/Admin/Keys");
        return;
    }

    await next();
});
app.UsePathBase("/mcp-admin");
app.UseMiddleware<LocalHttpPortGateMiddleware>();

app.Use(async (context, next) =>
{
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers.XFrameOptions = "DENY";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers.ContentSecurityPolicy = "default-src 'self'; style-src 'self'; script-src 'self'; img-src 'self' data:; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
    if (context.Request.Path.StartsWithSegments("/Admin") || context.Request.Path.StartsWithSegments("/Setup"))
    {
        context.Response.Headers.CacheControl = "no-store, no-cache, max-age=0";
        context.Response.Headers.Pragma = "no-cache";
    }

    await next();
});

app.Use(async (context, next) =>
{
    var setup = context.RequestServices.GetRequiredService<IFirstRunService>();
    var path = context.Request.Path;
    if (setup.IsSetupRequired())
    {
        if (path.StartsWithSegments("/health/ready"))
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await context.Response.WriteAsJsonAsync(new { status = "setup-required" });
            return;
        }

        if (path.StartsWithSegments("/mcp"))
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await context.Response.WriteAsJsonAsync(new { error = "Complete first-run setup at /Setup before using MCP." });
            return;
        }

        if (!path.StartsWithSegments("/Setup") && !path.StartsWithSegments("/css") &&
            !path.StartsWithSegments("/js") && !path.StartsWithSegments("/health/live"))
        {
            var setupCode = Uri.EscapeDataString(setup.SetupCode ?? string.Empty);
            context.Response.Redirect($"{context.Request.PathBase}/Setup?code={setupCode}");
            return;
        }
    }
    else if (path.StartsWithSegments("/Setup"))
    {
        context.Response.Redirect($"{context.Request.PathBase}/Admin/Login");
        return;
    }

    await next();
});

app.UseStaticFiles();
app.UseRateLimiter();
app.UseAuthentication();
app.UseMiddleware<ActivityMiddleware>();
app.UseMiddleware<McpAuthenticationGateMiddleware>();
app.UseAuthorization();

app.MapGet("/health/live", () => Results.Ok(new { status = "healthy" })).AllowAnonymous();
app.MapGet("/health/ready", () => Results.Ok(new { status = "ready" })).AllowAnonymous();
app.MapGet("/", () => Results.Ok(new
{
    name = "TrueNAS Admin MCP",
    endpoint = "/mcp",
    transport = "Streamable HTTP",
    authentication = "Bearer",
    administration = "/Admin/Keys"
})).RequireAuthorization("McpAccess");
app.MapGet("/admin", (HttpContext context) => Results.Redirect($"{context.Request.PathBase}/Admin/Keys")).RequireAuthorization("WebAdmin");
app.MapRazorPages().RequireRateLimiting("web");
app.MapMcp("/mcp").RequireRateLimiting("mcp");

await app.RunAsync();
return 0;

public partial class Program
{
}
