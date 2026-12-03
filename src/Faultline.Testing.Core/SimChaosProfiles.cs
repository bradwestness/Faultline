namespace Faultline.Testing;

/// <summary>
/// Prebuilt declarative chaos and fault-injection schedules (rolling restarts, asymmetric split-brain,
/// clock-skew storms, disk-full and fsync-delay bursts) composable via <see cref="SimFaultSchedule.Combine"/>
/// and runnable via <see cref="SimRunner"/>.
/// </summary>
public static class SimChaosProfiles
{
    /// <summary>
    /// Builds a rolling-restart schedule that crashes and restarts each host in <paramref name="hosts"/>
    /// sequentially, keeping each host down for <paramref name="downtime"/> and spacing restarts by
    /// <paramref name="intervalBetweenHosts"/>.
    /// </summary>
    public static SimFaultSchedule RollingRestarts(
        IReadOnlyList<string> hosts,
        TimeSpan startAt,
        TimeSpan downtime,
        TimeSpan intervalBetweenHosts)
    {
        ArgumentNullException.ThrowIfNull(hosts);
        ArgumentOutOfRangeException.ThrowIfLessThan(startAt, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(downtime, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(intervalBetweenHosts, TimeSpan.Zero);

        var actions = new List<SimFaultAction>(hosts.Count * 2);
        var cursor = startAt;

        foreach (var host in hosts)
        {
            actions.Add(SimFaultAction.Crash(cursor, host));
            actions.Add(SimFaultAction.Restart(cursor + downtime, host));
            cursor += downtime + intervalBetweenHosts;
        }

        return new SimFaultSchedule(actions);
    }

    /// <summary>
    /// Builds an asymmetric split-brain schedule that blocks outbound traffic from
    /// <paramref name="minorityHosts"/> to <paramref name="majorityHosts"/> (while leaving the reverse
    /// direction open) for <paramref name="duration"/>, then heals all affected links.
    /// </summary>
    public static SimFaultSchedule AsymmetricSplitBrain(
        IReadOnlyList<string> minorityHosts,
        IReadOnlyList<string> majorityHosts,
        TimeSpan startAt,
        TimeSpan duration)
    {
        ArgumentNullException.ThrowIfNull(minorityHosts);
        ArgumentNullException.ThrowIfNull(majorityHosts);
        ArgumentOutOfRangeException.ThrowIfLessThan(startAt, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);

        var actions = new List<SimFaultAction>(minorityHosts.Count * majorityHosts.Count * 2);
        var healAt = startAt + duration;

        foreach (var minority in minorityHosts)
        {
            foreach (var majority in majorityHosts)
            {
                actions.Add(SimFaultAction.PartitionOneWay(startAt, minority, majority));
                actions.Add(SimFaultAction.Heal(healAt, minority, majority));
            }
        }

        return new SimFaultSchedule(actions);
    }

    /// <summary>
    /// Builds a clock-skew storm that injects alternating positive and negative clock offsets and ppm
    /// drift rates across <paramref name="hosts"/> for <paramref name="duration"/>, then restores all
    /// clocks to zero offset and zero drift.
    /// </summary>
    public static SimFaultSchedule ClockSkewStorm(
        IReadOnlyList<string> hosts,
        TimeSpan startAt,
        TimeSpan duration,
        TimeSpan maxOffset,
        double maxDriftPpm = 500.0)
    {
        ArgumentNullException.ThrowIfNull(hosts);
        ArgumentOutOfRangeException.ThrowIfLessThan(startAt, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxOffset, TimeSpan.Zero);

        var actions = new List<SimFaultAction>(hosts.Count * 2);
        var restoreAt = startAt + duration;

        for (var i = 0; i < hosts.Count; i++)
        {
            var sign = (i % 2 == 0) ? 1.0 : -1.0;
            var scale = hosts.Count <= 1 ? 1.0 : (double)(i + 1) / hosts.Count;
            var offset = TimeSpan.FromTicks(checked((long)Math.Round(maxOffset.Ticks * scale * sign, MidpointRounding.ToEven)));
            var drift = maxDriftPpm * scale * sign;

            actions.Add(SimFaultAction.SetClockSkew(startAt, hosts[i], offset, drift));
            actions.Add(SimFaultAction.SetClockSkew(restoreAt, hosts[i], TimeSpan.Zero, 0.0));
        }

        return new SimFaultSchedule(actions);
    }

    /// <summary>
    /// Builds a disk-full burst schedule that sets <c>IsDiskFull = true</c> on <paramref name="host"/>
    /// for <paramref name="duration"/>, then restores normal writes.
    /// </summary>
    public static SimFaultSchedule DiskFullBurst(string host, TimeSpan startAt, TimeSpan duration)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentOutOfRangeException.ThrowIfLessThan(startAt, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);

        return new SimFaultSchedule([
            SimFaultAction.SetDiskFull(startAt, host, isFull: true),
            SimFaultAction.SetDiskFull(startAt + duration, host, isFull: false),
        ]);
    }

    /// <summary>
    /// Builds an fsync-delay burst schedule that injects an extra <paramref name="fsyncDelay"/> on
    /// <paramref name="host"/> for <paramref name="duration"/>, then clears the fsync stall.
    /// </summary>
    public static SimFaultSchedule FsyncDelayBurst(
        string host,
        TimeSpan startAt,
        TimeSpan duration,
        TimeSpan fsyncDelay,
        TimeSpan? normalMinLatency = null,
        TimeSpan? normalMaxLatency = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentOutOfRangeException.ThrowIfLessThan(startAt, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(fsyncDelay, TimeSpan.Zero);

        var min = normalMinLatency ?? TimeSpan.FromMilliseconds(1);
        var max = normalMaxLatency ?? TimeSpan.FromMilliseconds(5);

        return new SimFaultSchedule([
            SimFaultAction.SetDiskLatency(startAt, host, min, max, fsyncDelay),
            SimFaultAction.SetDiskLatency(startAt + duration, host, min, max, fsyncDelay: null),
        ]);
    }
}
