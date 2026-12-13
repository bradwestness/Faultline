using System.Collections.Immutable;
using System.Globalization;

namespace Faultline.Testing;

internal enum SimFaultLifecycleKind
{
    None,
    Crash,
    Restart,
}

/// <summary>
/// Represents a single deterministic fault action scheduled at a virtual offset from the start of a simulation.
/// </summary>
public sealed record SimFaultAction(
    TimeSpan At,
    string Description,
    Action<SimWorld> Apply)
{
    internal SimFaultLifecycleKind LifecycleKind { get; init; }

    internal string? LifecycleHost { get; init; }
    public static SimFaultAction Partition(TimeSpan at, string hostA, string hostB)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(at, TimeSpan.Zero);
        ArgumentException.ThrowIfNullOrWhiteSpace(hostA);
        ArgumentException.ThrowIfNullOrWhiteSpace(hostB);
        return new(at, $"Partition({hostA} <-> {hostB})", sim => sim.Network.Partition(hostA, hostB));
    }

    public static SimFaultAction PartitionOneWay(TimeSpan at, string fromHost, string toHost)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(at, TimeSpan.Zero);
        ArgumentException.ThrowIfNullOrWhiteSpace(fromHost);
        ArgumentException.ThrowIfNullOrWhiteSpace(toHost);
        return new(at, $"PartitionOneWay({fromHost} -> {toHost})", sim => sim.Network.PartitionOneWay(fromHost, toHost));
    }

    public static SimFaultAction Isolate(TimeSpan at, string host)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(at, TimeSpan.Zero);
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        return new(at, $"Isolate({host})", sim => sim.Network.Isolate(host));
    }

    public static SimFaultAction Heal(TimeSpan at, string hostA, string hostB)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(at, TimeSpan.Zero);
        ArgumentException.ThrowIfNullOrWhiteSpace(hostA);
        ArgumentException.ThrowIfNullOrWhiteSpace(hostB);
        return new(at, $"Heal({hostA} <-> {hostB})", sim => sim.Network.Heal(hostA, hostB));
    }

    public static SimFaultAction HealAll(TimeSpan at)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(at, TimeSpan.Zero);
        return new(at, "HealAll()", static sim => sim.Network.HealAll());
    }

    public static SimFaultAction Crash(TimeSpan at, string host)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(at, TimeSpan.Zero);
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        return new(at, $"Crash({host})", sim => sim.GetHost(host).Crash())
        {
            LifecycleKind = SimFaultLifecycleKind.Crash,
            LifecycleHost = host,
        };
    }

    public static SimFaultAction Restart(TimeSpan at, string host)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(at, TimeSpan.Zero);
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        return new(at, $"Restart({host})", sim => sim.GetHost(host).Restart())
        {
            LifecycleKind = SimFaultLifecycleKind.Restart,
            LifecycleHost = host,
        };
    }

    public static SimFaultAction SetDropRate(TimeSpan at, string fromHost, string toHost, double probability)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(at, TimeSpan.Zero);
        ArgumentException.ThrowIfNullOrWhiteSpace(fromHost);
        ArgumentException.ThrowIfNullOrWhiteSpace(toHost);
        return new(
            at,
            string.Create(CultureInfo.InvariantCulture, $"SetDropRate({fromHost} -> {toHost}, {probability:P0})"),
            sim => sim.Network.SetDropRate(fromHost, toHost, probability));
    }

    public static SimFaultAction SetLatency(TimeSpan at, string fromHost, string toHost, TimeSpan minLatency, TimeSpan maxLatency)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(at, TimeSpan.Zero);
        ArgumentException.ThrowIfNullOrWhiteSpace(fromHost);
        ArgumentException.ThrowIfNullOrWhiteSpace(toHost);
        return new(
            at,
            string.Create(CultureInfo.InvariantCulture, $"SetLatency({fromHost} -> {toHost}, {minLatency.TotalMilliseconds:0.#}-{maxLatency.TotalMilliseconds:0.#}ms)"),
            sim => sim.Network.SetLatency(fromHost, toHost, minLatency, maxLatency));
    }

    public static SimFaultAction SetClockSkew(TimeSpan at, string host, TimeSpan offset, double? driftPpm = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(at, TimeSpan.Zero);
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        var desc = driftPpm.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"SetClockSkew({host}, offset={offset.TotalMilliseconds:+0.#;-0.#;0}ms, drift={driftPpm.Value:+0.#;-0.#;0}ppm)")
            : string.Create(CultureInfo.InvariantCulture, $"SetClockSkew({host}, offset={offset.TotalMilliseconds:+0.#;-0.#;0}ms)");
        return new(at, desc, sim =>
        {
            var clock = sim.GetHost(host).Clock;
            clock.Offset = offset;
            if (driftPpm.HasValue)
            {
                clock.DriftPpm = driftPpm.Value;
            }
        });
    }

    public static SimFaultAction SetDiskFull(TimeSpan at, string host, bool isFull)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(at, TimeSpan.Zero);
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        return new(at, $"SetDiskFull({host}, {isFull})", sim => sim.GetHost(host).FileSystem.Config.IsDiskFull = isFull);
    }

    public static SimFaultAction SetDiskLatency(
        TimeSpan at,
        string host,
        TimeSpan minLatency,
        TimeSpan maxLatency,
        TimeSpan? fsyncDelay = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(at, TimeSpan.Zero);
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        var desc = fsyncDelay.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"SetDiskLatency({host}, {minLatency.TotalMilliseconds:0.#}-{maxLatency.TotalMilliseconds:0.#}ms, fsync=+{fsyncDelay.Value.TotalMilliseconds:0.#}ms)")
            : string.Create(CultureInfo.InvariantCulture, $"SetDiskLatency({host}, {minLatency.TotalMilliseconds:0.#}-{maxLatency.TotalMilliseconds:0.#}ms)");
        return new(at, desc, sim =>
        {
            var config = sim.GetHost(host).FileSystem.Config;
            config.MinLatency = minLatency;
            config.MaxLatency = maxLatency;
            config.FsyncDelay = fsyncDelay;
        });
    }

    public static SimFaultAction Custom(TimeSpan at, string description, Action<SimWorld> apply)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(at, TimeSpan.Zero);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(apply);
        return new(at, description, apply);
    }
}

