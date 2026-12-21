using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;
using TrueNasAdminMcp.Security;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class LocalHttpPortGateTests
{
    [Theory]
    [InlineData("/mcp")]
    [InlineData("/mcp/")]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    public async Task LocalMcpPort_ForwardsOnlyMcpAndHealthPaths(string path)
    {
        var context = CreateContext(8082, path);
        var called = false;

        await CreateGate(context, () => called = true).InvokeAsync(context, Options.Create(new McpOptions()));

        Assert.True(called);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/Admin/Keys")]
    [InlineData("/Admin/Login")]
    [InlineData("/Setup")]
    [InlineData("/css/admin.css")]
    [InlineData("/mcp-extra")]
    [InlineData("/mcp-admin")]
    [InlineData("/mcp-admin/Admin/Keys")]
    public async Task LocalMcpPort_RejectsNonMcpPaths(string path)
    {
        var context = CreateContext(8082, path);
        var called = false;

        await CreateGate(context, () => called = true).InvokeAsync(context, Options.Create(new McpOptions()));

        Assert.False(called);
        Assert.Equal(StatusCodes.Status404NotFound, context.Response.StatusCode);
    }

    [Theory]
    [InlineData("/Admin/Keys")]
    [InlineData("/Admin/Login")]
    [InlineData("/admin")]
    [InlineData("/Admin/Logout")]
    [InlineData("/mcp-admin")]
    [InlineData("/mcp-admin/Admin/Keys")]
    [InlineData("/mcp-admin/css/admin.css")]
    [InlineData("/Setup")]
    [InlineData("/css/admin.css")]
    [InlineData("/js/admin.js")]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    public async Task LocalAdminPort_ForwardsAdminSetupAndAssetPaths(string path)
    {
        var context = CreateContext(8083, path);
        var called = false;

        await CreateGate(context, () => called = true).InvokeAsync(context, Options.Create(new McpOptions()));

        Assert.True(called);
    }

    [Fact]
    public async Task LocalAdminPort_RedirectsRootToAdminKeys()
    {
        var context = CreateContext(8083, "/");
        var called = false;

        await CreateGate(context, () => called = true).InvokeAsync(context, Options.Create(new McpOptions()));

        Assert.False(called);
        Assert.Equal(StatusCodes.Status302Found, context.Response.StatusCode);
        Assert.Equal("/Admin/Keys", context.Response.Headers.Location.ToString());
    }

    [Theory]
    [InlineData("/mcp")]
    [InlineData("/mcp/")]
    [InlineData("/api/current")]
    [InlineData("/css-extra/file.css")]
    public async Task LocalAdminPort_RejectsMcpAndUnrelatedPaths(string path)
    {
        var context = CreateContext(8083, path);
        var called = false;

        await CreateGate(context, () => called = true).InvokeAsync(context, Options.Create(new McpOptions()));

        Assert.False(called);
        Assert.Equal(StatusCodes.Status404NotFound, context.Response.StatusCode);
    }

    [Theory]
    [InlineData(8081, "/mcp")]
    [InlineData(8081, "/Admin/Login")]
    [InlineData(9000, "/mcp")]
    [InlineData(9000, "/Admin/Keys")]
    public async Task RegularPorts_AreNotRestrictedByLocalPortGate(int port, string path)
    {
        var context = CreateContext(port, path);
        var called = false;

        await CreateGate(context, () => called = true).InvokeAsync(context, Options.Create(new McpOptions()));

        Assert.True(called);
    }

    [Fact]
    public async Task DisabledLocalPorts_DoNotApplyGate()
    {
        var options = new McpOptions { LocalMcpHttpPort = 0, LocalAdminHttpPort = 0 };
        var context = CreateContext(8082, "/Admin/Keys");
        var called = false;

        await CreateGate(context, () => called = true).InvokeAsync(context, Options.Create(options));

        Assert.True(called);
    }

    private static LocalHttpPortGateMiddleware CreateGate(DefaultHttpContext context, Action onNext)
    {
        return new LocalHttpPortGateMiddleware(_ =>
        {
            onNext();
            context.Response.StatusCode = StatusCodes.Status200OK;
            return Task.CompletedTask;
        });
    }

    private static DefaultHttpContext CreateContext(int localPort, string path)
    {
        var context = new DefaultHttpContext();
        context.Features.Set<IHttpConnectionFeature>(new HttpConnectionFeature { LocalPort = localPort });
        context.Request.Scheme = Uri.UriSchemeHttp;
        context.Request.Path = path;
        return context;
    }

    private sealed class FakeAccessPolicy : IMcpAccessPolicy
    {
        public bool HostOnly => false;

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
