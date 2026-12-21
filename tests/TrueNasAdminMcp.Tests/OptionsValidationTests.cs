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
