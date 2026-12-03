using System.Net;
using System.Net.Sockets;
using Faultline.Network;

namespace Faultline.Interception;

/// <summary>
/// Interception targets for .NET networking and HTTP clients.
/// Routes <see cref="HttpClient"/> and <see cref="SocketsHttpHandler"/> traffic over
/// <see cref="SimNetwork"/> when running inside a Faultline simulation.
/// </summary>
public static class SimNetworkHooks
{
    public static SocketsHttpHandler CreateSocketsHttpHandler()
    {
        if (SimContext.CurrentEngine?.World is not { } world)
        {
            return new SocketsHttpHandler();
        }

        var originHost = SimContext.CurrentHost;
        return new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.Zero,
            ConnectCallback = async (context, cancellationToken) =>
            {
                var caller = SimContext.CurrentHost ?? originHost
                    ?? throw new InvalidOperationException(
                        "Cannot open a simulated network connection outside a SimHost. Run the client inside sim.AddHost(...).");

                return await world.Network.ConnectAsync(
                    caller,
                    context.DnsEndPoint.Host,
                    context.DnsEndPoint.Port,
                    cancellationToken);
            },
        };
    }

    public static HttpClient CreateHttpClient()
    {
        if (SimContext.CurrentEngine?.World is not { } world)
        {
            return new HttpClient();
        }

        return new HttpClient(new SimHttpMessageHandler(world, SimContext.CurrentHost), disposeHandler: true);
    }

    public static HttpClientHandler CreateHttpClientHandler()
    {
        if (SimContext.CurrentEngine?.World is not { } world)
        {
            return new HttpClientHandler();
        }

        return new SimHttpClientHandler(world, SimContext.CurrentHost);
    }

    public static Task<IPAddress[]> GetHostAddressesAsync(string hostNameOrAddress)
        => GetHostAddressesAsync(hostNameOrAddress, CancellationToken.None);

    public static Task<IPAddress[]> GetHostAddressesAsync(string hostNameOrAddress, AddressFamily family, CancellationToken cancellationToken)
    {
        if (!SimContext.IsSimulating)
        {
            return Dns.GetHostAddressesAsync(hostNameOrAddress, family, cancellationToken);
        }

        return GetHostAddressesFilteredAsync(hostNameOrAddress, family, cancellationToken);
    }

    public static Task<IPAddress[]> GetHostAddressesAsync(string hostNameOrAddress, CancellationToken cancellationToken)
    {
        if (SimContext.CurrentEngine?.World is not { } world)
        {
            return Dns.GetHostAddressesAsync(hostNameOrAddress, cancellationToken);
        }

        if (IPAddress.TryParse(hostNameOrAddress, out var parsed))
        {
            return Task.FromResult<IPAddress[]>([parsed]);
        }

        if (world.Hosts.TryGetValue(hostNameOrAddress, out var host))
        {
            return Task.FromResult<IPAddress[]>([host.Address]);
        }

        return Task.FromException<IPAddress[]>(new SocketException((int)SocketError.HostNotFound));
    }

    public static Task<IPHostEntry> GetHostEntryAsync(string hostNameOrAddress)
        => GetHostEntryAsync(hostNameOrAddress, CancellationToken.None);

    public static async Task<IPHostEntry> GetHostEntryAsync(string hostNameOrAddress, AddressFamily family, CancellationToken cancellationToken)
    {
        if (!SimContext.IsSimulating)
        {
            return await Dns.GetHostEntryAsync(hostNameOrAddress, family, cancellationToken);
        }

        var addresses = await GetHostAddressesFilteredAsync(hostNameOrAddress, family, cancellationToken);
        return new IPHostEntry
        {
            HostName = hostNameOrAddress,
            AddressList = addresses,
            Aliases = [],
        };
    }

    public static async Task<IPHostEntry> GetHostEntryAsync(string hostNameOrAddress, CancellationToken cancellationToken)
    {
        if (!SimContext.IsSimulating)
        {
            return await Dns.GetHostEntryAsync(hostNameOrAddress, cancellationToken);
        }

        var addresses = await GetHostAddressesAsync(hostNameOrAddress, cancellationToken);
        return new IPHostEntry
        {
            HostName = hostNameOrAddress,
            AddressList = addresses,
            Aliases = [],
        };
    }

    private static async Task<IPAddress[]> GetHostAddressesFilteredAsync(
        string hostNameOrAddress,
        AddressFamily family,
        CancellationToken cancellationToken)
    {
        var addresses = await GetHostAddressesAsync(hostNameOrAddress, cancellationToken);
        if (family == AddressFamily.Unspecified)
        {
            return addresses;
        }

        return [.. addresses.Where(a => a.AddressFamily == family)];
    }

    private sealed class SimHttpClientHandler(SimWorld world, SimHost? originHost) : HttpClientHandler
    {
        private readonly SimHttpMessageHandler _inner = new(world, originHost);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => _inner.SendSimulatedAsync(request, cancellationToken);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
