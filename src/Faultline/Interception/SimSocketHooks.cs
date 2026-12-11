using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Faultline.Network;
namespace Faultline.Interception;

/// <summary>
/// Interception targets for raw <see cref="Socket"/> TCP client/server operations.
/// Routes <see cref="Socket"/> bind, listen, accept, connect, send, and receive calls over
/// <see cref="SimNetwork"/> when running inside a Faultline simulation.
/// </summary>
public static class SimSocketHooks
{
    internal sealed class SimSocketState(
        SimWorld world,
        SimHost? originHost,
        AddressFamily addressFamily,
        SimStream? stream = null)
    {
        public SimWorld World { get; } = world;

        public SimHost? OriginHost { get; } = originHost;

        public AddressFamily AddressFamily { get; } = addressFamily;

        public int BoundPort { get; set; }

        public int RemotePort { get; set; }

        public SimListener? Listener { get; set; }

        public SimStream? Stream { get; set; } = stream;

        public bool NoDelay { get; set; }

        public bool Blocking { get; set; } = true;

        public int ReceiveTimeout { get; set; }

        public int SendTimeout { get; set; }

        public int ReceiveBufferSize { get; set; } = 65536;

        public int SendBufferSize { get; set; } = 65536;
    }

    private static readonly ConditionalWeakTable<Socket, SimSocketState> Sockets = [];

    internal static bool TryGetState(Socket socket, [NotNullWhen(true)] out SimSocketState? state)
        => Sockets.TryGetValue(socket, out state);

    public static Socket CreateSocket(AddressFamily addressFamily, SocketType socketType, ProtocolType protocolType)
    {
        if (SimContext.CurrentEngine?.World is not { } world)
        {
            return new Socket(addressFamily, socketType, protocolType);
        }

        return CreateVirtualSocket(world, SimContext.CurrentHost, addressFamily, stream: null);
    }

    public static Socket CreateSocket(SocketType socketType, ProtocolType protocolType)
    {
        if (SimContext.CurrentEngine?.World is not { } world)
        {
            return new Socket(socketType, protocolType);
        }

        return CreateVirtualSocket(world, SimContext.CurrentHost, AddressFamily.InterNetwork, stream: null);
    }

    public static void Bind(Socket socket, EndPoint localEP)
    {
        ArgumentNullException.ThrowIfNull(socket);
        ArgumentNullException.ThrowIfNull(localEP);
        if (!Sockets.TryGetValue(socket, out var state))
        {
            socket.Bind(localEP);
            return;
        }

        if (localEP is not IPEndPoint ip)
        {
            throw new NotSupportedException($"Simulated Socket.Bind only supports IPEndPoint (got {localEP.GetType().Name}).");
        }

        state.BoundPort = ip.Port;
    }

    public static void Listen(Socket socket) => Listen(socket, (int)SocketOptionName.MaxConnections);

    public static void Listen(Socket socket, int backlog)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (!Sockets.TryGetValue(socket, out var state))
        {
            socket.Listen(backlog);
            return;
        }

        var host = SimContext.CurrentHost ?? state.OriginHost
            ?? throw new InvalidOperationException("Cannot listen on a simulated Socket outside a SimHost.");

