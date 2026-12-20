using System.Collections.Concurrent;

namespace TrueNasAdminMcp.LetsEncrypt;

public sealed class LetsEncryptChallengeStore
{
    private readonly ConcurrentDictionary<string, string> _challenges = new(StringComparer.Ordinal);

    public void Publish(string token, string keyAuthorization)
    {
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(keyAuthorization))
        {
            throw new ArgumentException("The ACME challenge token and key authorization are required.", nameof(token));
        }

        _challenges[token] = keyAuthorization;
    }

    public void Remove(string token)
    {
        _challenges.TryRemove(token, out _);
    }

    public bool TryGetValue(string token, out string keyAuthorization)
    {
        return _challenges.TryGetValue(token, out keyAuthorization!);
    }
}
