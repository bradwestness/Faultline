using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Faultline.Network;

namespace Faultline.Interception;

/// <summary>
/// Interception targets for <see cref="UdpClient"/>.
/// Routes UDP unicast and multicast datagrams over <see cref="SimUdpSocket"/> and <see cref="SimNetwork"/>
/// when executing inside a Faultline simulation without opening OS sockets.
/// </summary>
public static class SimUdpHooks
{
    private sealed class SimUdpClientState(SimWorld world, SimHost? originHost, int initialPort)
    {
        public SimWorld World { get; } = world;

        public SimHost? OriginHost { get; } = originHost;

        public int RequestedPort { get; } = initialPort;

        public SimUdpSocket? Socket { get; set; }

        public string? DefaultRemoteHost { get; set; }

        public int? DefaultRemotePort { get; set; }

        public bool MulticastLoopback { get; set; } = true;

        public SimUdpSocket EnsureBound()
        {
            if (Socket is not null)
            {
                return Socket;
            }

            var caller = SimContext.CurrentHost ?? OriginHost
                ?? throw new InvalidOperationException("Cannot use a simulated UdpClient outside a SimHost.");

            Socket = World.Network.BindUdp(caller, RequestedPort);
            Socket.MulticastLoopback = MulticastLoopback;
            return Socket;
        }
    }

    private static readonly ConditionalWeakTable<UdpClient, SimUdpClientState> Clients = [];

    public static UdpClient CreateUdpClient()
        => CreateCore(port: 0, fallback: static () => new UdpClient());

    public static UdpClient CreateUdpClient(AddressFamily family)
        => CreateCore(port: 0, fallback: () => new UdpClient(family));

    public static UdpClient CreateUdpClient(int port)
        => CreateCore(port, fallback: () => new UdpClient(port));

    public static UdpClient CreateUdpClient(int port, AddressFamily family)
        => CreateCore(port, fallback: () => new UdpClient(port, family));

    public static UdpClient CreateUdpClient(IPEndPoint localEP)
    {
        ArgumentNullException.ThrowIfNull(localEP);
        return CreateCore(localEP.Port, fallback: () => new UdpClient(localEP));
    }

