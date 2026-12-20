namespace TrueNasAdminMcp.Configuration;

public sealed class McpOptions
{
    public const string SectionName = "Mcp";

    public string BearerToken { get; set; } = string.Empty;

    public string BearerTokenFile { get; set; } = string.Empty;
}
