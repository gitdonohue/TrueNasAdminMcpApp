using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace TrueNasAdminMcp.Security;

/// <summary>
/// Identifies addresses that belong to the host running this app. In a container this includes
/// loopback addresses, the container's own addresses, and Docker host gateway addresses that a
/// reverse proxy on the host uses to reach published ports.
/// </summary>
public sealed class HostAddressMatcher
{
    private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(30);
    private readonly Func<IReadOnlyCollection<IPAddress>> _discover;
    private readonly object _sync = new();
    private IReadOnlyCollection<IPAddress> _addresses = Array.Empty<IPAddress>();
    private long _loadedAtTicks;

    public HostAddressMatcher()
        : this(DiscoverLocalAddresses)
    {
    }

    public HostAddressMatcher(Func<IReadOnlyCollection<IPAddress>> discover)
    {
        _discover = discover;
    }

    public bool IsHostAddress(IPAddress? address)
    {
        if (address is null)
        {
            // In-process transports such as the test server and Unix domain sockets are host-local.
            return true;
        }

        var normalized = Normalize(address);
        if (IPAddress.IsLoopback(normalized))
        {
            return true;
        }

        return GetLocalAddresses().Contains(normalized);
    }

    public IReadOnlyCollection<IPAddress> GetLocalAddresses()
    {
        lock (_sync)
        {
            var now = Environment.TickCount64;
            if (_addresses.Count > 0 && now - _loadedAtTicks < CacheDuration.TotalMilliseconds)
            {
                return _addresses;
            }

            try
            {
                _addresses = _discover();
            }
            catch (Exception exception) when (exception is NetworkInformationException or PlatformNotSupportedException)
            {
                _addresses = Array.Empty<IPAddress>();
            }

            _loadedAtTicks = now;
            return _addresses;
        }
    }

    public static IPAddress Normalize(IPAddress address)
    {
        return address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
    }

    private static IReadOnlyCollection<IPAddress> DiscoverLocalAddresses()
    {
        var addresses = new HashSet<IPAddress>
        {
            IPAddress.Loopback,
            IPAddress.IPv6Loopback
        };

        foreach (var networkInterface in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (networkInterface.OperationalStatus != OperationalStatus.Up &&
                networkInterface.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            {
                continue;
            }

            var properties = networkInterface.GetIPProperties();
            foreach (var unicast in properties.UnicastAddresses)
            {
                addresses.Add(Normalize(unicast.Address));
            }

            foreach (var gateway in properties.GatewayAddresses)
            {
                addresses.Add(Normalize(gateway.Address));
            }
        }

        return addresses.ToArray();
    }
}

public sealed class HostOnlyGateMiddleware
{
    public const string RejectedMessage =
        "MCP access is only allowed from the host. Connect through the HTTPS reverse proxy on this host or turn off host-only access in the admin UI.";

    private readonly RequestDelegate _next;

    public HostOnlyGateMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context, IMcpAccessPolicy access, HostAddressMatcher matcher)
    {
        if (!access.HostOnly ||
            !context.Request.Path.StartsWithSegments("/mcp") ||
            matcher.IsHostAddress(context.Connection.RemoteIpAddress))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        await McpGateResponse.WriteJsonAsync(context, StatusCodes.Status403Forbidden, RejectedMessage).ConfigureAwait(false);
    }
}
