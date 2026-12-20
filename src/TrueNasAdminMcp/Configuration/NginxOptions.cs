namespace TrueNasAdminMcp.Configuration;

public sealed class NginxOptions
{
    public const string SectionName = "Nginx";

    public string ForwardHost { get; set; } = "127.0.0.1";
}
