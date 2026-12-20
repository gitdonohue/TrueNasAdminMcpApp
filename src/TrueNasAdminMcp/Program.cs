using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using ModelContextProtocol.AspNetCore;
using TrueNasAdminMcp;
using TrueNasAdminMcp.Configuration;
using TrueNasAdminMcp.Security;
using TrueNasAdminMcp.Tools;
using TrueNasAdminMcp.TrueNas;

if (args.Length > 0 && args[0] == "--health-check")
{
    return await HealthCheckCommand.RunAsync(args.Length > 1 ? args[1] : null);
}

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 1024 * 1024;
    options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(15);
});

builder.Services.AddOptions<McpOptions>()
    .Bind(builder.Configuration.GetSection(McpOptions.SectionName))
    .Configure(OptionsValidation.ValidateMcp);
builder.Services.AddOptions<TrueNasOptions>()
    .Bind(builder.Configuration.GetSection(TrueNasOptions.SectionName))
    .Configure(OptionsValidation.ValidateTrueNas);

builder.Services.AddAuthentication(BearerAuthenticationHandler.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, BearerAuthenticationHandler>(BearerAuthenticationHandler.SchemeName, null);
builder.Services.AddAuthorization();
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
});

builder.Services.AddSingleton<ITrueNasClient, TrueNasClient>();
builder.Services
    .AddMcpServer()
    .WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless)
    .WithTools<TrueNasTools>()
    .WithPrompts<TrueNasPrompts>();

var app = builder.Build();

// Resolve options before accepting traffic so missing or unsafe secrets fail fast.
_ = app.Services.GetRequiredService<IOptions<McpOptions>>().Value;
var trueNasOptions = app.Services.GetRequiredService<IOptions<TrueNasOptions>>().Value;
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
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers.XFrameOptions = "DENY";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";
    await next();
});

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health/live", () => Results.Ok(new { status = "healthy" })).AllowAnonymous();
app.MapGet("/health/ready", () => Results.Ok(new { status = "ready" })).AllowAnonymous();
app.MapGet("/", () => Results.Ok(new
{
    name = "TrueNAS Admin MCP",
    endpoint = "/mcp",
    transport = "Streamable HTTP",
    authentication = "Bearer"
})).RequireAuthorization();
app.MapMcp("/mcp").RequireAuthorization().RequireRateLimiting("mcp");

await app.RunAsync();
return 0;

public partial class Program
{
}
