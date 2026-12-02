namespace Faultline.Network;

/// <summary>
/// Per-link network simulation parameters between two virtual hosts.
/// </summary>
public sealed class SimLinkConfig
{
    public TimeSpan MinLatency { get; set; } = TimeSpan.FromMilliseconds(1);

    public TimeSpan MaxLatency { get; set; } = TimeSpan.FromMilliseconds(5);

    public double PacketDropProbability { get; set; }

    public double PacketDuplicateProbability { get; set; }

    /// <summary>
    /// Optional per-link bandwidth cap in bytes per second (0 = unlimited).
    /// When positive, adds deterministic serialization delay proportional to payload size.
    /// </summary>
    public long BandwidthBytesPerSecond { get; set; }

    public bool IsPartitioned { get; set; }

    internal SimLinkConfig Clone() => new()
    {
        MinLatency = MinLatency,
        MaxLatency = MaxLatency,
        PacketDropProbability = PacketDropProbability,
        PacketDuplicateProbability = PacketDuplicateProbability,
        BandwidthBytesPerSecond = BandwidthBytesPerSecond,
        IsPartitioned = IsPartitioned,
    };
}
