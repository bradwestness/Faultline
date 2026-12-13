namespace Faultline.Testing;

/// <summary>
/// Deterministic generator that builds an ordered list of <see cref="SimFaultMatrixCase"/> cells
/// from <see cref="SimFaultMatrixOptions"/> for multi-host distributed-protocol fuzzing.
/// </summary>
public static class SimFaultMatrix
{
    /// <summary>
    /// Validates <paramref name="options"/> and builds the deterministic, ordered fault-matrix cases
    /// covering baseline, single-host crashes/restarts, network partitions, asymmetric split-brain,
    /// clock skew storms, packet loss bursts, storage faults, compound overlapping faults, and any
    /// caller-supplied <see cref="SimFaultMatrixOptions.AdditionalCases"/>.
    /// </summary>
    public static IReadOnlyList<SimFaultMatrixCase> BuildCases(SimFaultMatrixOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ValidateOptions(options);

        var hosts = NormalizeHosts(options.Hosts);
        var cases = new List<SimFaultMatrixCase>();
        var categories = options.Categories;

        if (categories.HasFlag(SimFaultCategories.Baseline))
        {
            cases.Add(new SimFaultMatrixCase("baseline", SimFaultCategories.Baseline, SimFaultSchedule.Empty));
        }

        if (hosts.Length >= 1)
        {
            AddSingleHostAndClusterCases(cases, hosts, options);
            AddNetworkCases(cases, hosts, options);
            AddStorageCases(cases, hosts, options);

            if (categories.HasFlag(SimFaultCategories.Compound) && options.CompoundCaseCount > 0)
            {
                SimCompoundFaultGenerator.AddCompoundCases(cases, hosts, options);
            }
        }

        AppendAdditionalCases(cases, options.AdditionalCases);

        if (cases.Count == 0)
        {
            throw new ArgumentException(
                "Fault matrix produced zero cases. Provide Hosts with at least one enabled fault category, or supply AdditionalCases.",
                nameof(options));
        }

        return cases;
    }

    private static void AddSingleHostAndClusterCases(List<SimFaultMatrixCase> cases, string[] hosts, SimFaultMatrixOptions options)
    {
        if (options.Categories.HasFlag(SimFaultCategories.HostCrash))
        {
            AddHostCrashCases(cases, hosts, options);
        }

        if (options.Categories.HasFlag(SimFaultCategories.ClockSkew))
        {
            cases.Add(new SimFaultMatrixCase(
                "clock-skew-storm",
                SimFaultCategories.ClockSkew,
                SimChaosProfiles.ClockSkewStorm(hosts, options.FaultStartAt, options.FaultDuration, options.MaxClockOffset, options.MaxClockDriftPpm)));
        }
    }

    private static void AddNetworkCases(List<SimFaultMatrixCase> cases, string[] hosts, SimFaultMatrixOptions options)
    {
        if (hosts.Length < 2)
        {
            return;
        }

        if (options.Categories.HasFlag(SimFaultCategories.NetworkPartition))
        {
            AddNetworkPartitionCases(cases, hosts, options);
        }

        if (options.Categories.HasFlag(SimFaultCategories.AsymmetricSplitBrain))
        {
            AddAsymmetricSplitCases(cases, hosts, options);
        }

        if (options.Categories.HasFlag(SimFaultCategories.PacketLoss))
        {
            cases.Add(new SimFaultMatrixCase(
                "packet-loss-burst",
                SimFaultCategories.PacketLoss,
                BuildPacketLossSchedule(hosts, options.FaultStartAt, options.FaultDuration, options.PacketDropProbability)));
        }
    }

