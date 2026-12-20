using System.Text.RegularExpressions;

namespace TrueNasAdminMcp.TrueNas;

public static partial class TrueNasMethod
{
    private static readonly HashSet<string> AdditionalReadMethods = new(StringComparer.Ordinal)
    {
        "alert.list",
        "core.get_jobs",
        "core.get_methods",
        "core.get_services",
        "core.ping",
        "filesystem.stat",
        "filesystem.statfs",
        "filesystem.listdir",
        "network.general.summary",
        "reporting.realtime",
        "service.started",
        "service.started_or_enabled",
        "system.ready",
        "system.state",
        "system.version",
        "system.version_short"
    };

    private static readonly string[] ReadPrefixes =
    {
        "available", "choices", "config", "count", "details", "get", "has", "info",
        "is", "list", "query", "ready", "roles", "status", "summary", "supports", "version"
    };

    public static void Validate(string method)
    {
        if (method.Length > 128 || !MethodNameRegex().IsMatch(method))
        {
            throw new ArgumentException("The TrueNAS method name is invalid.", nameof(method));
        }
    }

    public static bool IsReadOnly(string method)
    {
        if (AdditionalReadMethods.Contains(method))
        {
            return true;
        }

        var leaf = method[(method.LastIndexOf('.') + 1)..];
        return ReadPrefixes.Any(prefix =>
            leaf.Equals(prefix, StringComparison.Ordinal) ||
            leaf.StartsWith(prefix + "_", StringComparison.Ordinal));
    }

    [GeneratedRegex("^[a-z][a-z0-9_]*(?:\\.[a-z][a-z0-9_]*)+$", RegexOptions.CultureInvariant)]
    private static partial Regex MethodNameRegex();
}
