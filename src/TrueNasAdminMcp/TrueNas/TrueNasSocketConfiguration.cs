using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using TrueNasAdminMcp.Configuration;

namespace TrueNasAdminMcp.TrueNas;

internal static class TrueNasSocketConfiguration
{
    public static void ConfigureTls(ClientWebSocketOptions socketOptions, TrueNasOptions options, ILogger logger)
    {
        if (options.AllowInsecureCertificate)
        {
            logger.LogWarning("TLS certificate validation is disabled for the TrueNAS connection. Use a trusted CA certificate in production.");
#pragma warning disable CA5359 // Explicit opt-in for home-lab self-signed certificates; validation is on by default.
            socketOptions.RemoteCertificateValidationCallback = static (_, _, _, _) => true;
#pragma warning restore CA5359
            return;
        }

        if (string.IsNullOrWhiteSpace(options.CertificateAuthorityPath))
        {
            return;
        }

        var authority = X509Certificate2.CreateFromPem(File.ReadAllText(options.CertificateAuthorityPath));
        socketOptions.RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
        {
            if (certificate is null || (errors & SslPolicyErrors.RemoteCertificateNameMismatch) != 0)
            {
                return false;
            }

            using var chain = new X509Chain();
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(authority);
            using var serverCertificate = X509CertificateLoader.LoadCertificate(certificate.Export(X509ContentType.Cert));
            return chain.Build(serverCertificate);
        };
    }

    public static string BuildConnectionErrorMessage(string uriText, WebSocketException exception)
    {
        var uri = new Uri(uriText);
        var hint = uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            ? "Docker containers cannot resolve mDNS .local names unless the container maps them to the NAS host; use the NAS's LAN IP or a hostname that resolves inside the container."
            : "Verify that the hostname resolves from inside the app container and the TrueNAS WebSocket API is reachable.";
        return $"Unable to connect to TrueNAS at {uri.Scheme}://{uri.Host}:{uri.Port}{uri.AbsolutePath}: {exception.Message}. {hint} Update the connection under Access keys > TrueNAS connection.";
    }
}
