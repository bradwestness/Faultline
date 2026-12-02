using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Faultline.Network;

namespace Faultline.Interception;

/// <summary>
/// Interception targets for <see cref="TcpClient"/> and <see cref="TcpListener"/>.
/// Routes TCP connections and listeners over <see cref="SimNetwork"/> when executing inside
/// a Faultline simulation without opening OS sockets.
/// </summary>
public static class SimTcpHooks
{
    private sealed class SimTcpClientState(SimWorld world, SimHost? originHost, SimStream? stream = null)
    {
        public SimWorld World { get; } = world;

        public SimHost? OriginHost { get; } = originHost;

        public SimStream? Stream { get; set; } = stream;

        public SimNetworkStream? NetworkStream { get; set; }
    }

    private sealed class SimTcpListenerState(SimHost host, int port)
    {
        public SimHost Host { get; } = host;

        public int Port { get; } = port;

        public SimListener? Listener { get; set; }
    }

    private static readonly ConditionalWeakTable<TcpClient, SimTcpClientState> Clients = [];
    private static readonly ConditionalWeakTable<TcpListener, SimTcpListenerState> Listeners = [];

    public static TcpClient CreateTcpClient()
    {
        if (SimContext.CurrentEngine?.World is not { } world)
        {
            return new TcpClient();
        }

        return CreateVirtualClient(world, SimContext.CurrentHost, stream: null);
    }

    public static TcpClient CreateTcpClient(AddressFamily family)
    {
        if (SimContext.CurrentEngine?.World is not { } world)
        {
            return new TcpClient(family);
        }

        return CreateVirtualClient(world, SimContext.CurrentHost, stream: null);
    }

    public static Task ConnectAsync(TcpClient client, string host, int port)
        => ConnectAsync(client, host, port, CancellationToken.None).AsTask();

    public static ValueTask ConnectAsync(TcpClient client, string host, int port, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (!Clients.TryGetValue(client, out var state))
        {
            return client.ConnectAsync(host, port, cancellationToken);
        }

        return ConnectVirtualAsync(state, host, port, cancellationToken);
    }

    public static Task ConnectAsync(TcpClient client, IPAddress address, int port)
        => ConnectAsync(client, address, port, CancellationToken.None).AsTask();

    public static ValueTask ConnectAsync(TcpClient client, IPAddress address, int port, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(address);
        if (!Clients.TryGetValue(client, out var state))
        {
            return client.ConnectAsync(address, port, cancellationToken);
        }

        return ConnectVirtualAsync(state, address.ToString(), port, cancellationToken);
    }

    public static ValueTask ConnectAsync(TcpClient client, IPEndPoint remoteEP, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(remoteEP);
        return ConnectAsync(client, remoteEP.Address, remoteEP.Port, cancellationToken);
    }

    public static NetworkStream GetStream(TcpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (!Clients.TryGetValue(client, out var state))
        {
            return client.GetStream();
        }

        if (state.Stream is null)
        {
            throw new InvalidOperationException("TcpClient is not connected.");
        }

        return state.NetworkStream ??= SimNetworkStream.Create(state.Stream);
    }

    public static bool GetConnected(TcpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        return Clients.TryGetValue(client, out var state)
            ? state.Stream is not null
            : client.Connected;
    }

    public static void CloseClient(TcpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (Clients.TryGetValue(client, out var state))
        {
            state.NetworkStream?.Dispose();
            state.Stream?.Dispose();
            state.NetworkStream = null;
            state.Stream = null;
            return;
        }

        client.Close();
    }

    public static void DisposeClient(TcpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (Clients.TryGetValue(client, out var state))
        {
            state.NetworkStream?.Dispose();
            state.Stream?.Dispose();
            state.NetworkStream = null;
            state.Stream = null;
            return;
        }

        client.Dispose();
    }

