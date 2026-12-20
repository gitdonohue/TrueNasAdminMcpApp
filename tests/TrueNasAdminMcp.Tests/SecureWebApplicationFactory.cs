namespace TrueNasAdminMcp.Tests;

public sealed class SecureWebApplicationFactory : McpApplicationFactory
{
    public override bool AllowInsecureWebCookies => false;
}
