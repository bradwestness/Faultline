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

    public static HttpClient CreateHttpClient(HttpMessageHandler handler)
        => CreateHttpClient(handler, disposeHandler: true);

    public static HttpClient CreateHttpClient(HttpMessageHandler handler, bool disposeHandler)
    {
        ArgumentNullException.ThrowIfNull(handler);

        if (SimContext.CurrentEngine is null || handler is SimHttpMessageHandler or SimHttpClientHandler or SimDeterministicHttpMessageHandler)
        {
            return new HttpClient(handler, disposeHandler);
        }

        return new HttpClient(new SimDeterministicHttpMessageHandler(handler, disposeHandler), disposeHandler: true);
    }

    public static HttpClientHandler CreateHttpClientHandler()
    {
        if (SimContext.CurrentEngine?.World is not { } world)
        {
            return new HttpClientHandler();
        }

        return new SimHttpClientHandler(world, SimContext.CurrentHost);
    }

    public static IPAddress[] GetHostAddresses(string hostNameOrAddress)
    {
        if (SimContext.CurrentEngine?.World is not { } world)
        {
            return Dns.GetHostAddresses(hostNameOrAddress);
        }

        return ResolveVirtualAddresses(world, hostNameOrAddress);
    }

    public static IPAddress[] GetHostAddresses(string hostNameOrAddress, AddressFamily family)
    {
        if (SimContext.CurrentEngine?.World is not { } world)
        {
            return Dns.GetHostAddresses(hostNameOrAddress, family);
        }

        return FilterAddressesByFamily(ResolveVirtualAddresses(world, hostNameOrAddress), family);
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

        try
        {
            return Task.FromResult(ResolveVirtualAddresses(world, hostNameOrAddress));
        }
        catch (SocketException ex)
        {
            return Task.FromException<IPAddress[]>(ex);
        }
    }

    private static IPAddress[] ResolveVirtualAddresses(SimWorld world, string hostNameOrAddress)
    {
        if (IPAddress.TryParse(hostNameOrAddress, out var parsed))
        {
            return [parsed];
        }

        if (world.Hosts.TryGetValue(hostNameOrAddress, out var host))
        {
            return [host.Address];
        }

        if (string.Equals(hostNameOrAddress, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return [SimContext.CurrentHost?.Address ?? IPAddress.Loopback];
        }

        throw new SocketException((int)SocketError.HostNotFound);
    }

    private static IPAddress[] FilterAddressesByFamily(IPAddress[] addresses, AddressFamily family)
    {
        if (family == AddressFamily.Unspecified)
        {
            return addresses;
        }

        var filtered = new List<IPAddress>(addresses.Length);
        foreach (var address in addresses)
        {
            if (address.AddressFamily == family)
            {
                filtered.Add(address);
            }
        }

        return [.. filtered];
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

    public static IPHostEntry GetHostEntry(string hostNameOrAddress)
    {
        if (SimContext.CurrentEngine?.World is not { } world)
        {
            return Dns.GetHostEntry(hostNameOrAddress);
        }

        return new IPHostEntry
        {
            HostName = hostNameOrAddress,
            AddressList = ResolveVirtualAddresses(world, hostNameOrAddress),
            Aliases = [],
        };
    }

    public static IPHostEntry GetHostEntry(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (!SimContext.IsSimulating)
        {
            return Dns.GetHostEntry(address);
        }

        return ResolveVirtualHostEntryByAddress(address);
    }

    public static Task<IPHostEntry> GetHostEntryAsync(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (!SimContext.IsSimulating)
        {
            return Dns.GetHostEntryAsync(address);
        }

        return Task.FromResult(ResolveVirtualHostEntryByAddress(address));
    }

    public static string GetHostName()
        => SimContext.IsSimulating
            ? SimContext.CurrentHost?.Name ?? "sim-host"
            : Dns.GetHostName();

    private static IPHostEntry ResolveVirtualHostEntryByAddress(IPAddress address)
    {
        var hostName = address.ToString();
        if (SimContext.CurrentEngine?.World is { } world)
        {
            foreach (var host in world.Hosts.Values)
            {
                if (host.Address.Equals(address))
                {
                    hostName = host.Name;
                    break;
                }
            }
        }

        return new IPHostEntry
        {
            HostName = hostName,
            AddressList = [address],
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

    /// <summary>
    /// Wraps an arbitrary <see cref="HttpMessageHandler"/> so its returned <see cref="Task{HttpResponseMessage}"/>
    /// completes via <see cref="SimEngine.CompleteDeterministically"/>. Without this boundary, unrewritten BCL
    /// <see cref="HttpClient.SendAsync"/> continuations using <c>ConfigureAwait(false)</c> refuse to inline while
    /// <see cref="SynchronizationContext.Current"/> is set to Faultline's simulation context and escape onto the
    /// real <see cref="ThreadPool"/>.
    /// </summary>
    private sealed class SimDeterministicHttpMessageHandler(HttpMessageHandler innerHandler, bool disposeInnerHandler) : HttpMessageHandler
    {
        private readonly HttpMessageInvoker _invoker = new(innerHandler, disposeInnerHandler);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (SimContext.CurrentEngine is null)
            {
                return _invoker.SendAsync(request, cancellationToken);
            }

            var tcs = new TaskCompletionSource<HttpResponseMessage>();
            _ = ExecuteSendAsync(request, tcs, cancellationToken);
            return tcs.Task;
        }

        private async Task ExecuteSendAsync(
            HttpRequestMessage request,
            TaskCompletionSource<HttpResponseMessage> tcs,
            CancellationToken cancellationToken)
        {
            try
            {
                var response = await _invoker.SendAsync(request, cancellationToken);
                SimEngine.CompleteDeterministically(() => tcs.TrySetResult(response));
            }
            catch (OperationCanceledException oce)
            {
                SimEngine.CompleteDeterministically(() => tcs.TrySetCanceled(oce.CancellationToken));
            }
            catch (Exception ex)
            {
                SimEngine.CompleteDeterministically(() => tcs.TrySetException(ex));
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _invoker.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
