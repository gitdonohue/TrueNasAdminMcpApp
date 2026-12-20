using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;

namespace TrueNasAdminMcp.LetsEncrypt;

public sealed class LetsEncryptRenewalService : BackgroundService
{
    private readonly ILetsEncryptService _certificates;
    private readonly LetsEncryptOptions _options;
    private readonly ILogger<LetsEncryptRenewalService> _logger;

    public LetsEncryptRenewalService(
        ILetsEncryptService certificates,
        IOptions<LetsEncryptOptions> options,
        ILogger<LetsEncryptRenewalService> logger)
    {
        _certificates = certificates;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken).ConfigureAwait(false);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await _certificates.RenewIfNeededAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception)
                {
                    _logger.LogWarning(exception, "Let's Encrypt renewal check failed.");
                }

                await Task.Delay(TimeSpan.FromHours(_options.RenewalCheckHours), stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal host shutdown.
        }
    }
}
