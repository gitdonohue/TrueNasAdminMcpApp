using System.Collections.Concurrent;
using TrueNasAdminMcp.Security;

namespace TrueNasAdminMcp.Tests;

public sealed record PasswordAuthAttempt(string Username, string Password);

public sealed record ApiKeyAuthAttempt(string ApiKey, string? Username);

public sealed class FakeTrueNasAdminAuthenticator : ITrueNasAdminAuthenticator
{
    private readonly ConcurrentQueue<PasswordAuthAttempt> _passwordAttempts = new();
    private readonly ConcurrentQueue<ApiKeyAuthAttempt> _apiKeyAttempts = new();

    public Func<string, string, TrueNasAdminAuthResult>? PasswordHandler { get; set; }

    public Func<string, string?, TrueNasAdminAuthResult>? ApiKeyHandler { get; set; }

    public IReadOnlyList<PasswordAuthAttempt> PasswordAttempts => _passwordAttempts.ToArray();

    public IReadOnlyList<ApiKeyAuthAttempt> ApiKeyAttempts => _apiKeyAttempts.ToArray();

    public Task<TrueNasAdminAuthResult> AuthenticateWithPasswordAsync(
        string username,
        string password,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _passwordAttempts.Enqueue(new PasswordAuthAttempt(username, password));
        return Task.FromResult(
            PasswordHandler?.Invoke(username, password) ??
            TrueNasAdminAuthResult.Failure(TrueNasAdminAuthOutcome.InvalidCredentials));
    }

    public Task<TrueNasAdminAuthResult> AuthenticateWithApiKeyAsync(
        string apiKey,
        string? username = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _apiKeyAttempts.Enqueue(new ApiKeyAuthAttempt(apiKey, username));
        return Task.FromResult(
            ApiKeyHandler?.Invoke(apiKey, username) ??
            TrueNasAdminAuthResult.Failure(TrueNasAdminAuthOutcome.InvalidCredentials));
    }
}
