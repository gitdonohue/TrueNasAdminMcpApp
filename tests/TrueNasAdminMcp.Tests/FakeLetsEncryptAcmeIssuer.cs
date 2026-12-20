using TrueNasAdminMcp.LetsEncrypt;

namespace TrueNasAdminMcp.Tests;

public sealed class FakeLetsEncryptAcmeIssuer : ILetsEncryptAcmeIssuer
{
    public int Calls { get; private set; }

    public string? LastDomain { get; private set; }

    public string? LastEmail { get; private set; }

    public Exception? Failure { get; set; }

    public Func<string, byte[]>? PfxFactory { get; set; }

    public int ExpiresInDays { get; set; } = 90;

    public Task<byte[]> IssuePfxAsync(string domain, string email, CancellationToken cancellationToken = default)
    {
        Calls++;
        LastDomain = domain;
        LastEmail = email;
        if (Failure is not null)
        {
            throw Failure;
        }

        var pfx = PfxFactory?.Invoke(domain) ?? TestCertificateFactory.CreatePfx(
            domain,
            domain,
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(ExpiresInDays));
        return Task.FromResult(pfx);
    }
}
