using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TrueNasAdminMcp.Security;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class HostOnlyAccessTests
{
    [Fact]
    public void HostAddressMatcher_AllowsLoopbackAndConfiguredLocalAddresses()
    {
        var matcher = new HostAddressMatcher(() => new[] { IPAddress.Parse("172.18.0.1") });

        Assert.True(matcher.IsHostAddress(null));
        Assert.True(matcher.IsHostAddress(IPAddress.Loopback));
        Assert.True(matcher.IsHostAddress(IPAddress.IPv6Loopback));
        Assert.True(matcher.IsHostAddress(IPAddress.Parse("::ffff:127.0.0.1")));
        Assert.True(matcher.IsHostAddress(IPAddress.Parse("172.18.0.1")));
        Assert.False(matcher.IsHostAddress(IPAddress.Parse("203.0.113.20")));
    }

    [Fact]
    public async Task HostOnlyGate_RejectsRemotePeerForMcpWhenEnabled()
    {
        var context = new DefaultHttpContext();
        context.Request.Path = "/mcp";
        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.20");
        context.Response.Body = new MemoryStream();
        var called = false;
        var gate = new HostOnlyGateMiddleware(_ =>
        {
            called = true;
            return Task.CompletedTask;
        });

        await gate.InvokeAsync(context, new FakePolicy(hostOnly: true), new HostAddressMatcher(() => Array.Empty<IPAddress>()));

        Assert.False(called);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body);
        Assert.Contains("only allowed from the host", await reader.ReadToEndAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task HostOnlyGate_DoesNotRestrictAdminInterface()
    {
        foreach (var path in new[] { "/Admin/Login", "/Admin/Keys", "/mcp-admin/Admin/Keys", "/Setup", "/css/admin.css", "/health/live" })
        {
            var context = new DefaultHttpContext();
            context.Request.Path = path;
            context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.20");
            var called = false;
            var gate = new HostOnlyGateMiddleware(_ =>
            {
                called = true;
                return Task.CompletedTask;
            });

            await gate.InvokeAsync(context, new FakePolicy(hostOnly: true), new HostAddressMatcher(() => Array.Empty<IPAddress>()));

            Assert.True(called, $"Expected {path} to be allowed.");
        }
    }

    [Fact]
    public async Task HostOnlyGate_AllowsLoopbackOrDisabledPolicy()
    {
        foreach (var (hostOnly, remoteAddress) in new[]
        {
            (true, (IPAddress?)IPAddress.Loopback),
            (false, (IPAddress?)IPAddress.Parse("203.0.113.20"))
        })
        {
            var context = new DefaultHttpContext();
            context.Request.Path = "/mcp";
            context.Connection.RemoteIpAddress = remoteAddress;
            var called = false;
            var gate = new HostOnlyGateMiddleware(_ =>
            {
                called = true;
                return Task.CompletedTask;
            });

            await gate.InvokeAsync(context, new FakePolicy(hostOnly), new HostAddressMatcher(() => Array.Empty<IPAddress>()));

            Assert.True(called);
        }
    }

    private sealed class FakePolicy : IMcpAccessPolicy
    {
        public FakePolicy(bool hostOnly)
        {
            HostOnly = hostOnly;
        }

        public bool HostOnly { get; }

        public bool AllowAnonymousMcp => false;

        public bool Lockdown => false;

        public int? AutoLockdownMinutes => null;

        public DateTimeOffset? AutoLockdownAtUtc => null;

        public Task<McpAccessSnapshot> SetHostOnlyAsync(bool enabled, CancellationToken cancellationToken = default) =>
            Task.FromResult(new McpAccessSnapshot(enabled, AllowAnonymousMcp, Lockdown));

        public Task<McpAccessSnapshot> SetAnonymousAsync(bool enabled, CancellationToken cancellationToken = default) =>
            Task.FromResult(new McpAccessSnapshot(HostOnly, enabled, Lockdown));

        public Task<McpAccessSnapshot> SetLockdownAsync(bool enabled, CancellationToken cancellationToken = default) =>
            Task.FromResult(new McpAccessSnapshot(HostOnly, AllowAnonymousMcp, enabled));

        public Task<McpAccessSnapshot> SetAutoLockdownAsync(int? minutes, CancellationToken cancellationToken = default) =>
            Task.FromResult(new McpAccessSnapshot(HostOnly, AllowAnonymousMcp, Lockdown, minutes));

        public Task<McpAccessSnapshot> ExtendAutoLockdownAsync(int minutes, CancellationToken cancellationToken = default) =>
            Task.FromResult(new McpAccessSnapshot(HostOnly, AllowAnonymousMcp, Lockdown, AutoLockdownMinutes, AutoLockdownAtUtc?.AddMinutes(minutes)));

        public Task<bool> EnforceAutoLockdownAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(false);
    }
}

public sealed class HostOnlyAccessApplicationFactory : McpApplicationFactory
{
    public override void ConfigureTestServices(IServiceCollection services)
    {
        services.AddSingleton<IStartupFilter, RemoteAddressStartupFilter>();
    }
}

public sealed class RemoteAddressStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        return app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                if (context.Request.Headers.TryGetValue("X-Test-Remote-Address", out var value) &&
                    IPAddress.TryParse(value.ToString(), out var address))
                {
                    context.Connection.RemoteIpAddress = address;
                }

                await nextMiddleware();
            });
            next(app);
        };
    }
}

