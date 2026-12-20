namespace TrueNasAdminMcp.Tests;

public sealed class FirstRunApplicationFactory : McpApplicationFactory
{
    public override bool UseFirstRunConfiguration => true;
}
