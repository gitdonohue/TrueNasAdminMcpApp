using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TrueNasAdminMcp.LetsEncrypt;

namespace TrueNasAdminMcp.Tests;

public sealed class FakeAcmeApplicationFactory : McpApplicationFactory
{
    public FakeLetsEncryptAcmeIssuer Issuer { get; } = new();

    public override void ConfigureTestServices(IServiceCollection services)
    {
        services.RemoveAll<ILetsEncryptAcmeIssuer>();
        services.AddSingleton<ILetsEncryptAcmeIssuer>(Issuer);
    }
}
