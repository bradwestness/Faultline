using System.Collections;
using System.Net;
using System.Net.Sockets;
using Faultline.Network;

namespace Faultline.Interception;

/// <summary>
/// Interception targets for <see cref="Socket"/> options, metadata properties, <see cref="Socket.Select"/>,
/// and <see cref="NetworkStream"/> constructors wrapping a <see cref="Socket"/>.
/// Collaborates with <see cref="SimSocketHooks"/> so socket-based drivers (such as Npgsql)
/// run transparently over <see cref="SimNetwork"/> without touching OS handles.
/// </summary>
public static class SimSocketOptionHooks
{
    public static NetworkStream CreateNetworkStream(Socket socket)
        => CreateNetworkStream(socket, FileAccess.ReadWrite, ownsSocket: false);

    public static NetworkStream CreateNetworkStream(Socket socket, bool ownsSocket)
        => CreateNetworkStream(socket, FileAccess.ReadWrite, ownsSocket);

    public static NetworkStream CreateNetworkStream(Socket socket, FileAccess access)
        => CreateNetworkStream(socket, access, ownsSocket: false);

    public static NetworkStream CreateNetworkStream(Socket socket, FileAccess access, bool ownsSocket)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (!SimSocketHooks.TryGetState(socket, out var state))
        {
            return new NetworkStream(socket, access, ownsSocket);
        }

        if (state.Stream is null)
        {
            throw new IOException("The operation is not allowed on non-connected sockets.");
        }

