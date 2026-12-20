namespace TrueNasAdminMcp.Tests;

public sealed class FirstRunHttpApplicationFactory : McpApplicationFactory
{
    public override bool UseFirstRunConfiguration => true;

    public override bool AllowInsecureWebCookies => false;
}
