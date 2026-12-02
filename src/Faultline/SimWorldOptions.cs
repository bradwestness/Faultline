namespace Faultline;

public enum SimSchedulingPolicy
{
    /// <summary>
    /// Picks the next ready continuation using the simulation's seeded PRNG to explore interleavings.
    /// </summary>
    RandomInterleaving,

    /// <summary>
    /// Executes ready continuations strictly in FIFO order.
    /// </summary>
    Fifo,
}

public sealed record SimWorldOptions
{
    /// <summary>
    /// Deterministic seed controlling all scheduling interleavings, randomness, and fault injection.
    /// </summary>
    public ulong Seed { get; init; } = 1;

    /// <summary>
    /// Initial virtual UTC timestamp when the simulation begins.
    /// </summary>
    public DateTimeOffset StartTime { get; init; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Maximum virtual duration the simulation may advance before throwing <see cref="SimTimeoutException"/>.
    /// </summary>
    public TimeSpan MaxSimDuration { get; init; } = TimeSpan.FromHours(1);

    /// <summary>
    /// Maximum number of simulation steps before throwing <see cref="SimTimeoutException"/>.
    /// </summary>
    public long MaxSteps { get; init; } = 10_000_000;

    /// <summary>
    /// Strategy for selecting among simultaneously ready continuations.
    /// </summary>
    public SimSchedulingPolicy SchedulingPolicy { get; init; } = SimSchedulingPolicy.RandomInterleaving;

    /// <summary>
    /// When enabled, records a bounded timeline of host, timer, and network events on <see cref="SimWorld.Trace"/>.
    /// </summary>
    public bool EnableTracing { get; init; }

    /// <summary>
    /// Maximum number of trace entries retained when <see cref="EnableTracing"/> is true.
    /// </summary>
    public int TraceCapacity { get; init; } = 512;
}
