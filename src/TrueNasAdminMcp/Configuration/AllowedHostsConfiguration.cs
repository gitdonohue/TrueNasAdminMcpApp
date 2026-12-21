using Microsoft.Extensions.Configuration;

namespace TrueNasAdminMcp.Configuration;

public static class AllowedHostsConfiguration
{
    public const string AdditionalSectionName = "AllowedHostsAdditional";

    public static string[] GetConfiguredHosts(IConfiguration configuration)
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

    public static string[] GetCombinedHosts(IConfiguration configuration, IEnumerable<string>? runtimeHosts = null)
    {
        var configuredHosts = GetConfiguredHosts(configuration);
        if (runtimeHosts is null)
        {
            return configuredHosts;
        }

        return configuredHosts
            .Concat(runtimeHosts.Select(host => host.Trim()).Where(host => host.Length > 0))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}
