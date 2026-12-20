namespace TrueNasAdminMcp.Security;

public static class ApiKeyRoles
{
    public const string McpClient = "McpClient";
    public const string Administrator = "Administrator";

    public static bool IsValid(string role)
    {
        return role is McpClient or Administrator;
    }
}

public sealed class ApiKeyRecord
{
    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Prefix { get; set; } = string.Empty;

    public string TokenHash { get; set; } = string.Empty;

    public string Role { get; set; } = ApiKeyRoles.McpClient;

    public DateTimeOffset CreatedUtc { get; set; }

    public DateTimeOffset? ExpiresUtc { get; set; }

    public DateTimeOffset? LastUsedUtc { get; set; }

    public DateTimeOffset? RevokedUtc { get; set; }
}

public sealed record ValidatedApiKey(string Id, string Name, string Role);

public sealed record CreatedApiKey(ApiKeyRecord Record, string Token);

public interface IApiKeyService
{
    IReadOnlyList<ApiKeyRecord> GetKeys();

    Task<ValidatedApiKey?> ValidateAsync(string token, CancellationToken cancellationToken = default);

    Task<CreatedApiKey> CreateAsync(string name, string role, int? expiresInDays, CancellationToken cancellationToken = default);

    Task<bool> RevokeAsync(Guid id, CancellationToken cancellationToken = default);
}
