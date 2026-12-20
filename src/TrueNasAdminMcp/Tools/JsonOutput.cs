using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using TrueNasAdminMcp.Configuration;

namespace TrueNasAdminMcp.Tools;

public static class JsonOutput
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string Format(JsonElement value, TrueNasOptions options)
    {
        var node = JsonNode.Parse(value.GetRawText());
        if (options.RedactSecrets)
        {
            Redact(node);
        }

        var json = node?.ToJsonString(SerializerOptions) ?? "null";
        if (json.Length <= options.MaxResultCharacters)
        {
            return json;
        }

        return JsonSerializer.Serialize(new
        {
            error = "The TrueNAS result exceeded MaxResultCharacters. Repeat the query with filters, select fields, or a smaller limit.",
            truncated = true,
            originalCharacters = json.Length,
            preview = json[..options.MaxResultCharacters]
        }, SerializerOptions);
    }

    public static void Redact(JsonNode? node)
    {
        if (node is JsonArray array)
        {
            foreach (var child in array)
            {
                Redact(child);
            }

            return;
        }

        if (node is not JsonObject jsonObject)
        {
            return;
        }

        foreach (var property in jsonObject.ToList())
        {
            if (IsSensitive(property.Key))
            {
                jsonObject[property.Key] = "[REDACTED]";
            }
            else
            {
                Redact(property.Value);
            }
        }
    }

    private static bool IsSensitive(string propertyName)
    {
        var normalized = propertyName.Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .ToUpperInvariant();

        return normalized.Contains("PASSWORD", StringComparison.Ordinal) ||
            normalized.Contains("PASSPHRASE", StringComparison.Ordinal) ||
            normalized.Contains("SECRET", StringComparison.Ordinal) ||
            normalized.Contains("PRIVATEKEY", StringComparison.Ordinal) ||
            normalized.Contains("APIKEY", StringComparison.Ordinal) ||
            normalized.Contains("ACCESSTOKEN", StringComparison.Ordinal) ||
            normalized.Contains("REFRESHTOKEN", StringComparison.Ordinal) ||
            normalized.Contains("AUTHTOKEN", StringComparison.Ordinal) ||
            normalized.Contains("SERVICEACCOUNTCREDENTIALS", StringComparison.Ordinal) ||
            normalized is "TOKEN" or "UNIXHASH" or "SMBHASH" or "ENCRYPTIONKEY" or "RECOVERYKEY" or "PRIVATE" or "KEYMATERIAL" or
                "PASS" or "KEY" or "BINDPW" or "SECRETKEY" or "ACCESSKEY" or "SESSIONKEY" or "ENCRYPTIONPASSWORD";
    }
}