        return SimNetworkStream.Create(state.Stream);
    }

    public static AddressFamily GetAddressFamily(Socket socket)
    {
        ArgumentNullException.ThrowIfNull(socket);
        return SimSocketHooks.TryGetState(socket, out var state)
            ? state.AddressFamily
            : socket.AddressFamily;
    }

    public static bool GetConnected(Socket socket)
    {
        ArgumentNullException.ThrowIfNull(socket);
        return SimSocketHooks.TryGetState(socket, out var state)
            ? state.Stream is not null
            : socket.Connected;
    }

    public static EndPoint? GetRemoteEndPoint(Socket socket)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (SimSocketHooks.TryGetState(socket, out var state))
        {
            return state.Stream is { } stream
                ? new IPEndPoint(stream.RemoteAddress, state.RemotePort)
                : null;
        }

        return socket.RemoteEndPoint;
    }

    public static EndPoint? GetLocalEndPoint(Socket socket)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (SimSocketHooks.TryGetState(socket, out var state))
        {
            var address = state.Stream?.LocalAddress ?? state.OriginHost?.Address ?? IPAddress.Loopback;
            return new IPEndPoint(address, state.BoundPort);
        }

        return socket.LocalEndPoint;
    }

    public static int GetAvailable(Socket socket)
    {
        ArgumentNullException.ThrowIfNull(socket);
        return SimSocketHooks.TryGetState(socket, out var state)
            ? state.Stream?.BufferedByteCount ?? 0
            : socket.Available;
    }

    public static bool Poll(Socket socket, int microSeconds, SelectMode mode)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (SimSocketHooks.TryGetState(socket, out var state))
        {
            return EvaluatePoll(state, mode);
        }

        return socket.Poll(microSeconds, mode);
    }

    public static bool Poll(Socket socket, TimeSpan timeout, SelectMode mode)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (SimSocketHooks.TryGetState(socket, out var state))
        {
            return EvaluatePoll(state, mode);
        }

        return socket.Poll(timeout, mode);
    }

    public static bool GetNoDelay(Socket socket)
    {
        ArgumentNullException.ThrowIfNull(socket);
        return SimSocketHooks.TryGetState(socket, out var state)
            ? state.NoDelay
            : socket.NoDelay;
    }

    public static void SetNoDelay(Socket socket, bool value)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (SimSocketHooks.TryGetState(socket, out var state))
        {
            state.NoDelay = value;
            return;
        }

        socket.NoDelay = value;
    }

    public static bool GetBlocking(Socket socket)
    {
        ArgumentNullException.ThrowIfNull(socket);
        return SimSocketHooks.TryGetState(socket, out var state)
            ? state.Blocking
            : socket.Blocking;
    }

    public static void SetBlocking(Socket socket, bool value)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (SimSocketHooks.TryGetState(socket, out var state))
        {
            state.Blocking = value;
            return;
        }

        socket.Blocking = value;
    }

    public static int GetReceiveTimeout(Socket socket)
    {
        ArgumentNullException.ThrowIfNull(socket);
        return SimSocketHooks.TryGetState(socket, out var state)
            ? state.ReceiveTimeout
            : socket.ReceiveTimeout;
    }

    public static void SetReceiveTimeout(Socket socket, int value)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (SimSocketHooks.TryGetState(socket, out var state))
        {
            state.ReceiveTimeout = value;
            return;
        }

        socket.ReceiveTimeout = value;
    }

    public static int GetSendTimeout(Socket socket)
    {
        ArgumentNullException.ThrowIfNull(socket);
        return SimSocketHooks.TryGetState(socket, out var state)
            ? state.SendTimeout
            : socket.SendTimeout;
    }

    public static void SetSendTimeout(Socket socket, int value)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (SimSocketHooks.TryGetState(socket, out var state))
        {
            state.SendTimeout = value;
            return;
        }

        socket.SendTimeout = value;
    }

    public static int GetReceiveBufferSize(Socket socket)
    {
        ArgumentNullException.ThrowIfNull(socket);
        return SimSocketHooks.TryGetState(socket, out var state)
            ? state.ReceiveBufferSize
            : socket.ReceiveBufferSize;
    }

    public static void SetReceiveBufferSize(Socket socket, int value)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (SimSocketHooks.TryGetState(socket, out var state))
        {
            state.ReceiveBufferSize = value;
            return;
        }

        socket.ReceiveBufferSize = value;
    }

    public static int GetSendBufferSize(Socket socket)
    {
        ArgumentNullException.ThrowIfNull(socket);
        return SimSocketHooks.TryGetState(socket, out var state)
            ? state.SendBufferSize
            : socket.SendBufferSize;
    }

    public static void SetSendBufferSize(Socket socket, int value)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (SimSocketHooks.TryGetState(socket, out var state))
        {
            state.SendBufferSize = value;
            return;
        }

        socket.SendBufferSize = value;
    }

    public static void SetSocketOption(Socket socket, SocketOptionLevel optionLevel, SocketOptionName optionName, bool optionValue)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (SimSocketHooks.TryGetState(socket, out _))
        {
            return;
        }

        socket.SetSocketOption(optionLevel, optionName, optionValue);
    }

    public static void SetSocketOption(Socket socket, SocketOptionLevel optionLevel, SocketOptionName optionName, int optionValue)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (SimSocketHooks.TryGetState(socket, out _))
        {
            return;
        }

        socket.SetSocketOption(optionLevel, optionName, optionValue);
    }

    public static void SetSocketOption(Socket socket, SocketOptionLevel optionLevel, SocketOptionName optionName, object optionValue)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (SimSocketHooks.TryGetState(socket, out _))
        {
            return;
        }

        socket.SetSocketOption(optionLevel, optionName, optionValue);
    }

    public static void SetSocketOption(Socket socket, SocketOptionLevel optionLevel, SocketOptionName optionName, byte[] optionValue)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (SimSocketHooks.TryGetState(socket, out _))
        {
            return;
        }

        socket.SetSocketOption(optionLevel, optionName, optionValue);
    }

    public static object? GetSocketOption(Socket socket, SocketOptionLevel optionLevel, SocketOptionName optionName)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (SimSocketHooks.TryGetState(socket, out var state))
        {
            return optionName switch
            {
                SocketOptionName.Error => state.Stream is not null ? 0 : (int)SocketError.NotConnected,
                SocketOptionName.NoDelay => state.NoDelay ? 1 : 0,
                _ => 0,
            };
        }

        return socket.GetSocketOption(optionLevel, optionName);
    }

    public static void GetSocketOption(Socket socket, SocketOptionLevel optionLevel, SocketOptionName optionName, byte[] optionValue)
    {
        ArgumentNullException.ThrowIfNull(socket);
        ArgumentNullException.ThrowIfNull(optionValue);
        if (SimSocketHooks.TryGetState(socket, out _))
        {
            Array.Clear(optionValue);
            return;
        }

        socket.GetSocketOption(optionLevel, optionName, optionValue);
    }

    public static byte[] GetSocketOption(Socket socket, SocketOptionLevel optionLevel, SocketOptionName optionName, int optionLength)
    {
        ArgumentNullException.ThrowIfNull(socket);
        if (SimSocketHooks.TryGetState(socket, out _))
        {
            return new byte[optionLength];
        }

        return socket.GetSocketOption(optionLevel, optionName, optionLength);
    }

    public static void Select(IList? checkRead, IList? checkWrite, IList? checkError, int microSeconds)
    {
        if (!ContainsVirtualSocket(checkRead) && !ContainsVirtualSocket(checkWrite) && !ContainsVirtualSocket(checkError))
        {
            Socket.Select(checkRead, checkWrite, checkError, microSeconds);
            return;
        }

        FilterVirtualList(checkRead, static state => state.Stream is { HasBufferedData: true });
        FilterVirtualList(checkWrite, static state => state.Stream is not null);
        checkError?.Clear();
    }

    public static void Select(IList? checkRead, IList? checkWrite, IList? checkError, TimeSpan timeout)
    {
        if (!ContainsVirtualSocket(checkRead) && !ContainsVirtualSocket(checkWrite) && !ContainsVirtualSocket(checkError))
        {
            Socket.Select(checkRead, checkWrite, checkError, timeout);
            return;
        }

        FilterVirtualList(checkRead, static state => state.Stream is { HasBufferedData: true });
        FilterVirtualList(checkWrite, static state => state.Stream is not null);
        checkError?.Clear();
    }

    private static bool EvaluatePoll(SimSocketHooks.SimSocketState state, SelectMode mode)
        => mode switch
        {
            SelectMode.SelectRead => state.Stream is { HasBufferedData: true } or null,
            SelectMode.SelectWrite => state.Stream is not null,
            SelectMode.SelectError => false,
            _ => false,
        };

    private static bool ContainsVirtualSocket(IList? list)
    {
        if (list is null)
        {
            return false;
        }

        for (var i = 0; i < list.Count; i++)
        {
            if (list[i] is Socket socket && SimSocketHooks.TryGetState(socket, out _))
            {
                return true;
            }
        }

        return false;
    }

    private static void FilterVirtualList(IList? list, Func<SimSocketHooks.SimSocketState, bool> predicate)
    {
        if (list is null)
        {
            return;
        }

        for (var i = list.Count - 1; i >= 0; i--)
        {
            if (list[i] is not Socket socket
                || !SimSocketHooks.TryGetState(socket, out var state)
                || !predicate(state))
            {
                list.RemoveAt(i);
            }
        }
    }
}
