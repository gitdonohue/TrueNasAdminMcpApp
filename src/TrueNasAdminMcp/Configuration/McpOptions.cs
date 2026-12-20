namespace TrueNasAdminMcp.Configuration;

public sealed class McpOptions
{
    public const string SectionName = "Mcp";

    public string BearerToken { get; set; } = string.Empty;

    public string BearerTokenFile { get; set; } = string.Empty;

    public string DataDirectory { get; set; } = "data";

    public int ActivityRetention { get; set; } = 5000;

    public bool AllowInsecureWebCookies { get; set; }
}
