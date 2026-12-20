using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace TrueNasAdminMcp.Configuration;

public static class FirstRunCertificate
{
    public static void EnsureConfigured(IConfiguration configuration)
    {
        var urls = configuration["ASPNETCORE_URLS"] ?? configuration["urls"] ?? string.Empty;
        if (!urls.Contains("https://", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrWhiteSpace(configuration["Kestrel:Certificates:Default:Path"]))
        {
            return;
        }

        var dataDirectory = configuration["Mcp:DataDirectory"] ?? "data";
        Directory.CreateDirectory(dataDirectory);
        var certificatePath = Path.Combine(dataDirectory, "untrusted-setup.pfx");
        if (!File.Exists(certificatePath))
        {
            CreateCertificate(certificatePath, configuration["AllowedHosts"] ?? string.Empty);
        }

        configuration["Kestrel:Certificates:Default:Path"] = certificatePath;
        configuration["Kestrel:Certificates:Default:Password"] = string.Empty;
    }

    private static void CreateCertificate(string path, string allowedHosts)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=TrueNAS Admin MCP (self-signed setup)",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));

        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddIpAddress(IPAddress.Loopback);
        names.AddIpAddress(IPAddress.IPv6Loopback);
        foreach (var host in allowedHosts.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (host == "*")
            {
                names.AddDnsName("*.local"); // Matches TrueNAS mDNS names such as truenas.local.
                continue;
            }

            if (host.StartsWith("CHANGE_ME", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (IPAddress.TryParse(host, out var address))
            {
                names.AddIpAddress(address);
            }
            else if (host.StartsWith("*.", StringComparison.Ordinal) && Uri.CheckHostName(host[2..]) == UriHostNameType.Dns)
            {
                names.AddDnsName(host);
            }
            else if (Uri.CheckHostName(host) == UriHostNameType.Dns)
            {
                names.AddDnsName(host);
            }
        }

        request.CertificateExtensions.Add(names.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        File.WriteAllBytes(path, certificate.Export(X509ContentType.Pfx));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        Console.WriteLine($"Created self-signed HTTPS setup certificate. SHA256 fingerprint: {certificate.GetCertHashString(HashAlgorithmName.SHA256)}");
        Console.WriteLine("Browsers will warn until you install a trusted PFX. Configure Kestrel:Certificates:Default:Path to replace it.");
    }
}
