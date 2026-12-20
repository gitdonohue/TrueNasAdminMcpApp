using System.Text.Json;
using TrueNasAdminMcp.Configuration;
using TrueNasAdminMcp.Tools;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class JsonOutputTests
{
    [Fact]
    public void Format_RedactsNestedSecretsWithoutRemovingOrdinaryValues()
    {
        var input = JsonElement.Parse("""
            {
              "name": "tank/data",
              "password": "visible-password",
              "nested": {
                "api_key": "visible-key",
                "privateKey": "visible-private-key",
                "token": "visible-token",
                "safe": 42
              },
              "items": [{ "unixhash": "visible-hash" }]
            }
            """);

        var result = JsonOutput.Format(input, new TrueNasOptions());

        Assert.DoesNotContain("visible-", result, StringComparison.Ordinal);
        Assert.Contains("tank/data", result, StringComparison.Ordinal);
        Assert.Contains("42", result, StringComparison.Ordinal);
        Assert.True(result.Split("[REDACTED]").Length >= 5);
    }

    [Fact]
    public void Format_RedactsTrueNasCredentialFieldsAndApiKeys()
    {
        var input = JsonElement.Parse("""
            {
              "attributes": {
                "pass": "ftp-password",
                "key": "swift-key",
                "service_account_credentials": "{\"private_key\":\"google-key\"}",
                "bindpw": "ldap-password"
              },
              "created": {
                "id": 7,
                "key": "7-raw-api-key"
              }
            }
            """);

        var result = JsonOutput.Format(input, new TrueNasOptions());

        Assert.DoesNotContain("ftp-password", result, StringComparison.Ordinal);
        Assert.DoesNotContain("swift-key", result, StringComparison.Ordinal);
        Assert.DoesNotContain("google-key", result, StringComparison.Ordinal);
        Assert.DoesNotContain("ldap-password", result, StringComparison.Ordinal);
        Assert.DoesNotContain("7-raw-api-key", result, StringComparison.Ordinal);
        Assert.Contains("\"id\": 7", result, StringComparison.Ordinal);
    }

    [Fact]
    public void Format_TruncatesOversizedResults()
    {
        var input = JsonElement.Parse("{\"value\":\"" + new string('x', 3000) + "\"}");

        var result = JsonOutput.Format(input, new TrueNasOptions { MaxResultCharacters = 1024 });

        Assert.Contains("\"truncated\": true", result, StringComparison.Ordinal);
        Assert.Contains("Repeat the query", result, StringComparison.Ordinal);
    }
}
