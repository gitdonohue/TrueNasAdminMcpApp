namespace TrueNasAdminMcp.Configuration;

public sealed class TrueNasOptions
{
    public const string SectionName = "TrueNas";

    public string Uri { get; set; } = "wss://localhost/api/current";

    public string Username { get; set; } = string.Empty;

    public string ApiKey { get; set; } = string.Empty;

    public string ApiKeyFile { get; set; } = string.Empty;

    public bool AllowInsecureTransport { get; set; }

    public bool AllowInsecureCertificate { get; set; }

    public string CertificateAuthorityPath { get; set; } = string.Empty;

    public bool ReadOnly { get; set; }

    public bool RequireConfirmationForWrites { get; set; } = true;

    public bool RedactSecrets { get; set; } = true;

    public int ConnectTimeoutSeconds { get; set; } = 15;

    public int RequestTimeoutSeconds { get; set; } = 120;

    public int MaxMessageBytes { get; set; } = 10 * 1024 * 1024;

    public int MaxQueryResults { get; set; } = 200;

    public int MaxResultCharacters { get; set; } = 250_000;

    public TrueNasOptions Clone() => (TrueNasOptions)MemberwiseClone();
}
