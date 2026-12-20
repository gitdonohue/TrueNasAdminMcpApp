using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TrueNasAdminMcp.Security;
using TrueNasAdminMcp.TrueNas;

namespace TrueNasAdminMcp.Tests;

public class McpApplicationFactory : WebApplicationFactory<Program>
{
    public const string BearerToken = "integration-test-token-0123456789abcdef";

    public FakeTrueNasClient TrueNas { get; } = new();

    public FakeTrueNasAdminAuthenticator TrueNasAdminAuth { get; } = new();

    public virtual string DataDirectory { get; } = Path.Combine(Path.GetTempPath(), "truenas-admin-mcp-tests", Guid.NewGuid().ToString("N"));

    protected virtual bool DeleteDataDirectoryOnDispose => true;

    public virtual bool UseFirstRunConfiguration => false;

    public virtual bool AllowInsecureWebCookies => true;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["AllowedHosts"] = "*",
                ["Mcp:DataDirectory"] = DataDirectory,
                ["Mcp:AllowInsecureWebCookies"] = AllowInsecureWebCookies ? "true" : "false"
            };
            if (!UseFirstRunConfiguration)
            {
                settings["Mcp:BearerToken"] = BearerToken;
                settings["TrueNas:Uri"] = "wss://localhost/api/current";
                settings["TrueNas:Username"] = "admin";
                settings["TrueNas:ApiKey"] = "1-integration-test-key";
            }

            configuration.AddInMemoryCollection(settings);
        });
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<ITrueNasClient>();
            services.AddSingleton<ITrueNasClient>(TrueNas);
            services.RemoveAll<ITrueNasAdminAuthenticator>();
            services.AddSingleton<ITrueNasAdminAuthenticator>(TrueNasAdminAuth);
            ConfigureTestServices(services);
        });
    }

    public virtual void ConfigureTestServices(IServiceCollection services)
    {
    }

    public new HttpClient CreateClient()
    {
        return CreateClient(new WebApplicationFactoryClientOptions());
    }

    public new HttpClient CreateClient(WebApplicationFactoryClientOptions options)
    {
        var client = base.CreateClient(options);
        client.BaseAddress = new Uri("https://localhost");
        return client;
    }

    public HttpClient CreateHttpClient()
    {
        var client = CreateClient();
        client.BaseAddress = new Uri("http://localhost");
        return client;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && DeleteDataDirectoryOnDispose)
        {
            try
            {
                Directory.Delete(DataDirectory, true);
            }
            catch (DirectoryNotFoundException)
            {
                // The factory did not start.
            }
        }
    }
}
