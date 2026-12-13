namespace Faultline.Network;

/// <summary>
/// Manages per-link fault configuration (latency, drops, duplication, bandwidth),
/// directional/symmetric partitions, and host isolation for a <see cref="SimNetwork"/>.
/// </summary>
internal sealed class SimNetworkTopology(SimEngine engine)
{
    private readonly record struct LinkKey(string From, string To);

    private readonly Dictionary<LinkKey, SimLinkConfig> _links = [];
    private readonly HashSet<string> _isolatedHosts = new(StringComparer.Ordinal);

    public SimLinkConfig DefaultLink { get; } = new();

    public void Partition(string hostA, string hostB)
    {
        PartitionOneWay(hostA, hostB);
        PartitionOneWay(hostB, hostA);
    }

    public void PartitionOneWay(string fromHost, string toHost)
    {
        SimResourceKeys.RecordNetworkLinkWrite(engine, fromHost, toHost);
        GetOrCreateLink(fromHost, toHost).IsPartitioned = true;
        engine.RecordTrace(null, "net", $"partition {fromHost} -> {toHost}");
    }

    public void Isolate(string host)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        SimResourceKeys.RecordHostIsolationWrite(engine, host);
        _isolatedHosts.Add(host);
        engine.RecordTrace(host, "net", "isolated");
    }

    public void Heal(string hostA, string hostB)
    {
        SimResourceKeys.RecordNetworkHeal(engine, hostA, hostB);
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

        engine.RecordTrace(null, "net", $"healed {hostA} <-> {hostB}");
    }

    public void HealAll()
    {
        SimResourceKeys.RecordNetworkTopologyWrite(engine);
        _isolatedHosts.Clear();
        foreach (var link in _links.Values)
        {
            link.IsPartitioned = false;
        }

        engine.RecordTrace(null, "net", "healed all partitions");
    }

    public void SetLatency(string fromHost, string toHost, TimeSpan minLatency, TimeSpan maxLatency)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(minLatency, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLatency, minLatency);
        SimResourceKeys.RecordNetworkLinkWrite(engine, fromHost, toHost);
        var link = GetOrCreateLink(fromHost, toHost);
        link.MinLatency = minLatency;
        link.MaxLatency = maxLatency;
    }

    public void SetDropRate(string fromHost, string toHost, double probability)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(probability);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(probability, 1.0);
        SimResourceKeys.RecordNetworkLinkWrite(engine, fromHost, toHost);
        GetOrCreateLink(fromHost, toHost).PacketDropProbability = probability;
    }

    public void SetDuplicateRate(string fromHost, string toHost, double probability)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(probability);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(probability, 1.0);
        SimResourceKeys.RecordNetworkLinkWrite(engine, fromHost, toHost);
        GetOrCreateLink(fromHost, toHost).PacketDuplicateProbability = probability;
    }

    public void SetBandwidth(string fromHost, string toHost, long bytesPerSecond)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytesPerSecond);
        SimResourceKeys.RecordNetworkLinkWrite(engine, fromHost, toHost);
        GetOrCreateLink(fromHost, toHost).BandwidthBytesPerSecond = bytesPerSecond;
    }

    public bool IsBlocked(string fromHost, string toHost)
    {
        if (string.Equals(fromHost, toHost, StringComparison.Ordinal))
        {
            return false;
        }

        SimResourceKeys.RecordNetworkLinkRead(engine, fromHost, toHost);
        if (_isolatedHosts.Contains(fromHost) || _isolatedHosts.Contains(toHost))
        {
            return true;
        }

        return _links.TryGetValue(new LinkKey(fromHost, toHost), out var link) && link.IsPartitioned;
    }

    public TimeSpan SampleLatency(string fromHost, string toHost)
    {
        SimResourceKeys.RecordNetworkLinkRead(engine, fromHost, toHost);
        var link = GetLinkOrDefault(fromHost, toHost);
        if (link.MinLatency >= link.MaxLatency)
        {
            return link.MinLatency;
        }

        return engine.Random.NextTimeSpan(link.MinLatency, link.MaxLatency);
    }

    public TimeSpan SampleDeliveryDelay(string fromHost, string toHost, int payloadBytes)
    {
        var baseLatency = SampleLatency(fromHost, toHost);
        var link = GetLinkOrDefault(fromHost, toHost);
        if (link.BandwidthBytesPerSecond <= 0 || payloadBytes <= 0)
        {
            return baseLatency;
        }

#pragma warning disable FE0415 // Bounded serialization delay ticks from positive bandwidth
        var txTicks = (long)Math.Ceiling((double)payloadBytes / link.BandwidthBytesPerSecond * TimeSpan.TicksPerSecond);
#pragma warning restore FE0415
        return baseLatency + TimeSpan.FromTicks(txTicks);
    }

    public bool ShouldDropPacket(string fromHost, string toHost)
    {
        SimResourceKeys.RecordNetworkLinkRead(engine, fromHost, toHost);
        var link = GetLinkOrDefault(fromHost, toHost);
        if (link.PacketDropProbability <= 0.0)
        {
            return false;
        }

        return engine.Random.NextBool(link.PacketDropProbability);
    }

    public bool ShouldDuplicatePacket(string fromHost, string toHost)
    {
        SimResourceKeys.RecordNetworkLinkRead(engine, fromHost, toHost);
        var link = GetLinkOrDefault(fromHost, toHost);
        if (link.PacketDuplicateProbability <= 0.0)
        {
            return false;
        }

        return engine.Random.NextBool(link.PacketDuplicateProbability);
    }

    private SimLinkConfig GetLinkOrDefault(string fromHost, string toHost)
        => _links.TryGetValue(new LinkKey(fromHost, toHost), out var custom) ? custom : DefaultLink;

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
