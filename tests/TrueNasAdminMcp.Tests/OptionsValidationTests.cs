using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class OptionsValidationTests
{
    [Fact]
    public void Mcp_RejectsShortBearerToken()
    {
        var exception = Assert.Throws<OptionsValidationException>(() =>
            OptionsValidation.ValidateMcp(new McpOptions { BearerToken = "too-short" }));

        Assert.Contains("32", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Mcp_AcceptsLongBearerToken()
    {
        OptionsValidation.ValidateMcp(new McpOptions { BearerToken = new string('a', 32) });
    }

    [Fact]
    public void TrueNas_RejectsPlaintextTransportByDefault()
    {
        var options = ValidOptions();
        options.Uri = "ws://nas.local/api/current";

        var exception = Assert.Throws<OptionsValidationException>(() => OptionsValidation.ValidateTrueNas(options));
        Assert.Contains("wss://", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TrueNas_AcceptsExplicitPlaintextOptIn()
    {
        var options = ValidOptions();
        options.Uri = "ws://nas.local/api/current";
        options.AllowInsecureTransport = true;

        OptionsValidation.ValidateTrueNas(options);
    }

    [Fact]
    public void TrueNas_AllowsIncompleteConfigurationForFirstRunSetup()
    {
        var options = ValidOptions();
        options.Username = string.Empty;
        options.ApiKey = string.Empty;

        OptionsValidation.ValidateTrueNas(options);
    }

    [Fact]
    public void Mcp_AllowsMissingTokenForFirstRunSetup()
    {
        OptionsValidation.ValidateMcp(new McpOptions { BearerToken = string.Empty });
    }

    [Fact]
    public void Mcp_RejectsOutOfRangeLocalProxyPorts()
    {
        var exception = Assert.Throws<OptionsValidationException>(() =>
            OptionsValidation.ValidateMcp(new McpOptions { LocalMcpHttpPort = 70000 }));

        Assert.Contains("LocalMcpHttpPort", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Mcp_RejectsDuplicateOrConflictingLocalProxyPorts()
    {
        Assert.Throws<OptionsValidationException>(() =>
            OptionsValidation.ValidateMcp(new McpOptions { LocalMcpHttpPort = 8083, LocalAdminHttpPort = 8083 }));

        Assert.Throws<OptionsValidationException>(() =>
            OptionsValidation.ValidateMcp(new McpOptions { LocalMcpHttpPort = 8081 }));

        Assert.Throws<OptionsValidationException>(() =>
            OptionsValidation.ValidateMcp(new McpOptions { LocalAdminHttpPort = 8443 }));
    }

    [Fact]
    public void Mcp_AllowsDisabledOrDistinctLocalProxyPorts()
    {
        OptionsValidation.ValidateMcp(new McpOptions { LocalMcpHttpPort = 0, LocalAdminHttpPort = 0 });
        OptionsValidation.ValidateMcp(new McpOptions { LocalMcpHttpPort = 9082, LocalAdminHttpPort = 9083 });
    }

    [Fact]
    public void Nginx_RejectsInvalidForwardHost()
    {
        Assert.Throws<OptionsValidationException>(() =>
            OptionsValidation.ValidateNginx(new NginxOptions { ForwardHost = "bad host; value" }));

        OptionsValidation.ValidateNginx(new NginxOptions { ForwardHost = "host.docker.internal" });
        OptionsValidation.ValidateNginx(new NginxOptions { ForwardHost = "127.0.0.1" });
    }

    private static TrueNasOptions ValidOptions()
    {
        return new TrueNasOptions
        {
            Uri = "wss://nas.local/api/current",
            Username = "admin",
            ApiKey = "1-test-key"
        };
    }
}