/// <summary>
/// An ordered, immutable schedule of deterministic <see cref="SimFaultAction"/> items that can be
/// applied to a <see cref="SimWorld"/> and automatically minimized by <see cref="SimRunner.ShrinkFaultSchedule"/>.
/// </summary>
public sealed class SimFaultSchedule
{
    public static SimFaultSchedule Empty { get; } = new([]);

    public SimFaultSchedule(IEnumerable<SimFaultAction> actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        Actions =
        [
            .. actions
                .Select((action, index) => (action, index))
                .OrderBy(static item => item.action.At)
                .ThenBy(static item => item.index)
                .Select(static item => item.action),
        ];
    }

    public ImmutableArray<SimFaultAction> Actions { get; }

    public int Count => Actions.Length;

    /// <summary>
    /// Combines multiple <see cref="SimFaultSchedule"/> instances into a single timestamp-ordered schedule.
    /// </summary>
    public static SimFaultSchedule Combine(params SimFaultSchedule[] schedules)
    {
        ArgumentNullException.ThrowIfNull(schedules);
        return new SimFaultSchedule(schedules.SelectMany(static s =>
        {
            ArgumentNullException.ThrowIfNull(s);
            return s.Actions;
        }));
    }

    /// <summary>
    /// Returns a new schedule with every action's <see cref="SimFaultAction.At"/> shifted forward by <paramref name="offset"/>.
    /// </summary>
    public SimFaultSchedule ShiftBy(TimeSpan offset)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(offset, TimeSpan.Zero);
        if (offset == TimeSpan.Zero)
        {
            return this;
        }

        return new SimFaultSchedule(Actions.Select(a => a with { At = a.At + offset }));
    }

    /// <summary>
    /// Executes every scheduled fault action in virtual-time order against <paramref name="world"/>.
    /// </summary>
    public async Task ExecuteAsync(SimWorld world, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(world);

        foreach (var action in Actions)
        {
            var remaining = action.At - world.Elapsed;
            if (remaining > TimeSpan.Zero)
            {
                await world.DelayAsync(remaining, cancellationToken);
            }

            world.Trace?.Record(world.StepCount, world.CurrentTime, hostName: null, "fault-schedule", action.Description);
            action.Apply(world);
        }
    }
}
