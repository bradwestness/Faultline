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
    private readonly record struct LinkKey(string From, string To);
    private readonly record struct EndpointKey(string Host, int Port);

    private readonly SimWorld _world;
    private readonly SimEngine _engine;
    private readonly Dictionary<LinkKey, SimLinkConfig> _links = [];
    private readonly Dictionary<EndpointKey, SimListener> _listeners = [];
    private readonly Dictionary<EndpointKey, SimUdpSocket> _udpSockets = [];
    private readonly HashSet<string> _isolatedHosts = new(StringComparer.Ordinal);

    internal SimNetwork(SimWorld world, SimEngine engine)
    {
        _world = world;
        _engine = engine;
    }

    public SimLinkConfig DefaultLink { get; } = new();

    public void Partition(string hostA, string hostB)
    {
        PartitionOneWay(hostA, hostB);
        PartitionOneWay(hostB, hostA);
    }

    public void PartitionOneWay(string fromHost, string toHost)
    {
        GetOrCreateLink(fromHost, toHost).IsPartitioned = true;
        _engine.RecordTrace(null, "net", $"partition {fromHost} -> {toHost}");
    }

    public void Isolate(string host)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        _isolatedHosts.Add(host);
        _engine.RecordTrace(host, "net", "isolated");
    }

    public void Heal(string hostA, string hostB)
    {
        _isolatedHosts.Remove(hostA);
        _isolatedHosts.Remove(hostB);
        if (_links.TryGetValue(new LinkKey(hostA, hostB), out var ab))
        {
            ab.IsPartitioned = false;
        }

        if (_links.TryGetValue(new LinkKey(hostB, hostA), out var ba))
        {
            ba.IsPartitioned = false;
        }

        _engine.RecordTrace(null, "net", $"healed {hostA} <-> {hostB}");
    }

    public void HealAll()
    {
        _isolatedHosts.Clear();
        foreach (var link in _links.Values)
        {
            link.IsPartitioned = false;
        }

        _engine.RecordTrace(null, "net", "healed all partitions");
    }

    public void SetLatency(string fromHost, string toHost, TimeSpan minLatency, TimeSpan maxLatency)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(minLatency, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLatency, minLatency);
        var link = GetOrCreateLink(fromHost, toHost);
        link.MinLatency = minLatency;
        link.MaxLatency = maxLatency;
    }

    public void SetDropRate(string fromHost, string toHost, double probability)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(probability);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(probability, 1.0);
        GetOrCreateLink(fromHost, toHost).PacketDropProbability = probability;
    }

    public void SetDuplicateRate(string fromHost, string toHost, double probability)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(probability);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(probability, 1.0);
        GetOrCreateLink(fromHost, toHost).PacketDuplicateProbability = probability;
    }

    public void SetBandwidth(string fromHost, string toHost, long bytesPerSecond)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytesPerSecond);
        GetOrCreateLink(fromHost, toHost).BandwidthBytesPerSecond = bytesPerSecond;
    }

    public SimUdpSocket BindUdp(SimHost host, int port)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(port, 0);

        var key = new EndpointKey(host.Name, port);
        if (_udpSockets.ContainsKey(key))
        {
            throw new SocketException((int)SocketError.AddressAlreadyInUse);
        }

        var socket = new SimUdpSocket(_engine, this, host, port);
        _udpSockets.Add(key, socket);
        host.TrackUdpSocket(socket);
        return socket;
    }

    internal void SendDatagram(SimHost fromHost, int fromPort, string targetHostName, int targetPort, ReadOnlyMemory<byte> payload)
    {
        if (IsBlocked(fromHost.Name, targetHostName) || ShouldDropPacket(fromHost.Name, targetHostName))
        {
            return;
        }

        if (!_world.Hosts.TryGetValue(targetHostName, out var targetHost) || !targetHost.IsRunning)
        {
            return;
        }

        if (!_udpSockets.TryGetValue(new EndpointKey(targetHostName, targetPort), out var targetSocket) || !targetSocket.IsOpen)
        {
            return;
        }

        var copy = ImmutableArray.Create(payload.Span);
        var delay = SampleDeliveryDelay(fromHost.Name, targetHostName, copy.Length);
        _engine.ScheduleTimer(
            delay,
            targetHost,
            () =>
            {
                if (targetHost.IsRunning && targetSocket.IsOpen)
                {
                    targetSocket.Deliver(new SimDatagram(fromHost.Name, fromPort, copy));
                }
            },
            SimEventKind.Io);

        if (ShouldDuplicatePacket(fromHost.Name, targetHostName))
        {
            var dupDelay = SampleDeliveryDelay(fromHost.Name, targetHostName, copy.Length);
            _engine.ScheduleTimer(
                dupDelay,
                targetHost,
                () =>
                {
                    if (targetHost.IsRunning && targetSocket.IsOpen)
                    {
                        targetSocket.Deliver(new SimDatagram(fromHost.Name, fromPort, copy));
                    }
                },
                SimEventKind.Io);
        }
    }

    internal void UnbindUdp(SimUdpSocket socket)
    {
        _udpSockets.Remove(new EndpointKey(socket.HostName, socket.Port));
    }

    public bool IsBlocked(string fromHost, string toHost)
    {
        if (string.Equals(fromHost, toHost, StringComparison.Ordinal))
        {
            return false;
        }

        if (_isolatedHosts.Contains(fromHost) || _isolatedHosts.Contains(toHost))
        {
            return true;
        }

        return _links.TryGetValue(new LinkKey(fromHost, toHost), out var link) && link.IsPartitioned;
    }

    public SimListener Listen(SimHost host, int port)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(port, 0);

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

        var resolvedHostName = ResolveTargetHostName(fromHost, targetHostName);
        var connectLatency = SampleLatency(fromHost.Name, resolvedHostName);
        await _engine.DelayAsync(connectLatency, fromHost, SimEventKind.Io, cancellationToken);

        if (IsBlocked(fromHost.Name, resolvedHostName) || IsBlocked(resolvedHostName, fromHost.Name))
        {
            throw new SocketException((int)SocketError.HostUnreachable);
        }

        if (!_world.Hosts.TryGetValue(resolvedHostName, out var targetHost) || !targetHost.IsRunning)
        {
            throw new SocketException((int)SocketError.ConnectionRefused);
        }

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

    internal TimeSpan SampleLatency(string fromHost, string toHost)
    {
        var link = _links.TryGetValue(new LinkKey(fromHost, toHost), out var custom) ? custom : DefaultLink;
        if (link.MinLatency >= link.MaxLatency)
        {
            return link.MinLatency;
        }

        return _engine.Random.NextTimeSpan(link.MinLatency, link.MaxLatency);
    }

    internal TimeSpan SampleDeliveryDelay(string fromHost, string toHost, int payloadBytes)
    {
        var baseLatency = SampleLatency(fromHost, toHost);
        var link = _links.TryGetValue(new LinkKey(fromHost, toHost), out var custom) ? custom : DefaultLink;
        if (link.BandwidthBytesPerSecond <= 0 || payloadBytes <= 0)
        {
            return baseLatency;
        }

#pragma warning disable FE0415 // Bounded serialization delay ticks from positive bandwidth
        var txTicks = (long)Math.Ceiling((double)payloadBytes / link.BandwidthBytesPerSecond * TimeSpan.TicksPerSecond);
#pragma warning restore FE0415
        return baseLatency + TimeSpan.FromTicks(txTicks);
    }

    internal bool ShouldDropPacket(string fromHost, string toHost)
    {
        var link = _links.TryGetValue(new LinkKey(fromHost, toHost), out var custom) ? custom : DefaultLink;
        return link.PacketDropProbability > 0.0 && _engine.Random.NextBool(link.PacketDropProbability);
    }

    internal bool ShouldDuplicatePacket(string fromHost, string toHost)
    {
        var link = _links.TryGetValue(new LinkKey(fromHost, toHost), out var custom) ? custom : DefaultLink;
        return link.PacketDuplicateProbability > 0.0 && _engine.Random.NextBool(link.PacketDuplicateProbability);
    }

    internal void UnbindListener(SimListener listener)
    {
        _listeners.Remove(new EndpointKey(listener.HostName, listener.Port));
    }

    private SimLinkConfig GetOrCreateLink(string fromHost, string toHost)
    {
        var key = new LinkKey(fromHost, toHost);
        if (!_links.TryGetValue(key, out var link))
        {
            link = DefaultLink.Clone();
            _links.Add(key, link);
        }

        return link;
    }
}
