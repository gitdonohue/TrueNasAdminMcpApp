using System.Security.Cryptography.X509Certificates;
using Certes;
using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;

namespace TrueNasAdminMcp.LetsEncrypt;

public sealed record LetsEncryptStatus(
    string RequestedDomain,
    string Email,
    string? ActiveDomain,
    bool HasActiveCertificate,
    DateTimeOffset? CertificateNotBeforeUtc,
    DateTimeOffset? CertificateNotAfterUtc,
    string? CertificateThumbprint,
    string? LastError,
    DateTimeOffset? LastAttemptUtc,
    DateTimeOffset? LastSuccessUtc,
    bool IsBusy);

public interface ILetsEncryptService
{
    LetsEncryptStatus GetStatus();

    Task<LetsEncryptStatus> RequestCertificateAsync(string? domain, string? email, bool agreedToTerms, CancellationToken cancellationToken = default);

    Task RenewIfNeededAsync(CancellationToken cancellationToken = default);
}

public sealed class LetsEncryptCertificateService : ILetsEncryptService, IDisposable
{
    private readonly LetsEncryptStore _store;
    private readonly LetsEncryptCertificateRegistry _registry;
    private readonly ILetsEncryptAcmeIssuer _issuer;
    private readonly LetsEncryptOptions _options;
    private readonly ILogger<LetsEncryptCertificateService> _logger;
    private readonly SemaphoreSlim _issueLock = new(1, 1);
    private volatile bool _busy;

    public LetsEncryptCertificateService(
        LetsEncryptStore store,
        LetsEncryptCertificateRegistry registry,
        ILetsEncryptAcmeIssuer issuer,
        IOptions<LetsEncryptOptions> options,
        ILogger<LetsEncryptCertificateService> logger)
    {
        _store = store;
        _registry = registry;
        _issuer = issuer;
        _options = options.Value;
        _logger = logger;
    }

    public LetsEncryptStatus GetStatus()
    {
        var settings = _store.GetSettings();
        var active = _registry.GetActiveCertificateInfo();
        return new LetsEncryptStatus(
            settings.RequestedDomain,
            settings.Email,
            active?.Domain,
            active is not null,
            active?.NotBeforeUtc,
            active?.NotAfterUtc,
            active?.Thumbprint,
            settings.LastError,
            settings.LastAttemptUtc,
            settings.LastSuccessUtc,
            _busy);
    }

    public async Task<LetsEncryptStatus> RequestCertificateAsync(string? domain, string? email, bool agreedToTerms, CancellationToken cancellationToken = default)
    {
        var normalizedDomain = LetsEncryptDomainValidator.NormalizeDomain(domain);
        var normalizedEmail = LetsEncryptDomainValidator.NormalizeEmail(email);
        if (!agreedToTerms)
        {
            throw new InvalidOperationException("You must agree to the Let's Encrypt Subscriber Agreement before requesting a certificate.");
        }

        if (!await _issueLock.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("A Let's Encrypt certificate request is already in progress. Wait for it to finish before trying again.");
        }

        _busy = true;
        try
        {
            return await IssueCoreAsync(normalizedDomain, normalizedEmail, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _busy = false;
            _issueLock.Release();
        }
    }

    public async Task RenewIfNeededAsync(CancellationToken cancellationToken = default)
    {
        var settings = _store.GetSettings();
        var active = _registry.GetActiveCertificateInfo();
        var domainToRenew = active?.Domain ?? settings.ActiveDomain;
        if (string.IsNullOrWhiteSpace(domainToRenew) ||
            (active is not null && active.NotAfterUtc > DateTimeOffset.UtcNow.AddDays(_options.RenewalDaysBeforeExpiry)))
        {
            return;
        }

        string domain;
        string email;
        try
        {
            domain = LetsEncryptDomainValidator.NormalizeDomain(domainToRenew);
            email = LetsEncryptDomainValidator.NormalizeEmail(settings.Email);
        }
        catch (ArgumentException exception)
        {
            _logger.LogWarning(exception, "Skipping Let's Encrypt renewal because the saved domain or email is invalid.");
            return;
        }

        if (!await _issueLock.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        _busy = true;
        try
        {
            _logger.LogInformation("Renewing Let's Encrypt certificate for {Domain}, expiring {ExpiresUtc}.", domain, active?.NotAfterUtc);
            await IssueCoreAsync(domain, email, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(exception, "Let's Encrypt renewal failed for {Domain}; the existing certificate remains active until it expires or a later renewal succeeds.", domain);
        }
        finally
        {
            _busy = false;
            _issueLock.Release();
        }
    }

    public void Dispose()
    {
        _issueLock.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task<LetsEncryptStatus> IssueCoreAsync(string domain, string email, CancellationToken cancellationToken)
    {
        var settings = _store.GetSettings();
        settings.RequestedDomain = domain;
        settings.Email = email;
        settings.LastAttemptUtc = DateTimeOffset.UtcNow;
        settings.LastError = null;
        _store.SaveSettings(settings);

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            var pfx = await _issuer.IssuePfxAsync(domain, email, timeout.Token).ConfigureAwait(false);
            var certificate = X509CertificateLoader.LoadPkcs12(pfx, string.Empty);
            if (!certificate.HasPrivateKey)
            {
                certificate.Dispose();
                throw new InvalidOperationException("The certificate issued by Let's Encrypt does not contain a private key.");
            }

            _store.SaveCertificatePfx(pfx);
            if (!_registry.UpdateIssuedCertificate(domain, certificate))
            {
                certificate.Dispose();
                throw new InvalidOperationException($"The certificate issued by Let's Encrypt does not cover '{domain}'.");
            }

            settings.ActiveDomain = domain;
            settings.LastSuccessUtc = DateTimeOffset.UtcNow;
            settings.LastError = null;
            _store.SaveSettings(settings);
            _logger.LogInformation("Let's Encrypt certificate issued for {Domain} using {DirectoryUri}.", domain, _options.DirectoryUri);
            return GetStatus();
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            settings.LastError = FormatError(exception);
            _store.SaveSettings(settings);
            _logger.LogWarning(exception, "Let's Encrypt certificate request failed for {Domain}.", domain);
            throw new InvalidOperationException(settings.LastError, exception);
        }
    }

    private static string FormatError(Exception exception)
    {
        var message = exception switch
        {
            AcmeRequestException request when request.Error is not null =>
                request.Error.Detail ?? request.Error.Type ?? request.Message,
            AcmeException => exception.Message,
            TimeoutException => exception.Message,
            OperationCanceledException => "The Let's Encrypt request timed out before validation completed.",
            HttpRequestException => $"Could not reach the ACME directory or validation service: {exception.Message}",
            _ => exception.Message
        };
        message = message.Trim();
        return message.Length <= 1200 ? message : message[..1200];
    }
}