public sealed class HostOnlyAccessIntegrationTests : IClassFixture<HostOnlyAccessApplicationFactory>
{
    private readonly HostOnlyAccessApplicationFactory _factory;

    public HostOnlyAccessIntegrationTests(HostOnlyAccessApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task EnablingHostOnlyViaAdminPage_BlocksRemoteMcpButNotAdminRequests()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = _factory.CreateClient();
        var loginPage = await client.GetStringAsync("/Admin/Login", cancellationToken);
        using var loginResponse = await client.PostAsync("/Admin/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Token"] = McpApplicationFactory.BearerToken,
            ["__RequestVerificationToken"] = WebAdminIntegrationTests.GetAntiforgeryToken(loginPage)
        }), cancellationToken);
        var keysPage = await loginResponse.Content.ReadAsStringAsync(cancellationToken);
        Assert.Contains("Protect remote MCP access with HTTPS", keysPage, StringComparison.Ordinal);

        using var enableResponse = await client.PostAsync("/Admin/Keys?handler=SetHostOnlyAccess", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["enabled"] = "true",
            ["__RequestVerificationToken"] = WebAdminIntegrationTests.GetAntiforgeryToken(keysPage)
        }), cancellationToken);
        var enabledPage = await enableResponse.Content.ReadAsStringAsync(cancellationToken);
        Assert.Equal(HttpStatusCode.OK, enableResponse.StatusCode);
        Assert.Contains("Host-only access enabled", enabledPage, StringComparison.Ordinal);
        Assert.True(_factory.Services.GetRequiredService<IMcpAccessPolicy>().HostOnly);

        using var remoteClient = _factory.CreateClient();
        remoteClient.DefaultRequestHeaders.Add("X-Test-Remote-Address", "203.0.113.20");

        using var remoteAdmin = await remoteClient.GetAsync("/Admin/Login", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, remoteAdmin.StatusCode);

        using var remoteSetup = await remoteClient.GetAsync("/Setup", cancellationToken);
        Assert.NotEqual(HttpStatusCode.Forbidden, remoteSetup.StatusCode);

        using var remoteMcpRequest = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        };
        remoteMcpRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", McpApplicationFactory.BearerToken);
        using var remoteMcp = await remoteClient.SendAsync(remoteMcpRequest, cancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, remoteMcp.StatusCode);

        using var loopbackClient = _factory.CreateClient();
        loopbackClient.DefaultRequestHeaders.Add("X-Test-Remote-Address", "127.0.0.1");
        using var loopbackAdmin = await loopbackClient.GetAsync("/Admin/Login", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, loopbackAdmin.StatusCode);

        using var disableResponse = await client.PostAsync("/Admin/Keys?handler=SetHostOnlyAccess", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["enabled"] = "false",
            ["__RequestVerificationToken"] = WebAdminIntegrationTests.GetAntiforgeryToken(enabledPage)
        }), cancellationToken);
        Assert.Equal(HttpStatusCode.OK, disableResponse.StatusCode);
        Assert.False(_factory.Services.GetRequiredService<IMcpAccessPolicy>().HostOnly);

        using var remoteMcpAfter = await remoteClient.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        }, cancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, remoteMcpAfter.StatusCode);
    }
}
