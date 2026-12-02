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

    public static Task<IPAddress[]> GetHostAddressesAsync(string hostNameOrAddress)
        => GetHostAddressesAsync(hostNameOrAddress, CancellationToken.None);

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
}
