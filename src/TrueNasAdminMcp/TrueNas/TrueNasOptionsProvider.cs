using Microsoft.Extensions.Options;
using TrueNasAdminMcp.Configuration;

namespace TrueNasAdminMcp.TrueNas;

public sealed class TrueNasOptionsProvider
{
    private readonly object _sync = new();
    private TrueNasOptions _current;
    private long _revision;

    public TrueNasOptionsProvider(IOptions<TrueNasOptions> options)
    {
        _current = options.Value.Clone();
    }

    public TrueNasOptions Current
    {
        get
        {
            lock (_sync)
            {
                return _current;
            }
        }
    }

    public (TrueNasOptions Options, long Revision) Snapshot()
    {
        lock (_sync)
        {
            return (_current, _revision);
        }
    }

    public void Update(TrueNasOptions options)
    {
        var updated = options.Clone();
        lock (_sync)
        {
            _current = updated;
            _revision++;
        }
    }
}
