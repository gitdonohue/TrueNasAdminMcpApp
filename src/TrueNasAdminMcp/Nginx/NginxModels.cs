namespace TrueNasAdminMcp.Nginx;

public sealed record NginxCustomLocation(
    string Path,
    string ForwardScheme,
    string ForwardHost,
    int ForwardPort,
    string ForwardPath,
    string AdvancedConfig);

public sealed record NginxProxyHost(
    int Id,
    IReadOnlyList<string> DomainNames,
    string ForwardScheme,
    string ForwardHost,
    int ForwardPort,
    int CertificateId,
    bool SslForced,
    bool? NginxOnline,
    string? NginxError,
    IReadOnlyList<string> LocationPaths)
{
    public string PrimaryDomain => DomainNames.Count > 0 ? DomainNames[0] : string.Empty;

    public string ExternalScheme => CertificateId > 0 || SslForced ? "https" : "http";
}

public sealed class NginxProxyManagerException : Exception
{
    public NginxProxyManagerException(string message)
        : base(message)
    {
    }

    public NginxProxyManagerException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public sealed record NginxDetectionResult(
    bool IsRunning,
    string? Name,
    string? SuggestedUrl,
    string? ErrorMessage);
