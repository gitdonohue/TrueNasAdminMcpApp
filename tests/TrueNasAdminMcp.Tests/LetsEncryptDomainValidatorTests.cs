using TrueNasAdminMcp.LetsEncrypt;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class LetsEncryptDomainValidatorTests
{
    [Theory]
    [InlineData("MCP.Example.COM.", "mcp.example.com")]
    [InlineData("nas.example.com", "nas.example.com")]
    public void NormalizeDomain_AcceptsPublicDnsNames(string input, string expected)
    {
        Assert.Equal(expected, LetsEncryptDomainValidator.NormalizeDomain(input));
    }

    [Theory]
    [InlineData("")]
    [InlineData("truenas.local")]
    [InlineData("nas.internal")]
    [InlineData("localhost")]
    [InlineData("192.168.1.10")]
    [InlineData("*.example.com")]
    [InlineData("not a domain")]
    [InlineData("-bad.example.com")]
    public void NormalizeDomain_RejectsUnsupportedNames(string input)
    {
        Assert.Throws<ArgumentException>(() => LetsEncryptDomainValidator.NormalizeDomain(input));
    }

    [Theory]
    [InlineData("Admin@Example.com", "admin@example.com")]
    [InlineData("ops@sub.example.com", "ops@sub.example.com")]
    public void NormalizeEmail_AcceptsAddresses(string input, string expected)
    {
        Assert.Equal(expected, LetsEncryptDomainValidator.NormalizeEmail(input));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-an-email")]
    [InlineData("Name <admin@example.com>")]
    [InlineData("admin@localhost")]
    public void NormalizeEmail_RejectsInvalidAddresses(string input)
    {
        Assert.Throws<ArgumentException>(() => LetsEncryptDomainValidator.NormalizeEmail(input));
    }
}