    private static void AddStorageCases(List<SimFaultMatrixCase> cases, string[] hosts, SimFaultMatrixOptions options)
    {
        if (options.Categories.HasFlag(SimFaultCategories.DiskFull))
        {
            foreach (var host in hosts)
            {
                cases.Add(new SimFaultMatrixCase(
                    $"disk-full:{host}",
                    SimFaultCategories.DiskFull,
                    SimChaosProfiles.DiskFullBurst(host, options.FaultStartAt, options.FaultDuration)));
            }
        }

        if (options.Categories.HasFlag(SimFaultCategories.FsyncDelay))
        {
            foreach (var host in hosts)
            {
                cases.Add(new SimFaultMatrixCase(
                    $"fsync-delay:{host}",
                    SimFaultCategories.FsyncDelay,
                    SimChaosProfiles.FsyncDelayBurst(host, options.FaultStartAt, options.FaultDuration, options.FsyncDelay)));
            }
        }
    }

    internal static void ValidateOptions(SimFaultMatrixOptions options)
    {
        ArgumentNullException.ThrowIfNull(options.Hosts, nameof(options.Hosts));
        ArgumentOutOfRangeException.ThrowIfLessThan(options.FaultStartAt, TimeSpan.Zero, nameof(options.FaultStartAt));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.FaultDuration, TimeSpan.Zero, nameof(options.FaultDuration));
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxClockOffset, TimeSpan.Zero, nameof(options.MaxClockOffset));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.FsyncDelay, TimeSpan.Zero, nameof(options.FsyncDelay));
        ArgumentOutOfRangeException.ThrowIfNegative(options.CompoundCaseCount, nameof(options.CompoundCaseCount));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxFaultsPerCompoundCase, nameof(options.MaxFaultsPerCompoundCase));
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxPreemptions, nameof(options.MaxPreemptions));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.PctBugDepth, nameof(options.PctBugDepth));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxSchedulesPerCase, nameof(options.MaxSchedulesPerCase));

        if (options.MaxTotalSchedules is <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.MaxTotalSchedules,
                "MaxTotalSchedules must be positive when specified.");
        }

        if (!double.IsFinite(options.MaxClockDriftPpm))
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.MaxClockDriftPpm,
                "MaxClockDriftPpm must be a finite number.");
        }

        if (double.IsNaN(options.PacketDropProbability) || options.PacketDropProbability <= 0.0 || options.PacketDropProbability > 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.PacketDropProbability,
                "PacketDropProbability must be in (0.0, 1.0].");
        }

        if (!Enum.IsDefined(options.Strategy))
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.Strategy,
                $"Unsupported exploration strategy '{options.Strategy}'.");
        }

        // Guard against TimeSpan addition overflow for staggered fault end times.
        if (options.FaultDuration > TimeSpan.FromTicks(TimeSpan.MaxValue.Ticks / 4)
            || options.FaultStartAt > TimeSpan.MaxValue - TimeSpan.FromTicks(options.FaultDuration.Ticks * 2))
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "FaultStartAt and FaultDuration are too large and would overflow TimeSpan.");
        }
    }

    private static string[] NormalizeHosts(IReadOnlyList<string> rawHosts)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var hosts = new string[rawHosts.Count];
        for (var i = 0; i < rawHosts.Count; i++)
        {
            var host = rawHosts[i];
            if (string.IsNullOrWhiteSpace(host))
            {
                throw new ArgumentException("Host names in SimFaultMatrixOptions.Hosts must not be null or whitespace.", nameof(rawHosts));
            }

            if (!seen.Add(host))
            {
                throw new ArgumentException($"Duplicate host name '{host}' in SimFaultMatrixOptions.Hosts.", nameof(rawHosts));
            }

            hosts[i] = host;
        }

        return hosts;
    }

    private static void AddHostCrashCases(List<SimFaultMatrixCase> cases, string[] hosts, SimFaultMatrixOptions options)
    {
        foreach (var host in hosts)
        {
            var actions = options.RestartCrashedHosts
                ? new[]
                {
                    SimFaultAction.Crash(options.FaultStartAt, host),
                    SimFaultAction.Restart(options.FaultStartAt + options.FaultDuration, host),
                }
                : new[]
                {
                    SimFaultAction.Crash(options.FaultStartAt, host),
                };

            cases.Add(new SimFaultMatrixCase($"crash:{host}", SimFaultCategories.HostCrash, new SimFaultSchedule(actions)));
        }

        if (hosts.Length >= 2 && options.RestartCrashedHosts)
        {
            var interval = TimeSpan.FromTicks(options.FaultDuration.Ticks / 2);
            cases.Add(new SimFaultMatrixCase(
                "rolling-restarts",
                SimFaultCategories.HostCrash,
                SimChaosProfiles.RollingRestarts(hosts, options.FaultStartAt, options.FaultDuration, interval)));
        }
    }

    private static void AddNetworkPartitionCases(List<SimFaultMatrixCase> cases, string[] hosts, SimFaultMatrixOptions options)
    {
        var healAt = options.FaultStartAt + options.FaultDuration;

        foreach (var host in hosts)
        {
            cases.Add(new SimFaultMatrixCase(
                $"isolate:{host}",
                SimFaultCategories.NetworkPartition,
                new SimFaultSchedule([
                    SimFaultAction.Isolate(options.FaultStartAt, host),
                    SimFaultAction.HealAll(healAt),
                ])));
        }

        if (hosts.Length < 3)
        {
            return;
        }

        for (var i = 0; i < hosts.Length; i++)
        {
            for (var j = i + 1; j < hosts.Length; j++)
            {
                cases.Add(new SimFaultMatrixCase(
                    $"partition:{hosts[i]}-{hosts[j]}",
                    SimFaultCategories.NetworkPartition,
                    new SimFaultSchedule([
                        SimFaultAction.Partition(options.FaultStartAt, hosts[i], hosts[j]),
                        SimFaultAction.Heal(healAt, hosts[i], hosts[j]),
                    ])));
            }
        }
    }

    private static void AddAsymmetricSplitCases(List<SimFaultMatrixCase> cases, string[] hosts, SimFaultMatrixOptions options)
    {
        for (var i = 0; i < hosts.Length; i++)
        {
            var minority = new[] { hosts[i] };
            var majority = new string[hosts.Length - 1];
            var dst = 0;
            for (var j = 0; j < hosts.Length; j++)
            {
                if (j != i)
                {
                    majority[dst++] = hosts[j];
                }
            }

            cases.Add(new SimFaultMatrixCase(
                $"asymmetric-split:{hosts[i]}",
                SimFaultCategories.AsymmetricSplitBrain,
                SimChaosProfiles.AsymmetricSplitBrain(minority, majority, options.FaultStartAt, options.FaultDuration)));
        }
    }

    private static SimFaultSchedule BuildPacketLossSchedule(
        string[] hosts,
        TimeSpan startAt,
        TimeSpan duration,
        double dropProbability)
    {
        var actions = new List<SimFaultAction>(hosts.Length * (hosts.Length - 1) * 2);
        var healAt = startAt + duration;

        for (var i = 0; i < hosts.Length; i++)
        {
            for (var j = 0; j < hosts.Length; j++)
            {
                if (i == j)
                {
                    continue;
                }

                actions.Add(SimFaultAction.SetDropRate(startAt, hosts[i], hosts[j], dropProbability));
                actions.Add(SimFaultAction.SetDropRate(healAt, hosts[i], hosts[j], 0.0));
            }
        }

        return new SimFaultSchedule(actions);
    }

    private static void AppendAdditionalCases(List<SimFaultMatrixCase> cases, IReadOnlyList<SimFaultMatrixCase>? additional)
    {
        if (additional is null || additional.Count == 0)
        {
            return;
        }

        var names = new HashSet<string>(cases.Select(static c => c.Name), StringComparer.Ordinal);
        foreach (var extra in additional)
        {
            ArgumentNullException.ThrowIfNull(extra, nameof(additional));
            if (!names.Add(extra.Name))
            {
                throw new ArgumentException(
                    $"Duplicate fault-matrix case name '{extra.Name}'. Case names must be unique within a matrix.",
                    nameof(additional));
            }

            cases.Add(extra);
        }
    }
}