    public static UdpClient CreateUdpClient(string hostname, int port)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostname);
        if (SimContext.CurrentEngine?.World is not { } world)
        {
            return new UdpClient(hostname, port);
        }

        var client = CreateVirtualClient(world, SimContext.CurrentHost, port: 0, bindImmediately: false);
        if (Clients.TryGetValue(client, out var state))
        {
            state.DefaultRemoteHost = hostname;
            state.DefaultRemotePort = port;
        }

        return client;
    }

    public static void Connect(UdpClient client, string hostname, int port)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (!Clients.TryGetValue(client, out var state))
        {
            client.Connect(hostname, port);
            return;
        }

        state.DefaultRemoteHost = hostname;
        state.DefaultRemotePort = port;
    }

    public static void Connect(UdpClient client, IPAddress addr, int port)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(addr);
        if (!Clients.TryGetValue(client, out var state))
        {
            client.Connect(addr, port);
            return;
        }

        state.DefaultRemoteHost = addr.ToString();
        state.DefaultRemotePort = port;
    }

    public static void Connect(UdpClient client, IPEndPoint endPoint)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(endPoint);
        if (!Clients.TryGetValue(client, out var state))
        {
            client.Connect(endPoint);
            return;
        }

        state.DefaultRemoteHost = endPoint.Address.ToString();
        state.DefaultRemotePort = endPoint.Port;
    }

    public static Task<int> SendAsync(UdpClient client, byte[] datagram, int bytes)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (!Clients.TryGetValue(client, out var state))
        {
            return client.SendAsync(datagram, bytes);
        }

        return SendVirtualAsync(state, datagram.AsMemory(0, bytes), host: null, port: null, CancellationToken.None).AsTask();
    }

    public static Task<int> SendAsync(UdpClient client, byte[] datagram, int bytes, string? hostname, int port)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (!Clients.TryGetValue(client, out var state))
        {
            return client.SendAsync(datagram, bytes, hostname, port);
        }

        return SendVirtualAsync(state, datagram.AsMemory(0, bytes), hostname, port, CancellationToken.None).AsTask();
    }

    public static Task<int> SendAsync(UdpClient client, byte[] datagram, int bytes, IPEndPoint? endPoint)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (!Clients.TryGetValue(client, out var state))
        {
            return client.SendAsync(datagram, bytes, endPoint);
        }

        return SendVirtualAsync(state, datagram.AsMemory(0, bytes), endPoint?.Address.ToString(), endPoint?.Port, CancellationToken.None).AsTask();
    }

    public static ValueTask<int> SendAsync(UdpClient client, ReadOnlyMemory<byte> datagram, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (!Clients.TryGetValue(client, out var state))
        {
            return client.SendAsync(datagram, cancellationToken);
        }

        return SendVirtualAsync(state, datagram, host: null, port: null, cancellationToken);
    }

    public static ValueTask<int> SendAsync(UdpClient client, ReadOnlyMemory<byte> datagram, string? hostname, int port, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (!Clients.TryGetValue(client, out var state))
        {
            return client.SendAsync(datagram, hostname, port, cancellationToken);
        }

        return SendVirtualAsync(state, datagram, hostname, port, cancellationToken);
    }

    public static ValueTask<int> SendAsync(UdpClient client, ReadOnlyMemory<byte> datagram, IPEndPoint? endPoint, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (!Clients.TryGetValue(client, out var state))
        {
            return client.SendAsync(datagram, endPoint, cancellationToken);
        }

        return SendVirtualAsync(state, datagram, endPoint?.Address.ToString(), endPoint?.Port, cancellationToken);
    }

    public static Task<UdpReceiveResult> ReceiveAsync(UdpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (!Clients.TryGetValue(client, out var state))
        {
            return client.ReceiveAsync();
        }

        return ReceiveVirtualAsync(state, CancellationToken.None).AsTask();
    }

    public static ValueTask<UdpReceiveResult> ReceiveAsync(UdpClient client, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (!Clients.TryGetValue(client, out var state))
        {
            return client.ReceiveAsync(cancellationToken);
        }

        return ReceiveVirtualAsync(state, cancellationToken);
    }

    public static void JoinMulticastGroup(UdpClient client, IPAddress multicastAddr)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (!Clients.TryGetValue(client, out var state))
        {
            client.JoinMulticastGroup(multicastAddr);
            return;
        }

        state.EnsureBound().JoinMulticastGroup(multicastAddr);
    }

    public static void JoinMulticastGroup(UdpClient client, IPAddress multicastAddr, int timeToLive)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (!Clients.TryGetValue(client, out var state))
        {
            client.JoinMulticastGroup(multicastAddr, timeToLive);
            return;
        }

        state.EnsureBound().JoinMulticastGroup(multicastAddr);
    }

    public static void JoinMulticastGroup(UdpClient client, IPAddress multicastAddr, IPAddress localAddress)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (!Clients.TryGetValue(client, out var state))
        {
            client.JoinMulticastGroup(multicastAddr, localAddress);
            return;
        }

        state.EnsureBound().JoinMulticastGroup(multicastAddr);
    }

    public static void JoinMulticastGroup(UdpClient client, int ifindex, IPAddress multicastAddr)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (!Clients.TryGetValue(client, out var state))
        {
            client.JoinMulticastGroup(ifindex, multicastAddr);
            return;
        }

        state.EnsureBound().JoinMulticastGroup(multicastAddr);
    }

    public static void DropMulticastGroup(UdpClient client, IPAddress multicastAddr)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (!Clients.TryGetValue(client, out var state))
        {
            client.DropMulticastGroup(multicastAddr);
            return;
        }

        state.EnsureBound().DropMulticastGroup(multicastAddr);
    }

    public static void DropMulticastGroup(UdpClient client, IPAddress multicastAddr, int ifindex)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (!Clients.TryGetValue(client, out var state))
        {
            client.DropMulticastGroup(multicastAddr, ifindex);
            return;
        }

        state.EnsureBound().DropMulticastGroup(multicastAddr);
    }

    public static bool GetMulticastLoopback(UdpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        return Clients.TryGetValue(client, out var state)
            ? state.MulticastLoopback
            : client.MulticastLoopback;
    }

    public static void SetMulticastLoopback(UdpClient client, bool value)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (!Clients.TryGetValue(client, out var state))
        {
            client.MulticastLoopback = value;
            return;
        }

        state.MulticastLoopback = value;
        if (state.Socket is not null)
        {
            state.Socket.MulticastLoopback = value;
        }
    }

    public static void Close(UdpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (Clients.TryGetValue(client, out var state))
        {
            state.Socket?.Dispose();
            state.Socket = null;
            return;
        }

        client.Close();
    }

    public static void Dispose(UdpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (Clients.TryGetValue(client, out var state))
        {
            state.Socket?.Dispose();
            state.Socket = null;
            return;
        }

        client.Dispose();
    }

    private static UdpClient CreateCore(int port, Func<UdpClient> fallback)
    {
        if (SimContext.CurrentEngine?.World is not { } world)
        {
            return fallback();
        }

        return CreateVirtualClient(world, SimContext.CurrentHost, port, bindImmediately: port > 0 && SimContext.CurrentHost is not null);
    }

    private static UdpClient CreateVirtualClient(SimWorld world, SimHost? originHost, int port, bool bindImmediately)
    {
        var client = (UdpClient)RuntimeHelpers.GetUninitializedObject(typeof(UdpClient));
#pragma warning disable CA1816 // Uninitialized virtual UdpClient owns no OS handle; suppress BCL finalizer
        GC.SuppressFinalize(client);
#pragma warning restore CA1816
        var state = new SimUdpClientState(world, originHost, port);
        if (bindImmediately)
        {
            state.EnsureBound();
        }

        Clients.Add(client, state);
        return client;
    }

    private static async ValueTask<int> SendVirtualAsync(
        SimUdpClientState state,
        ReadOnlyMemory<byte> datagram,
        string? host,
        int? port,
        CancellationToken cancellationToken)
    {
        var targetHost = host ?? state.DefaultRemoteHost
            ?? throw new InvalidOperationException("Cannot send on an unconnected UdpClient without a target endpoint.");
        var targetPort = port ?? state.DefaultRemotePort
            ?? throw new InvalidOperationException("Cannot send on an unconnected UdpClient without a target port.");

        var socket = state.EnsureBound();
        await socket.SendToAsync(targetHost, targetPort, datagram, cancellationToken);
        return datagram.Length;
    }

    private static async ValueTask<UdpReceiveResult> ReceiveVirtualAsync(
        SimUdpClientState state,
        CancellationToken cancellationToken)
    {
        var socket = state.EnsureBound();
        var datagram = await socket.ReceiveFromAsync(cancellationToken);
        var remoteAddress = state.World.Hosts.TryGetValue(datagram.FromHost, out var remoteHost)
            ? remoteHost.Address
            : IPAddress.Loopback;

        return new UdpReceiveResult(datagram.Payload.ToArray(), new IPEndPoint(remoteAddress, datagram.FromPort));
    }
}
