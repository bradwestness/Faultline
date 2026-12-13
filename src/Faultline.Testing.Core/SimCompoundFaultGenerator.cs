using System.Globalization;

namespace Faultline.Testing;

/// <summary>
/// Synthesizes deterministic, staggered multi-fault compound schedules for
/// <see cref="SimFaultCategories.Compound"/> matrix cells.
/// </summary>
internal static class SimCompoundFaultGenerator
{
    private const ulong CompoundRngSalt = 0x464D_5458_434D_5031UL;

    public static void AddCompoundCases(
        List<SimFaultMatrixCase> cases,
        string[] hosts,
        SimFaultMatrixOptions options)
    {
        var pool = BuildCategoryPool(options.Categories, hosts.Length);
        if (pool.Count == 0)
        {
            return;
        }

        var rng = new SimRandom(options.Seed ^ CompoundRngSalt);
        var minComponents = Math.Min(2, options.MaxFaultsPerCompoundCase);

        for (var i = 0; i < options.CompoundCaseCount; i++)
        {
            var componentCount = minComponents == options.MaxFaultsPerCompoundCase
                ? minComponents
                : rng.NextInt(minComponents, options.MaxFaultsPerCompoundCase + 1);

            var crashedHosts = new HashSet<string>(StringComparer.Ordinal);
            var schedules = new List<SimFaultSchedule>(componentCount);

            for (var c = 0; c < componentCount; c++)
            {
                var staggerTicks = options.FaultDuration.Ticks > 1
                    ? rng.NextInt64() % options.FaultDuration.Ticks
                    : 0L;
                var startAt = options.FaultStartAt + TimeSpan.FromTicks(staggerTicks);
                var kind = pool[rng.NextInt(pool.Count)];
                var component = BuildComponent(kind, hosts, startAt, options, rng, crashedHosts);
                if (component is not null)
                {
                    schedules.Add(component);
                }
            }

            if (schedules.Count > 0)
            {
                var name = string.Create(CultureInfo.InvariantCulture, $"compound#{i + 1}");
                cases.Add(new SimFaultMatrixCase(name, SimFaultCategories.Compound, SimFaultSchedule.Combine([.. schedules])));
            }
        }
    }

    private static List<SimFaultCategories> BuildCategoryPool(SimFaultCategories categories, int hostCount)
    {
        // When only Compound is requested without explicit component flags, draw from standard distributed faults.
        var effective = (categories & ~SimFaultCategories.Compound & ~SimFaultCategories.Baseline) == SimFaultCategories.None
            ? SimFaultCategories.DistributedProtocol
            : categories;

        var pool = new List<SimFaultCategories>();
        if (effective.HasFlag(SimFaultCategories.HostCrash))
        {
            pool.Add(SimFaultCategories.HostCrash);
        }

        if (hostCount >= 2 && effective.HasFlag(SimFaultCategories.NetworkPartition))
        {
            pool.Add(SimFaultCategories.NetworkPartition);
        }

        if (hostCount >= 2 && effective.HasFlag(SimFaultCategories.AsymmetricSplitBrain))
        {
            pool.Add(SimFaultCategories.AsymmetricSplitBrain);
        }

        if (effective.HasFlag(SimFaultCategories.ClockSkew))
        {
            pool.Add(SimFaultCategories.ClockSkew);
        }

        if (hostCount >= 2 && effective.HasFlag(SimFaultCategories.PacketLoss))
        {
            pool.Add(SimFaultCategories.PacketLoss);
        }

        if (effective.HasFlag(SimFaultCategories.DiskFull))
        {
            pool.Add(SimFaultCategories.DiskFull);
        }

        if (effective.HasFlag(SimFaultCategories.FsyncDelay))
        {
            pool.Add(SimFaultCategories.FsyncDelay);
        }

        return pool;
    }

    private static SimFaultSchedule? BuildComponent(
        SimFaultCategories kind,
        string[] hosts,
        TimeSpan startAt,
        SimFaultMatrixOptions options,
        SimRandom rng,
        HashSet<string> crashedHosts)
    {
        var duration = options.FaultDuration;
        var host = hosts[rng.NextInt(hosts.Length)];

        return kind switch
        {
            SimFaultCategories.HostCrash => BuildCrashComponent(host, startAt, duration, options.RestartCrashedHosts, crashedHosts),
            SimFaultCategories.NetworkPartition => BuildPartitionComponent(hosts, startAt, duration, rng),
            SimFaultCategories.AsymmetricSplitBrain => BuildAsymmetricSplitComponent(hosts, startAt, duration, rng),
            SimFaultCategories.ClockSkew => SimChaosProfiles.ClockSkewStorm([host], startAt, duration, options.MaxClockOffset, options.MaxClockDriftPpm),
            SimFaultCategories.PacketLoss => BuildPacketLossComponent(hosts, startAt, duration, options.PacketDropProbability, rng),
            SimFaultCategories.DiskFull => SimChaosProfiles.DiskFullBurst(host, startAt, duration),
            SimFaultCategories.FsyncDelay => SimChaosProfiles.FsyncDelayBurst(host, startAt, duration, options.FsyncDelay),
            _ => null,
        };
    }

    private static SimFaultSchedule? BuildCrashComponent(
        string host,
        TimeSpan startAt,
        TimeSpan duration,
        bool restartCrashedHosts,
        HashSet<string> crashedHosts)
    {
        // Avoid overlapping crash/restart pairs on the same host within one compound case.
        if (!crashedHosts.Add(host))
        {
            return null;
        }

        return restartCrashedHosts
            ? new SimFaultSchedule([
                SimFaultAction.Crash(startAt, host),
                SimFaultAction.Restart(startAt + duration, host),
            ])
            : new SimFaultSchedule([SimFaultAction.Crash(startAt, host)]);
    }

    private static SimFaultSchedule BuildPartitionComponent(string[] hosts, TimeSpan startAt, TimeSpan duration, SimRandom rng)
    {
        var first = rng.NextInt(hosts.Length);
        var second = (first + 1 + rng.NextInt(hosts.Length - 1)) % hosts.Length;
        return new SimFaultSchedule([
            SimFaultAction.Partition(startAt, hosts[first], hosts[second]),
            SimFaultAction.Heal(startAt + duration, hosts[first], hosts[second]),
        ]);
    }

    private static SimFaultSchedule BuildAsymmetricSplitComponent(string[] hosts, TimeSpan startAt, TimeSpan duration, SimRandom rng)
    {
        var idx = rng.NextInt(hosts.Length);
        var majority = new string[hosts.Length - 1];
        var dst = 0;
        for (var j = 0; j < hosts.Length; j++)
        {
            if (j != idx)
            {
                majority[dst++] = hosts[j];
            }
        }

        return SimChaosProfiles.AsymmetricSplitBrain([hosts[idx]], majority, startAt, duration);
    }

    private static SimFaultSchedule BuildPacketLossComponent(
        string[] hosts,
        TimeSpan startAt,
        TimeSpan duration,
        double dropProbability,
        SimRandom rng)
    {
        var first = rng.NextInt(hosts.Length);
        var second = (first + 1 + rng.NextInt(hosts.Length - 1)) % hosts.Length;
        var healAt = startAt + duration;
        return new SimFaultSchedule([
            SimFaultAction.SetDropRate(startAt, hosts[first], hosts[second], dropProbability),
            SimFaultAction.SetDropRate(startAt, hosts[second], hosts[first], dropProbability),
            SimFaultAction.SetDropRate(healAt, hosts[first], hosts[second], 0.0),
            SimFaultAction.SetDropRate(healAt, hosts[second], hosts[first], 0.0),
        ]);
    }
}
