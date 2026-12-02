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

        var connectLatency = SampleLatency(fromHost.Name, targetHostName);
        await _engine.DelayAsync(connectLatency, fromHost, cancellationToken);

        if (IsBlocked(fromHost.Name, targetHostName) || IsBlocked(targetHostName, fromHost.Name))
        {
            throw new SocketException((int)SocketError.HostUnreachable);
        }

        if (!_world.Hosts.TryGetValue(targetHostName, out var targetHost) || !targetHost.IsRunning)
        {
            throw new SocketException((int)SocketError.ConnectionRefused);
        }

        if (!_listeners.TryGetValue(new EndpointKey(targetHostName, port), out var listener) || !listener.IsListening)
        {
            throw new SocketException((int)SocketError.ConnectionRefused);
        }

        var (clientStream, serverStream) = SimStream.CreatePair(_engine, this, fromHost, targetHost);
        _engine.EnqueueReady(targetHost, () => listener.EnqueueIncoming(serverStream));
        return clientStream;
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

    internal bool ShouldDropPacket(string fromHost, string toHost)
    {
        var link = _links.TryGetValue(new LinkKey(fromHost, toHost), out var custom) ? custom : DefaultLink;
        return link.PacketDropProbability > 0.0 && _engine.Random.NextBool(link.PacketDropProbability);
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
