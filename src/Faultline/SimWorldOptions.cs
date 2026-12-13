using System.Globalization;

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
    /// Maximum re-entrant nesting depth for synchronous preemption points (<see cref="Sim.Yield"/>).
    /// </summary>
    public int MaxSyncPreemptionDepth { get; init; } = 16;

    /// <summary>
    /// Strategy for selecting among simultaneously ready continuations.
    /// </summary>
    public SimSchedulingPolicy SchedulingPolicy { get; init; } = SimSchedulingPolicy.RandomInterleaving;

    /// <summary>
    /// Optional scripted schedule override (produced by bounded-preemption schedule exploration
    /// or parsed via <see cref="SimScheduleId.Parse(string)"/>). When set, <see cref="SimEngine"/>
    /// replays the exact scheduling decisions in this schedule and records all observed branching points.
    /// Mutually exclusive with <see cref="Pct"/>.
    /// </summary>
    public SimScheduleId? Schedule { get; init; }

    /// <summary>
    /// Optional Probabilistic Concurrency Testing (PCT) priority-change scheduler configuration.
    /// When set, <see cref="SimEngine"/> assigns randomized deterministic priorities to logical tasks,
    /// lowers priorities at <see cref="SimPctOptions.PriorityChangeDepth"/> - 1 random decision points,
    /// and records every non-default choice into <see cref="SimWorld.ExecutedSchedule"/> for exact replay.
    /// Mutually exclusive with <see cref="Schedule"/>.
    /// </summary>
    public SimPctOptions? Pct { get; init; }

    /// <summary>
    /// When <see langword="true"/>, records per-step resource accesses, lane wakeups, and candidate
    /// metadata so dynamic partial-order reduction (DPOR) can prune commutative interleavings via
    /// <see cref="SimWorld.ScheduleDependencies"/>. Defaults to <see langword="false"/> for zero overhead
    /// on standard runs.
    /// </summary>
    public bool TrackScheduleDependencies { get; init; }

    /// <summary>
    /// When <see langword="true"/>, advancing virtual time promotes all timers sharing the next
    /// due timestamp into the ready queue simultaneously so co-timed tasks can interleave at
    /// <see cref="Sim.Yield"/> preemption points. Defaults to <see langword="false"/> to preserve
    /// existing seed schedules; enabled by default in bounded-preemption exploration.
    /// </summary>
    public bool CoalesceSimultaneousTimers { get; init; }

    /// <summary>
    /// When <see langword="true"/> (the default), <see cref="SimWorld.Run(Func{SimWorld, Task})"/>
    /// throws <see cref="SimHostFaultException"/> if any host's entrypoint or unobserved
    /// <see cref="SimHost.RunTaskAsync(Func{Task})"/> task faulted during the run.
    /// Set to <see langword="false"/> for tests that intentionally expect a host to fault.
    /// </summary>
    public bool FailOnHostFault { get; init; } = true;

    /// <summary>
    /// Optional assemblies that must be stamped with <c>[FaultlineRewrittenAttribute]</c> before
    /// <see cref="SimWorld.Run(Func{SimWorld, Task})"/> begins. When any listed assembly is not
    /// rewritten, <see cref="SimWorld.Run(Func{SimWorld, Task})"/> throws <see cref="SimException"/>
    /// with remediation instructions instead of silently falling back to real BCL implementations.
    /// </summary>
    public IReadOnlyCollection<System.Reflection.Assembly>? RequiredRewrittenAssemblies { get; init; }

    /// <summary>
    /// When enabled, records a bounded timeline of host, timer, and network events on <see cref="SimWorld.Trace"/>.
    /// </summary>
    public bool EnableTracing { get; init; }

    /// <summary>
    /// Maximum number of trace entries retained when <see cref="EnableTracing"/> is true.
    /// </summary>
    public int TraceCapacity { get; init; } = 512;

    /// <summary>
    /// Builds options honoring <c>FAULTLINE_SEED</c> and <c>FAULTLINE_TRACE</c> environment variables.
    /// </summary>
    public static SimWorldOptions FromEnvironment(ulong defaultSeed = 1)
    {
        var seed = TryGetEnvironmentSeed() ?? defaultSeed;
        var traceEnv = Environment.GetEnvironmentVariable("FAULTLINE_TRACE");
        var enableTracing = string.Equals(traceEnv, "1", StringComparison.OrdinalIgnoreCase)
            || string.Equals(traceEnv, "true", StringComparison.OrdinalIgnoreCase);

        return new SimWorldOptions
        {
            Seed = seed,
            EnableTracing = enableTracing,
        };
    }

    public static ulong? TryGetEnvironmentSeed()
    {
        var raw = Environment.GetEnvironmentVariable("FAULTLINE_SEED");
        return ulong.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }
}
