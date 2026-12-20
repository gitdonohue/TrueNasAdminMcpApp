using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TrueNasAdminMcp.TrueNas;

namespace TrueNasAdminMcp.Tests;

public sealed class McpApplicationFactory : WebApplicationFactory<Program>
{
    public const string BearerToken = "integration-test-token-0123456789abcdef";

    public FakeTrueNasClient TrueNas { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AllowedHosts"] = "*",
                ["Mcp:BearerToken"] = BearerToken,
                ["TrueNas:Uri"] = "wss://localhost/api/current",
                ["TrueNas:Username"] = "admin",
                ["TrueNas:ApiKey"] = "1-integration-test-key"
            });
        });
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<ITrueNasClient>();
            services.AddSingleton<ITrueNasClient>(TrueNas);
        });
    }
}
