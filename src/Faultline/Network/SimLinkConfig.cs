namespace Faultline.Network;

/// <summary>
/// Per-link network simulation parameters between two virtual hosts.
/// </summary>
public sealed class SimLinkConfig
{
    public TimeSpan MinLatency { get; set; } = TimeSpan.FromMilliseconds(1);

    public TimeSpan MaxLatency { get; set; } = TimeSpan.FromMilliseconds(5);

    public double PacketDropProbability { get; set; }

    public bool IsPartitioned { get; set; }

    internal SimLinkConfig Clone() => new()
    {
        MinLatency = MinLatency,
        MaxLatency = MaxLatency,
        PacketDropProbability = PacketDropProbability,
        IsPartitioned = IsPartitioned,
    };
}