        state.Listener ??= host.Listen(state.BoundPort);
    }

    public static Task<Socket> AcceptAsync(Socket socket)
        => AcceptAsync(socket, CancellationToken.None).AsTask();

    public static async ValueTask<Socket> AcceptAsync(Socket socket, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (!Sockets.TryGetValue(socket, out var state))
        {
            return await socket.AcceptAsync(cancellationToken);
        }

        var listener = state.Listener
            ?? throw new InvalidOperationException("Socket is not listening. Call Bind() and Listen() first.");

        var stream = await listener.AcceptAsync(cancellationToken);
        return CreateVirtualSocket(state.World, state.OriginHost, state.AddressFamily, stream);
    }

    public static void Connect(Socket socket, EndPoint remoteEP)
    {
        ArgumentNullException.ThrowIfNull(socket);
        ArgumentNullException.ThrowIfNull(remoteEP);
        if (!Sockets.TryGetValue(socket, out var state))
        {
            socket.Connect(remoteEP);
            return;
        }

        var (host, port) = ExtractHostAndPort(remoteEP);
        var caller = SimContext.CurrentHost ?? state.OriginHost
            ?? throw new InvalidOperationException("Cannot connect a simulated Socket outside a SimHost.");

        state.RemotePort = port;
        state.Stream = state.World.Network.ConnectImmediate(caller, host, port);
    }

    public static void Connect(Socket socket, IPAddress address, int port)
    {
        ArgumentNullException.ThrowIfNull(address);
        Connect(socket, new IPEndPoint(address, port));
    }

    public static void Connect(Socket socket, string host, int port)
    {
        ArgumentNullException.ThrowIfNull(host);
        Connect(socket, new DnsEndPoint(host, port));
    }

    public static void Connect(Socket socket, IPAddress[] addresses, int port)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        if (addresses.Length == 0)
        {
            throw new ArgumentException("Address list cannot be empty.", nameof(addresses));
        }

        Connect(socket, addresses[0], port);
    }

    public static Task ConnectAsync(Socket socket, EndPoint remoteEP)
        => ConnectAsync(socket, remoteEP, CancellationToken.None).AsTask();

    public static ValueTask ConnectAsync(Socket socket, EndPoint remoteEP, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(socket);
        ArgumentNullException.ThrowIfNull(remoteEP);
        if (!Sockets.TryGetValue(socket, out var state))
        {
            return socket.ConnectAsync(remoteEP, cancellationToken);
        }

        var (host, port) = ExtractHostAndPort(remoteEP);

        return ConnectVirtualAsync(state, host, port, cancellationToken);
    }

    public static Task ConnectAsync(Socket socket, string host, int port)
        => ConnectAsync(socket, host, port, CancellationToken.None).AsTask();

    public static ValueTask ConnectAsync(Socket socket, string host, int port, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (!Sockets.TryGetValue(socket, out var state))
        {
            return socket.ConnectAsync(host, port, cancellationToken);
        }

        return ConnectVirtualAsync(state, host, port, cancellationToken);
    }

    public static Task ConnectAsync(Socket socket, IPAddress address, int port)
        => ConnectAsync(socket, address, port, CancellationToken.None).AsTask();

    public static ValueTask ConnectAsync(Socket socket, IPAddress address, int port, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(address);
        return ConnectAsync(socket, address.ToString(), port, cancellationToken);
    }

    public static Task ConnectAsync(Socket socket, IPAddress[] addresses, int port)
        => ConnectAsync(socket, addresses, port, CancellationToken.None).AsTask();

    public static ValueTask ConnectAsync(Socket socket, IPAddress[] addresses, int port, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        if (addresses.Length == 0)
        {
            throw new ArgumentException("Address list cannot be empty.", nameof(addresses));
        }

        return ConnectAsync(socket, addresses[0], port, cancellationToken);
    }

    public static ValueTask<int> SendAsync(Socket socket, ReadOnlyMemory<byte> buffer, SocketFlags socketFlags, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (!Sockets.TryGetValue(socket, out var state))
        {
            return socket.SendAsync(buffer, socketFlags, cancellationToken);
        }

        return SendVirtualAsync(state, buffer, cancellationToken);
    }

    public static ValueTask<int> SendAsync(Socket socket, ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
        => SendAsync(socket, buffer, SocketFlags.None, cancellationToken);

    public static Task<int> SendAsync(Socket socket, ArraySegment<byte> buffer, SocketFlags socketFlags)
        => SendAsync(socket, (ReadOnlyMemory<byte>)buffer, socketFlags, CancellationToken.None).AsTask();

    public static Task<int> SendAsync(Socket socket, ArraySegment<byte> buffer)
        => SendAsync(socket, buffer, SocketFlags.None);

    public static Task<int> SendAsync(Socket socket, IList<ArraySegment<byte>> buffers)
        => SendAsync(socket, buffers, SocketFlags.None);

    public static async Task<int> SendAsync(Socket socket, IList<ArraySegment<byte>> buffers, SocketFlags socketFlags)
    {
        ArgumentNullException.ThrowIfNull(socket);
        ArgumentNullException.ThrowIfNull(buffers);
        if (!Sockets.TryGetValue(socket, out var state))
        {
            return await socket.SendAsync(buffers, socketFlags);
        }

        var total = 0;
        foreach (var segment in buffers)
        {
            total += await SendVirtualAsync(state, segment, CancellationToken.None);
        }

        return total;
    }

    public static ValueTask<int> ReceiveAsync(Socket socket, Memory<byte> buffer, SocketFlags socketFlags, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (!Sockets.TryGetValue(socket, out var state))
        {
            return socket.ReceiveAsync(buffer, socketFlags, cancellationToken);
        }

        var stream = state.Stream ?? throw new SocketException((int)SocketError.NotConnected);
        return stream.ReadAsync(buffer, cancellationToken);
    }

    public static ValueTask<int> ReceiveAsync(Socket socket, Memory<byte> buffer, CancellationToken cancellationToken)
        => ReceiveAsync(socket, buffer, SocketFlags.None, cancellationToken);

    public static Task<int> ReceiveAsync(Socket socket, ArraySegment<byte> buffer, SocketFlags socketFlags)
        => ReceiveAsync(socket, (Memory<byte>)buffer, socketFlags, CancellationToken.None).AsTask();

    public static Task<int> ReceiveAsync(Socket socket, ArraySegment<byte> buffer)
        => ReceiveAsync(socket, buffer, SocketFlags.None);

    public static Task<int> ReceiveAsync(Socket socket, IList<ArraySegment<byte>> buffers)
        => ReceiveAsync(socket, buffers, SocketFlags.None);

    public static async Task<int> ReceiveAsync(Socket socket, IList<ArraySegment<byte>> buffers, SocketFlags socketFlags)
    {
        ArgumentNullException.ThrowIfNull(socket);
        ArgumentNullException.ThrowIfNull(buffers);
        if (!Sockets.TryGetValue(socket, out var state))
        {
            return await socket.ReceiveAsync(buffers, socketFlags);
        }

        var stream = state.Stream ?? throw new SocketException((int)SocketError.NotConnected);
        var total = 0;
        foreach (var segment in buffers)
        {
            if (segment.Count == 0)
            {
                continue;
            }

            var read = await stream.ReadAsync(segment, CancellationToken.None);
            total += read;
            if (read == 0 || !stream.HasBufferedData)
            {
                break;
            }
        }

        return total;
    }

    public static void Shutdown(Socket socket, SocketShutdown how)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (Sockets.TryGetValue(socket, out var state))
        {
            if (how is SocketShutdown.Send or SocketShutdown.Both)
            {
                state.Stream?.Dispose();
            }

            return;
        }

        socket.Shutdown(how);
    }

    public static void Close(Socket socket)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (Sockets.TryGetValue(socket, out var state))
        {
            state.Listener?.Dispose();
            state.Stream?.Dispose();
            state.Listener = null;
            state.Stream = null;
            return;
        }

        socket.Close();
    }

    public static void Close(Socket socket, int timeout)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (Sockets.TryGetValue(socket, out _))
        {
            Close(socket);
            return;
        }

        socket.Close(timeout);
    }

    public static void Dispose(Socket socket)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (Sockets.TryGetValue(socket, out var state))
        {
            state.Listener?.Dispose();
            state.Stream?.Dispose();
            state.Listener = null;
            state.Stream = null;
            return;
        }

        socket.Dispose();
    }

    private static (string Host, int Port) ExtractHostAndPort(EndPoint remoteEP)
        => remoteEP switch
        {
            IPEndPoint ip => (ip.Address.ToString(), ip.Port),
            DnsEndPoint dns => (dns.Host, dns.Port),
            _ => throw new NotSupportedException($"Unsupported EndPoint type '{remoteEP.GetType().Name}'."),
        };

    private static Socket CreateVirtualSocket(
        SimWorld world,
        SimHost? originHost,
        AddressFamily addressFamily,
        SimStream? stream)
    {
        var socket = (Socket)RuntimeHelpers.GetUninitializedObject(typeof(Socket));
#pragma warning disable CA1816 // Uninitialized virtual Socket owns no OS handle; suppress BCL finalizer
        GC.SuppressFinalize(socket);
#pragma warning restore CA1816
        Sockets.Add(socket, new SimSocketState(world, originHost, addressFamily, stream));
        return socket;
    }

    private static async ValueTask ConnectVirtualAsync(
        SimSocketState state,
        string host,
        int port,
        CancellationToken cancellationToken)
    {
        var caller = SimContext.CurrentHost ?? state.OriginHost
            ?? throw new InvalidOperationException("Cannot connect a simulated Socket outside a SimHost.");

        state.RemotePort = port;
        state.Stream = await state.World.Network.ConnectAsync(caller, host, port, cancellationToken);
    }

    private static async ValueTask<int> SendVirtualAsync(
        SimSocketState state,
        ReadOnlyMemory<byte> buffer,
        CancellationToken cancellationToken)
    {
        var stream = state.Stream ?? throw new SocketException((int)SocketError.NotConnected);
        await stream.WriteAsync(buffer, cancellationToken);
        return buffer.Length;
    }
}
