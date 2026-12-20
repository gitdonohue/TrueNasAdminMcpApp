using System.Text.Json;
using TrueNasAdminMcp.Nginx;
using TrueNasAdminMcp.TrueNas;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class NginxDetectionServiceTests
{
    [Fact]
    public async Task DetectAsync_FindsRunningNginxProxyManagerAppAndPortalUrl()
    {
        var client = new FakeTrueNasClient
        {
            Handler = (method, _) => method switch
            {
                "app.query" => JsonElement.Parse("""
                    [
                      {
                        "id": "nginx-proxy-manager",
                        "name": "nginx-proxy-manager",
                        "state": "RUNNING",
                        "portals": { "Web UI": "http://192.168.1.10:30020/" }
                      }
                    ]
                    """),
                _ => JsonElement.Parse("[]")
            }
        };
        using var service = new NginxDetectionService(client);

        var result = await service.DetectAsync(TestContext.Current.CancellationToken);

        Assert.True(result.IsRunning);
        Assert.Equal("nginx-proxy-manager", result.Name);
        Assert.Equal("http://192.168.1.10:30020", result.SuggestedUrl);
        Assert.Null(result.ErrorMessage);
        Assert.Equal("app.query", Assert.Single(client.Calls).Method);
    }

    [Fact]
    public async Task DetectAsync_DerivesAdminUrlFromWebPortWhenPortalsAreMissing()
    {
        var client = new FakeTrueNasClient
        {
            Handler = (method, _) => method switch
            {
                "app.query" => JsonElement.Parse("""
                    [
                      {
                        "id": "nginx-proxy-manager",
                        "name": "nginx-proxy-manager",
                        "state": "RUNNING",
                        "config": { "network": { "web_port": { "port_number": 30020 } } }
                      }
                    ]
                    """),
                _ => JsonElement.Parse("[]")
            }
        };
        using var service = new NginxDetectionService(client);

        var result = await service.DetectAsync(TestContext.Current.CancellationToken);

        Assert.True(result.IsRunning);
        Assert.Equal("http://host.docker.internal:30020", result.SuggestedUrl);
    }

    [Fact]
    public async Task DetectAsync_IgnoresStoppedNginxApp()
    {
        var client = new FakeTrueNasClient
        {
            Handler = (method, _) => method switch
            {
                "app.query" => JsonElement.Parse("""
                    [
                      {
                        "id": "nginx-proxy-manager",
                        "name": "nginx-proxy-manager",
                        "state": "STOPPED"
                      }
                    ]
                    """),
                _ => JsonElement.Parse("[]")
            }
        };
        using var service = new NginxDetectionService(client);

        var result = await service.DetectAsync(TestContext.Current.CancellationToken);

        Assert.False(result.IsRunning);
        Assert.Equal(new[] { "app.query", "service.query" }, client.Calls.Select(call => call.Method));
    }

    [Fact]
    public async Task DetectAsync_FallsBackToRunningNginxService()
    {
        var client = new FakeTrueNasClient
        {
            Handler = (method, _) => method switch
            {
                "service.query" => JsonElement.Parse("""[{"service":"nginx","state":"RUNNING"}]"""),
                _ => JsonElement.Parse("[]")
            }
        };
        using var service = new NginxDetectionService(client);

        var result = await service.DetectAsync(TestContext.Current.CancellationToken);

        Assert.True(result.IsRunning);
        Assert.Equal("nginx", result.Name);
    }

    [Fact]
    public async Task DetectAsync_ReportsTrueNasFailureWithoutThrowing()
    {
        var client = new FakeTrueNasClient
        {
            Handler = (method, _) => throw new TrueNasApiException(method, -32000, "not authorized")
        };
        using var service = new NginxDetectionService(client);

        var result = await service.DetectAsync(TestContext.Current.CancellationToken);

        Assert.False(result.IsRunning);
        Assert.Contains("Unable to check whether Nginx is running", result.ErrorMessage, StringComparison.Ordinal);
    }
}
