namespace TrueNasAdminMcp.Configuration;

public sealed class McpOptions
{
    public const string SectionName = "Mcp";

    public string BearerToken { get; set; } = string.Empty;

    public string BearerTokenFile { get; set; } = string.Empty;

    public string AdminUsername { get; set; } = string.Empty;

    public string AdminPassword { get; set; } = string.Empty;

    public string AdminPasswordFile { get; set; } = string.Empty;

    public string DataDirectory { get; set; } = "data";

    public int ActivityRetention { get; set; } = 5000;

    public bool AllowInsecureWebCookies { get; set; }

    public int HttpPort { get; set; } = 8081;

    public int HttpsPort { get; set; } = 8443;

    public int LocalMcpHttpPort { get; set; } = 8082;

    public int LocalAdminHttpPort { get; set; } = 8083;

    public string PublicBaseUrl { get; set; } = string.Empty;
}
