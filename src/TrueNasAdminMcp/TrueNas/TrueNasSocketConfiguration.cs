using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using TrueNasAdminMcp.Configuration;

namespace TrueNasAdminMcp.TrueNas;

internal static class TrueNasSocketConfiguration
{
    internal const string DefaultSniHost = "truenas.local";

    public static async Task<ClientWebSocket> ConnectAsync(
        TrueNasOptions options,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var uri = new Uri(options.Uri);
        var socket = CreateSocket(options, logger);
        try
        {
            await socket.ConnectAsync(uri, cancellationToken).ConfigureAwait(false);
            return socket;
        }
        catch (Exception exception) when (ShouldRetryUsingSniHost(uri, exception))
        {
            socket.Dispose();
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        if (!IPAddress.TryParse(uri.Host.Trim('[', ']'), out var address))
        {
            throw new InvalidOperationException("The TrueNAS URI host is not reachable.");
        }

        var fallbackUri = new UriBuilder(uri) { Host = DefaultSniHost }.Uri;
        logger.LogInformation(
            "TrueNAS rejected the TLS handshake for IP address {Host} without a recognized SNI name; retrying {SniHost} against the same address.",
            uri.Host,
            DefaultSniHost);
        var fallback = new ClientWebSocket();
        using var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (_, token) =>
            {
                var tcp = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await tcp.ConnectAsync(new IPEndPoint(address, uri.Port), token).ConfigureAwait(false);
                    return new NetworkStream(tcp, ownsSocket: true);
                }
                catch
                {
                    tcp.Dispose();
                    throw;
                }
            }
        };
        handler.SslOptions.RemoteCertificateValidationCallback = CreateCertificateValidationCallback(options, logger);
        using var invoker = new HttpMessageInvoker(handler);
        try
        {
            await fallback.ConnectAsync(fallbackUri, invoker, cancellationToken).ConfigureAwait(false);
            return fallback;
        }
        catch
        {
            fallback.Dispose();
            throw;
        }
    }

    private static ClientWebSocket CreateSocket(TrueNasOptions options, ILogger logger)
    {
        var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(10);
        ConfigureTls(socket.Options, options, logger);
        return socket;
    }

    private static bool ShouldRetryUsingSniHost(Uri uri, Exception exception)
    {
        if (!IPAddress.TryParse(uri.Host.Trim('[', ']'), out _))
        {
            return false;
        }

        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current.Message.Contains("unrecognized name", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static void ConfigureTls(ClientWebSocketOptions socketOptions, TrueNasOptions options, ILogger logger)
    {
        socketOptions.RemoteCertificateValidationCallback = CreateCertificateValidationCallback(options, logger);
    }

    private static RemoteCertificateValidationCallback? CreateCertificateValidationCallback(TrueNasOptions options, ILogger logger)
    {
        if (options.AllowInsecureCertificate)
        {
            logger.LogWarning("TLS certificate validation is disabled for the TrueNAS connection. Use a trusted CA certificate in production.");
#pragma warning disable CA5359 // Explicit opt-in for home-lab self-signed certificates; validation is on by default.
            return static (_, _, _, _) => true;
#pragma warning restore CA5359
        }

        if (string.IsNullOrWhiteSpace(options.CertificateAuthorityPath))
        {
            return null;
        }

        var authority = X509Certificate2.CreateFromPem(File.ReadAllText(options.CertificateAuthorityPath));
        return (_, certificate, _, errors) =>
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
        return $"Unable to connect to TrueNAS at {uri.Scheme}://{uri.Host}:{uri.Port}{uri.AbsolutePath}: {exception.Message}. {hint} Update the TrueNAS IP address under \"Can't reach TrueNAS?\" on the sign-in page or in configuration.";
    }
}
