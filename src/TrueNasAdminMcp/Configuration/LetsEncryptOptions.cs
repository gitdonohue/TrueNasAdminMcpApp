namespace TrueNasAdminMcp.Configuration;

public sealed class LetsEncryptOptions
{
    public const string SectionName = "LetsEncrypt";

    public string DirectoryUri { get; set; } = "https://acme-v02.api.letsencrypt.org/directory";

    public int RenewalDaysBeforeExpiry { get; set; } = 30;

    public int RenewalCheckHours { get; set; } = 12;
}
