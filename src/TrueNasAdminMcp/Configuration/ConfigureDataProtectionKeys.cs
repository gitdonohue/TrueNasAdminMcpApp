using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Extensions.Options;

namespace TrueNasAdminMcp.Configuration;

public sealed class ConfigureDataProtectionKeys : IConfigureOptions<KeyManagementOptions>
{
    private readonly IOptions<McpOptions> _mcpOptions;
    private readonly ILoggerFactory _loggerFactory;

    public ConfigureDataProtectionKeys(IOptions<McpOptions> mcpOptions, ILoggerFactory loggerFactory)
    {
        _mcpOptions = mcpOptions;
        _loggerFactory = loggerFactory;
    }

    public void Configure(KeyManagementOptions options)
    {
        var directory = Path.Combine(_mcpOptions.Value.DataDirectory, "dataprotection-keys");
        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        options.XmlRepository = new FileSystemXmlRepository(new DirectoryInfo(directory), _loggerFactory);
    }
}
