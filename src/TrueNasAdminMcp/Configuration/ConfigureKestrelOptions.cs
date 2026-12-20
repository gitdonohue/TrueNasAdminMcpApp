using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.Options;
using TrueNasAdminMcp.LetsEncrypt;

namespace TrueNasAdminMcp.Configuration;

public sealed class ConfigureKestrelOptions : IConfigureOptions<KestrelServerOptions>
{
    private readonly LetsEncryptCertificateRegistry _certificateRegistry;

    public ConfigureKestrelOptions(LetsEncryptCertificateRegistry certificateRegistry)
    {
        _certificateRegistry = certificateRegistry;
    }

    public void Configure(KestrelServerOptions options)
    {
        options.Limits.MaxRequestBodySize = 1024 * 1024;
        options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(15);
        options.ConfigureHttpsDefaults(https =>
            https.ServerCertificateSelector = (_, serverName) => _certificateRegistry.SelectCertificate(serverName));
    }
}
