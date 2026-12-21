using Microsoft.AspNetCore.HostFiltering;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace TrueNasAdminMcp.Security;

public sealed class AllowedHostsChangeTokenSource : IOptionsChangeTokenSource<HostFilteringOptions>
{
    private readonly AllowedHostsStore _store;

    public AllowedHostsChangeTokenSource(AllowedHostsStore store)
    {
        _store = store;
    }

    public string Name => Options.DefaultName;

    public IChangeToken GetChangeToken()
    {
        return _store.GetChangeToken();
    }
}
