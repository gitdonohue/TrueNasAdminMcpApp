using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using TrueNasAdminMcp.Configuration;
using TrueNasAdminMcp.Tools;
using TrueNasAdminMcp.TrueNas;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class TrueNasToolsTests
{
    [Fact]
    public async Task Query_EnforcesMaximumResultLimit()
    {
        var (tools, client) = CreateTools();

        await tools.Query("pool.query", "[]", "{\"limit\":5000}", TestContext.Current.CancellationToken);

        var call = Assert.Single(client.Calls);
        Assert.Equal("pool.query", call.Method);
        Assert.Equal(200, call.Parameters[1].GetProperty("limit").GetInt32());
    }

    [Fact]
    public async Task Query_RejectsNonQueryMethod()
    {
        var (tools, client) = CreateTools();

        await Assert.ThrowsAsync<McpException>(() => tools.Query("user.delete", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Empty(client.Calls);
    }

    [Theory]
    [InlineData("pool.query")]
    [InlineData("auth.generate_token")]
    [InlineData("auth.generate_onetime_password")]
    [InlineData("core.download")]
    [InlineData("config.upload")]
    [InlineData("filesystem.put")]
    [InlineData("update.file")]
    public async Task Call_RejectsUnsafeOrUnsupportedMethods(string method)
    {
        var (tools, client) = CreateTools();

        await Assert.ThrowsAsync<McpException>(() => tools.Call(method, "[]", true, TestContext.Current.CancellationToken));
        Assert.Empty(client.Calls);
    }

    [Fact]
    public async Task Call_WriteRequiresConfirmation()
    {
        var (tools, client) = CreateTools();

        var exception = await Assert.ThrowsAsync<McpException>(() => tools.Call("service.stop", "[\"ssh\"]", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Contains("confirmation", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(client.Calls);
    }

    [Fact]
    public async Task Call_ReadOnlyConfigurationBlocksConfirmedWrite()
    {
        var (tools, client) = CreateTools(options => options.ReadOnly = true);

        var exception = await Assert.ThrowsAsync<McpException>(() => tools.Call("service.stop", "[\"ssh\"]", true, TestContext.Current.CancellationToken));
        Assert.Contains("read-only", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(client.Calls);
    }

    [Fact]
    public async Task Call_ConfirmedWriteIsForwarded()
    {
        var (tools, client) = CreateTools();
        client.Handler = (_, _) => JsonElement.Parse("{\"job_id\":42}");

        var result = await tools.Call("service.stop", "[\"ssh\"]", true, TestContext.Current.CancellationToken);

        Assert.Contains("42", result, StringComparison.Ordinal);
        Assert.Equal("service.stop", Assert.Single(client.Calls).Method);
    }

    [Fact]
    public async Task CreateSnapshot_UsesExpectedApiPayload()
    {
        var (tools, client) = CreateTools();

        await tools.CreateSnapshot("tank/data", "before-upgrade", true, true, TestContext.Current.CancellationToken);

        var call = Assert.Single(client.Calls);
        Assert.Equal("pool.snapshot.create", call.Method);
        Assert.Equal("tank/data", call.Parameters[0].GetProperty("dataset").GetString());
        Assert.Equal("before-upgrade", call.Parameters[0].GetProperty("name").GetString());
        Assert.True(call.Parameters[0].GetProperty("recursive").GetBoolean());
    }

    [Fact]
    public async Task DeleteSnapshot_RejectsMalformedId()
    {
        var (tools, client) = CreateTools();

        await Assert.ThrowsAsync<McpException>(() => tools.DeleteSnapshot("not-a-snapshot", confirmed: true, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Empty(client.Calls);
    }

    [Fact]
    public async Task ListMethods_FiltersAndSortsResults()
    {
        var (tools, _) = CreateTools();

        var result = await tools.ListMethods("pool", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Contains("pool.query", result, StringComparison.Ordinal);
        Assert.DoesNotContain("user.create", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RuntimeOptionsUpdate_AppliesReadOnlyImmediately()
    {
        var options = new TrueNasOptions();
        var provider = new TrueNasOptionsProvider(Options.Create(options));
        var client = new FakeTrueNasClient();
        var tools = new TrueNasTools(client, provider, NullLogger<TrueNasTools>.Instance);
        var updated = options.Clone();
        updated.ReadOnly = true;
        provider.Update(updated);

        var exception = await Assert.ThrowsAsync<McpException>(() =>
            tools.CreateSnapshot("tank/data", "snap", confirmed: true, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Contains("read-only", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(client.Calls);
    }

    private static (TrueNasTools Tools, FakeTrueNasClient Client) CreateTools(Action<TrueNasOptions>? configure = null)
    {
        var options = new TrueNasOptions();
        configure?.Invoke(options);
        var client = new FakeTrueNasClient();
        var tools = new TrueNasTools(client, new TrueNasOptionsProvider(Options.Create(options)), NullLogger<TrueNasTools>.Instance);
        return (tools, client);
    }
}
