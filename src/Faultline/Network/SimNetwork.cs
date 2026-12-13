using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;

namespace Faultline.Network;

/// <summary>
/// In-memory virtual network router supporting per-link latency, packet drop rates,
/// symmetric/asymmetric partitions, and deterministic connection delivery.
/// </summary>
public sealed class SimNetwork
{
    private readonly record struct EndpointKey(string Host, int Port);

    private readonly SimWorld _world;
    private readonly SimEngine _engine;
    private readonly SimNetworkTopology _topology;
    private readonly Dictionary<EndpointKey, SimListener> _listeners = [];
    private readonly Dictionary<EndpointKey, SimUdpSocket> _udpSockets = [];
    private readonly Dictionary<IPAddress, List<SimUdpSocket>> _multicastGroups = [];
    private readonly Dictionary<string, int> _nextEphemeralPort = new(StringComparer.Ordinal);

    internal SimNetwork(SimWorld world, SimEngine engine)
    {
        _world = world;
        _engine = engine;
        _topology = new SimNetworkTopology(engine);
    }

    public SimLinkConfig DefaultLink => _topology.DefaultLink;

    public void Partition(string hostA, string hostB) => _topology.Partition(hostA, hostB);

    public void PartitionOneWay(string fromHost, string toHost) => _topology.PartitionOneWay(fromHost, toHost);

    public void Isolate(string host) => _topology.Isolate(host);

    public void Heal(string hostA, string hostB) => _topology.Heal(hostA, hostB);

    public void HealAll() => _topology.HealAll();

    public void SetLatency(string fromHost, string toHost, TimeSpan minLatency, TimeSpan maxLatency)
        => _topology.SetLatency(fromHost, toHost, minLatency, maxLatency);

    public void SetDropRate(string fromHost, string toHost, double probability)
        => _topology.SetDropRate(fromHost, toHost, probability);

    public void SetDuplicateRate(string fromHost, string toHost, double probability)
        => _topology.SetDuplicateRate(fromHost, toHost, probability);

    public void SetBandwidth(string fromHost, string toHost, long bytesPerSecond)
        => _topology.SetBandwidth(fromHost, toHost, bytesPerSecond);

    public SimUdpSocket BindUdp(SimHost host, int port)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentOutOfRangeException.ThrowIfNegative(port);
        EnsureHostActive(host);

        if (port == 0)
        {
            _engine.RecordResourceAccess(SimResourceKeys.ForUdpEndpoint(host.HostId, 0), isWrite: true);
        }

        var boundPort = port == 0 ? AllocateEphemeralUdpPort(host.Name) : port;
        _engine.RecordResourceAccess(SimResourceKeys.ForUdpEndpoint(host.HostId, boundPort), isWrite: true);
        var key = new EndpointKey(host.Name, boundPort);
        if (_udpSockets.ContainsKey(key))
        {
            throw new SocketException((int)SocketError.AddressAlreadyInUse);
        }

