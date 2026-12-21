using TrueNasAdminMcp.Configuration;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class TrueNasEndpointTests
{
    [Theory]
    [InlineData("192.168.1.10", "wss://192.168.1.10/api/current")]
    [InlineData(" 192.168.1.10 ", "wss://192.168.1.10/api/current")]
    [InlineData("truenas.local", "wss://truenas.local/api/current")]
    [InlineData("192.168.1.10:8443", "wss://192.168.1.10:8443/api/current")]
    [InlineData("192.168.1.10/api/current", "wss://192.168.1.10/api/current")]
    [InlineData("https://nas.example.com", "wss://nas.example.com/api/current")]
    [InlineData("https://nas.example.com:8443/", "wss://nas.example.com:8443/api/current")]
    [InlineData("http://192.168.1.10", "wss://192.168.1.10/api/current")]
    [InlineData("wss://nas.example.com/custom/path", "wss://nas.example.com/custom/path")]
    [InlineData("ws://nas.example.com/api/current", "ws://nas.example.com/api/current")]
    [InlineData("2001:db8::10", "wss://[2001:db8::10]/api/current")]
    [InlineData("[2001:db8::10]:8443", "wss://[2001:db8::10]:8443/api/current")]
    public void TryBuildUri_BuildsWebSocketUriFromAddress(string input, string expected)
    {
        Assert.True(TrueNasEndpoint.TryBuildUri(input, out var uri, out var error), error);
        Assert.Null(error);
        Assert.Equal(expected, uri);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("192.168.1.10 192.168.1.11")]
    [InlineData("ftp://192.168.1.10")]
    [InlineData("https://user:secret@nas.example.com")]
    [InlineData("wss://nas.example.com/api/current?token=secret")]
    [InlineData("wss://nas.example.com/api/current#fragment")]
    public void TryBuildUri_RejectsInvalidAddress(string input)
    {
        Assert.False(TrueNasEndpoint.TryBuildUri(input, out var uri, out var error));
        Assert.Empty(uri);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Theory]
    [InlineData("192.168.1.10", "192.168.1.10")]
    [InlineData("[2001:db8::10]", "[2001:db8::10]")]
    [InlineData("::1", "[::1]")]
    [InlineData("truenas.local", null)]
    [InlineData("", null)]
    public void FormatIpLiteral_OnlyPrefillsIpAddresses(string input, string? expected)
    {
        Assert.Equal(expected, TrueNasEndpoint.FormatIpLiteral(input));
    }

    [Theory]
    [InlineData("wss://192.168.1.10/api/current", "192.168.1.10")]
    [InlineData("wss://192.168.1.10:8443/api/current", "192.168.1.10:8443")]
    [InlineData("wss://[2001:db8::10]/api/current", "[2001:db8::10]")]
    [InlineData("wss://[2001:db8::10]:8443/api/current", "[2001:db8::10]:8443")]
    [InlineData("not-a-uri", "")]
    public void FormatHostAddress_ReturnsAddressFromUri(string input, string expected)
    {
        Assert.Equal(expected, TrueNasEndpoint.FormatHostAddress(input));
    }
}
