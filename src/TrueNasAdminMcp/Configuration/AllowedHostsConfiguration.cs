using Microsoft.Extensions.Configuration;

namespace TrueNasAdminMcp.Configuration;

public static class AllowedHostsConfiguration
{
    public const string AdditionalSectionName = "AllowedHostsAdditional";

    public static string[] GetCombinedHosts(IConfiguration configuration)
    {
        var additionalHosts = configuration.GetSection(AdditionalSectionName)
            .GetChildren()
            .Select(section => section.Value?.Trim())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!);
        var configuredHosts = (configuration["AllowedHosts"] ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return additionalHosts
            .Concat(configuredHosts)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}
