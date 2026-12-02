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
}
