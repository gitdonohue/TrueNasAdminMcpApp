using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace TrueNasAdminMcp.Tests;

public sealed class DataProtectionPersistenceTests
{
    [Fact]
    public void KeyRing_PersistsAcrossFactoryRestartInDataDirectory()
    {
        var dataDirectory = Path.Combine(
            Path.GetTempPath(),
            "truenas-admin-mcp-tests",
            Guid.NewGuid().ToString("N"));
        try
        {
            string protectedValue;
            using (var first = new SharedDirectoryApplicationFactory(dataDirectory))
            {
                var provider = first.Services.GetRequiredService<IDataProtectionProvider>();
                protectedValue = provider.CreateProtector("restart-test").Protect("still-valid");
                var keysDirectory = Path.Combine(dataDirectory, "dataprotection-keys");
                Assert.True(Directory.Exists(keysDirectory));
                Assert.NotEmpty(Directory.GetFiles(keysDirectory, "*.xml"));
            }

            using (var second = new SharedDirectoryApplicationFactory(dataDirectory))
            {
                var provider = second.Services.GetRequiredService<IDataProtectionProvider>();
                Assert.Equal("still-valid", provider.CreateProtector("restart-test").Unprotect(protectedValue));
            }
        }
        finally
        {
            try
            {
                Directory.Delete(dataDirectory, true);
            }
            catch (DirectoryNotFoundException)
            {
                // The test never created the directory.
            }
        }
    }

    private sealed class SharedDirectoryApplicationFactory : McpApplicationFactory
    {
        private readonly string _dataDirectory;

        public SharedDirectoryApplicationFactory(string dataDirectory)
        {
            _dataDirectory = dataDirectory;
        }

        public override string DataDirectory => _dataDirectory;

        protected override bool DeleteDataDirectoryOnDispose => false;
    }
}