        var socket = new SimUdpSocket(_engine, this, host, boundPort);
        _udpSockets.Add(key, socket);
        host.TrackUdpSocket(socket);
        return socket;
    }

    internal void JoinMulticastGroup(SimUdpSocket socket, IPAddress multicastAddress)
    {
        if (!IsMulticastAddress(multicastAddress))
        {
            throw new SocketException((int)SocketError.InvalidArgument);
        }

        _engine.RecordResourceAccess(SimResourceKeys.ForMulticast(multicastAddress), isWrite: true);
        if (!_multicastGroups.TryGetValue(multicastAddress, out var members))
        {
            members = [];
            _multicastGroups.Add(multicastAddress, members);
        }

        if (!members.Contains(socket))
        {
            members.Add(socket);
            _engine.RecordTrace(socket.HostName, "udp", $"join multicast {multicastAddress}:{socket.Port}");
        }
    }

    internal void DropMulticastGroup(SimUdpSocket socket, IPAddress multicastAddress)
    {
        _engine.RecordResourceAccess(SimResourceKeys.ForMulticast(multicastAddress), isWrite: true);
        if (_multicastGroups.TryGetValue(multicastAddress, out var members))
        {
            if (members.Remove(socket))
            {
                _engine.RecordTrace(socket.HostName, "udp", $"drop multicast {multicastAddress}:{socket.Port}");
            }

            if (members.Count == 0)
            {
                _multicastGroups.Remove(multicastAddress);
            }
        }
    }

    internal void SendDatagram(SimHost fromHost, int fromPort, string targetHostName, int targetPort, ReadOnlyMemory<byte> payload)
    {
        EnsureHostActive(fromHost);
        if (IPAddress.TryParse(targetHostName, out var parsedIp) && IsMulticastAddress(parsedIp))
        {
            SendMulticastDatagram(fromHost, fromPort, parsedIp, targetPort, payload);
            return;
        }

        var resolvedTarget = ResolveTargetHostName(fromHost, targetHostName);
        if (IsBlocked(fromHost.Name, resolvedTarget) || ShouldDropPacket(fromHost.Name, resolvedTarget))
        {
            return;
        }

        if (!_world.Hosts.TryGetValue(resolvedTarget, out var targetHost))
        {
            return;
        }

        _engine.RecordResourceAccess(SimResourceKeys.ForHostLifecycle(targetHost.HostId), isWrite: false);
        if (!targetHost.IsRunning)
        {
            return;
        }

        _engine.RecordResourceAccess(SimResourceKeys.ForUdpEndpoint(targetHost.HostId, targetPort), isWrite: true);
        if (!_udpSockets.TryGetValue(new EndpointKey(resolvedTarget, targetPort), out var targetSocket) || !targetSocket.IsOpen)
        {
            return;
        }

        ScheduleDatagramDelivery(fromHost, fromPort, targetHost, targetSocket, payload);
    }

    internal void UnbindUdp(SimUdpSocket socket)
    {
        _engine.RecordResourceAccess(SimResourceKeys.ForUdpEndpoint(socket.HostId, socket.Port), isWrite: true);
        _udpSockets.Remove(new EndpointKey(socket.HostName, socket.Port));
        foreach (var (address, members) in _multicastGroups)
        {
            if (members.Remove(socket))
            {
                _engine.RecordResourceAccess(SimResourceKeys.ForMulticast(address), isWrite: true);
            }
        }
    }

    private void SendMulticastDatagram(
        SimHost fromHost,
        int fromPort,
        IPAddress multicastAddress,
        int targetPort,
        ReadOnlyMemory<byte> payload)
    {
        _engine.RecordResourceAccess(SimResourceKeys.ForMulticast(multicastAddress), isWrite: true);
        if (!_multicastGroups.TryGetValue(multicastAddress, out var members) || members.Count == 0)
        {
            return;
        }

        foreach (var member in members.ToArray())
        {
            if (!member.IsOpen || member.Port != targetPort)
            {
                continue;
            }

            if (string.Equals(member.HostName, fromHost.Name, StringComparison.Ordinal) && !member.MulticastLoopback)
            {
                continue;
            }

            if (IsBlocked(fromHost.Name, member.HostName) || ShouldDropPacket(fromHost.Name, member.HostName))
            {
                continue;
            }

            if (!_world.Hosts.TryGetValue(member.HostName, out var targetHost) || !targetHost.IsRunning)
            {
                continue;
            }

            ScheduleDatagramDelivery(fromHost, fromPort, targetHost, member, payload);
        }
    }

    private void ScheduleDatagramDelivery(
        SimHost fromHost,
        int fromPort,
        SimHost targetHost,
        SimUdpSocket targetSocket,
        ReadOnlyMemory<byte> payload)
    {
        var copy = ImmutableArray.Create(payload.Span);
        EnqueueDatagramTimer(fromHost, fromPort, targetHost, targetSocket, copy);
        if (ShouldDuplicatePacket(fromHost.Name, targetHost.Name))
        {
            EnqueueDatagramTimer(fromHost, fromPort, targetHost, targetSocket, copy);
        }
    }

    private void EnqueueDatagramTimer(
        SimHost fromHost,
        int fromPort,
        SimHost targetHost,
        SimUdpSocket targetSocket,
        ImmutableArray<byte> copy)
    {
        var delay = SampleDeliveryDelay(fromHost.Name, targetHost.Name, copy.Length);
        _engine.ScheduleTimer(
            delay,
            targetHost,
            () =>
            {
                if (targetHost.IsRunning)
                {
                    targetSocket.Deliver(new SimDatagram(fromHost.Name, fromPort, copy));
                }
            },
            SimEventKind.Io);
    }

    private int AllocateEphemeralUdpPort(string hostName)
    {
        var next = _nextEphemeralPort.TryGetValue(hostName, out var current) ? current : 49152;
        while (_udpSockets.ContainsKey(new EndpointKey(hostName, next)))
        {
            next++;
        }

        _nextEphemeralPort[hostName] = next + 1;
        return next;
    }

    private static bool IsMulticastAddress(IPAddress address)
    {
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return address.IsIPv6Multicast;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            Span<byte> bytes = stackalloc byte[4];
            if (address.TryWriteBytes(bytes, out var written) && written == 4)
            {
                return (bytes[0] & 0xF0) == 0xE0;
            }
        }

        return false;
    }

    public bool IsBlocked(string fromHost, string toHost) => _topology.IsBlocked(fromHost, toHost);

    public SimListener Listen(SimHost host, int port)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(port, 0);
        EnsureHostActive(host);

        _engine.RecordResourceAccess(SimResourceKeys.ForTcpListener(host.HostId, port), isWrite: true);
        var key = new EndpointKey(host.Name, port);
        if (_listeners.ContainsKey(key))
        {
            throw new SocketException((int)SocketError.AddressAlreadyInUse);
        }

        var listener = new SimListener(_engine, this, host, port);
        _listeners.Add(key, listener);
        host.TrackListener(listener);
        return listener;
    }

    public async Task<SimStream> ConnectAsync(
        SimHost fromHost,
        string targetHostName,
        int port,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fromHost);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetHostName);
        EnsureHostActive(fromHost);

        var resolvedHostName = ResolveTargetHostName(fromHost, targetHostName);
        var connectLatency = SampleLatency(fromHost.Name, resolvedHostName);
        await _engine.DelayAsync(connectLatency, fromHost, SimEventKind.Io, cancellationToken);
        EnsureHostActive(fromHost);

        if (IsBlocked(fromHost.Name, resolvedHostName) || IsBlocked(resolvedHostName, fromHost.Name))
        {
            throw new SocketException((int)SocketError.HostUnreachable);
        }

        if (!_world.Hosts.TryGetValue(resolvedHostName, out var targetHost))
        {
            throw new SocketException((int)SocketError.ConnectionRefused);
        }

        _engine.RecordResourceAccess(SimResourceKeys.ForHostLifecycle(targetHost.HostId), isWrite: false);
        if (!targetHost.IsRunning)
        {
            throw new SocketException((int)SocketError.ConnectionRefused);
        }

        _engine.RecordResourceAccess(SimResourceKeys.ForTcpListener(targetHost.HostId, port), isWrite: true);
        if (!_listeners.TryGetValue(new EndpointKey(resolvedHostName, port), out var listener) || !listener.IsListening)
        {
            throw new SocketException((int)SocketError.ConnectionRefused);
        }

        var (clientStream, serverStream) = SimStream.CreatePair(_engine, this, fromHost, targetHost);
        _engine.EnqueueReady(targetHost, () => listener.EnqueueIncoming(serverStream));
        return clientStream;
    }

    internal string ResolveTargetHostName(SimHost fromHost, string hostOrAddress)
    {
        if (_world.Hosts.ContainsKey(hostOrAddress))
        {
            return hostOrAddress;
        }

        if (string.Equals(hostOrAddress, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return fromHost.Name;
        }

        if (IPAddress.TryParse(hostOrAddress, out var address))
        {
            if (IPAddress.IsLoopback(address))
            {
                return fromHost.Name;
            }

            foreach (var host in _world.Hosts.Values)
            {
                if (host.Address.Equals(address))
                {
                    return host.Name;
                }
            }
        }

        return hostOrAddress;
    }

    internal TimeSpan SampleLatency(string fromHost, string toHost) => _topology.SampleLatency(fromHost, toHost);

    internal TimeSpan SampleDeliveryDelay(string fromHost, string toHost, int payloadBytes)
        => _topology.SampleDeliveryDelay(fromHost, toHost, payloadBytes);

    internal bool ShouldDropPacket(string fromHost, string toHost) => _topology.ShouldDropPacket(fromHost, toHost);

    internal bool ShouldDuplicatePacket(string fromHost, string toHost) => _topology.ShouldDuplicatePacket(fromHost, toHost);

    internal void UnbindListener(SimListener listener)
    {
        _engine.RecordResourceAccess(SimResourceKeys.ForTcpListener(listener.HostId, listener.Port), isWrite: true);
        _listeners.Remove(new EndpointKey(listener.HostName, listener.Port));
    }

    private static void EnsureHostActive(SimHost host)
    {
        host.ThrowIfStaleContext();
        if (host.IsCrashed)
        {
            throw new InvalidOperationException($"Simulated host '{host.Name}' has crashed.");
        }
    }
}