    public static TcpListener CreateTcpListener(IPAddress localaddr, int port)
    {
        ArgumentNullException.ThrowIfNull(localaddr);
        if (SimContext.CurrentHost is not { } host)
        {
            return new TcpListener(localaddr, port);
        }

        return CreateVirtualListener(host, port);
    }

    public static TcpListener CreateTcpListener(IPEndPoint localEP)
    {
        ArgumentNullException.ThrowIfNull(localEP);
        if (SimContext.CurrentHost is not { } host)
        {
            return new TcpListener(localEP);
        }

        return CreateVirtualListener(host, localEP.Port);
    }

    public static void StartListener(TcpListener listener)
        => StartListener(listener, (int)SocketOptionName.MaxConnections);

    public static void StartListener(TcpListener listener, int backlog)
    {
        ArgumentNullException.ThrowIfNull(listener);
        if (!Listeners.TryGetValue(listener, out var state))
        {
            listener.Start(backlog);
            return;
        }

        state.Listener ??= state.Host.Listen(state.Port);
    }

    public static void StopListener(TcpListener listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        if (!Listeners.TryGetValue(listener, out var state))
        {
            listener.Stop();
            return;
        }

        state.Listener?.Dispose();
        state.Listener = null;
    }

    public static void DisposeListener(TcpListener listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        if (Listeners.TryGetValue(listener, out var state))
        {
            state.Listener?.Dispose();
            state.Listener = null;
            return;
        }

        listener.Dispose();
    }

    public static Task<TcpClient> AcceptTcpClientAsync(TcpListener listener)
        => AcceptTcpClientAsync(listener, CancellationToken.None).AsTask();

    public static async ValueTask<TcpClient> AcceptTcpClientAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(listener);
        if (!Listeners.TryGetValue(listener, out var state))
        {
            return await listener.AcceptTcpClientAsync(cancellationToken);
        }

        var simListener = state.Listener
            ?? throw new InvalidOperationException("TcpListener has not been started. Call Start() first.");

        var stream = await simListener.AcceptAsync(cancellationToken);
        var world = SimContext.CurrentEngine?.World
            ?? throw new InvalidOperationException("No active SimWorld.");

        return CreateVirtualClient(world, state.Host, stream);
    }

    public static EndPoint GetLocalEndpoint(TcpListener listener)
    {
        ArgumentNullException.ThrowIfNull(listener);
        return Listeners.TryGetValue(listener, out var state)
            ? new IPEndPoint(state.Host.Address, state.Port)
            : listener.LocalEndpoint;
    }

    private static TcpClient CreateVirtualClient(SimWorld world, SimHost? originHost, SimStream? stream)
    {
        var client = (TcpClient)RuntimeHelpers.GetUninitializedObject(typeof(TcpClient));
#pragma warning disable CA1816 // Uninitialized virtual TcpClient owns no OS handle; suppress BCL finalizer
        GC.SuppressFinalize(client);
#pragma warning restore CA1816
        Clients.Add(client, new SimTcpClientState(world, originHost, stream));
        return client;
    }

    private static TcpListener CreateVirtualListener(SimHost host, int port)
    {
        var listener = (TcpListener)RuntimeHelpers.GetUninitializedObject(typeof(TcpListener));
#pragma warning disable CA1816 // Uninitialized virtual TcpListener owns no OS handle; suppress BCL finalizer
        GC.SuppressFinalize(listener);
#pragma warning restore CA1816
        Listeners.Add(listener, new SimTcpListenerState(host, port));
        return listener;
    }

    private static async ValueTask ConnectVirtualAsync(
        SimTcpClientState state,
        string host,
        int port,
        CancellationToken cancellationToken)
    {
        var caller = SimContext.CurrentHost ?? state.OriginHost
            ?? throw new InvalidOperationException("Cannot connect a simulated TcpClient outside a SimHost.");

        state.Stream = await state.World.Network.ConnectAsync(caller, host, port, cancellationToken);
    }
}
