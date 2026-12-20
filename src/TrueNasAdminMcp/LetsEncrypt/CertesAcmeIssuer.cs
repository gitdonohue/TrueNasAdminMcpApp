using Certes;
using Certes.Acme;
using Certes.Acme.Resource;
using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;

namespace TrueNasAdminMcp.LetsEncrypt;

public interface ILetsEncryptAcmeIssuer
{
    Task<byte[]> IssuePfxAsync(string domain, string email, CancellationToken cancellationToken = default);
}

public sealed class CertesAcmeIssuer : ILetsEncryptAcmeIssuer
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly LetsEncryptStore _store;
    private readonly LetsEncryptChallengeStore _challenges;
    private readonly LetsEncryptOptions _options;
    private readonly ILogger<CertesAcmeIssuer> _logger;

    public CertesAcmeIssuer(
        IHttpClientFactory httpClientFactory,
        LetsEncryptStore store,
        LetsEncryptChallengeStore challenges,
        IOptions<LetsEncryptOptions> options,
        ILogger<CertesAcmeIssuer> logger)
    {
        _httpClientFactory = httpClientFactory;
        _store = store;
        _challenges = challenges;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<byte[]> IssuePfxAsync(string domain, string email, CancellationToken cancellationToken = default)
    {
        var directoryUri = new Uri(_options.DirectoryUri);
        using var httpClient = _httpClientFactory.CreateClient("acme");
        var acmeHttpClient = new AcmeHttpClient(directoryUri, httpClient);
        IKey? accountKey = null;
        var existingAccountKey = _store.ReadAccountKeyPem();
        if (!string.IsNullOrWhiteSpace(existingAccountKey))
        {
            try
            {
                accountKey = KeyFactory.FromPem(existingAccountKey);
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "Ignoring an unreadable saved Let's Encrypt account key; a new account key will be created.");
            }
        }

        var acme = new AcmeContext(directoryUri, accountKey, acmeHttpClient);
        await acme.NewAccount(email, true).WaitAsync(cancellationToken).ConfigureAwait(false);
        _store.SaveAccountKeyPem(acme.AccountKey.ToPem());
        _logger.LogInformation("Let's Encrypt account ready; requesting certificate order for {Domain} via {DirectoryUri}.", domain, directoryUri);

        var order = await acme.NewOrder(new[] { domain }).WaitAsync(cancellationToken).ConfigureAwait(false);
        var authorizations = (await order.Authorizations().WaitAsync(cancellationToken).ConfigureAwait(false)).ToList();
        if (authorizations.Count == 0)
        {
            throw new InvalidOperationException("Let's Encrypt did not return any domain authorizations for this order.");
        }

        var publishedTokens = new List<string>();
        var challenges = new List<(IAuthorizationContext Authorization, IChallengeContext Challenge)>();
        try
        {
            foreach (var authorization in authorizations)
            {
                var httpChallenge = await authorization.Http().WaitAsync(cancellationToken).ConfigureAwait(false);
                if (httpChallenge is null || string.IsNullOrWhiteSpace(httpChallenge.Token))
                {
                    throw new InvalidOperationException($"Let's Encrypt did not offer an HTTP-01 challenge for '{domain}'.");
                }

                _challenges.Publish(httpChallenge.Token, httpChallenge.KeyAuthz);
                publishedTokens.Add(httpChallenge.Token);
                challenges.Add((authorization, httpChallenge));
            }

            foreach (var (_, challenge) in challenges)
            {
                await challenge.Validate().WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            foreach (var (authorization, _) in challenges)
            {
                await WaitForAuthorizationAsync(authorization, domain, cancellationToken).ConfigureAwait(false);
            }

            var certificateKey = KeyFactory.NewKey(KeyAlgorithm.ES256);
            var certificateChain = await order
                .Generate(new CsrInfo { CommonName = domain }, certificateKey)
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);
            return certificateChain.ToPfx(certificateKey).Build("truenas-admin-mcp", string.Empty);
        }
        finally
        {
            foreach (var token in publishedTokens)
            {
                _challenges.Remove(token);
            }
        }
    }

    private static async Task WaitForAuthorizationAsync(IAuthorizationContext authorization, string domain, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(90);
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var resource = await authorization.Resource().WaitAsync(cancellationToken).ConfigureAwait(false);
            if (resource.Status == AuthorizationStatus.Valid)
            {
                return;
            }

            if (resource.Status == AuthorizationStatus.Invalid)
            {
                var challenge = resource.Challenges?.FirstOrDefault(candidate => candidate.Type == ChallengeTypes.Http01);
                var detail = challenge?.Error?.Detail ?? challenge?.Error?.Type ?? "Let's Encrypt rejected the challenge.";
                throw new InvalidOperationException($"Let's Encrypt HTTP-01 validation failed for '{domain}': {detail}");
            }

            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
        }

        throw new TimeoutException($"Timed out waiting for Let's Encrypt to validate '{domain}'.");
    }
}
