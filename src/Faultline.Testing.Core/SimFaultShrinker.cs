using System.Collections.Immutable;

namespace Faultline.Testing;

internal static class SimFaultShrinker
{
    public static SimShrinkResult Shrink(
        ulong seed,
        SimFaultSchedule schedule,
        Func<SimWorld, SimFaultSchedule, Task> scenario,
        Func<Exception, bool>? failurePredicate,
        SimWorldOptions? baseOptions)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentNullException.ThrowIfNull(scenario);

        var attempts = 0;
        var initialRun = TryRunSchedule(seed, schedule, scenario, baseOptions, enableTracing: false);
        attempts++;

        if (initialRun.Failure is null)
        {
            throw new InvalidOperationException(
                $"Scenario did not fail on Seed={seed} with the provided {schedule.Count}-fault schedule; nothing to shrink.");
        }

        var matchesFailure = failurePredicate ?? (ex => MatchesFailureSignature(initialRun.Failure, ex));
        if (!matchesFailure(initialRun.Failure))
        {
            throw new InvalidOperationException(
                $"Initial failure ({initialRun.Failure.GetType().Name}) did not match the provided failurePredicate.");
        }

        var pairedCrashRestartHosts = CollectPairedCrashRestartHosts(schedule.Actions);
        var minimal = MinimizeActions(seed, schedule.Actions, pairedCrashRestartHosts, scenario, matchesFailure, baseOptions, ref attempts);
        var minimalSchedule = new SimFaultSchedule(minimal);
        var finalRun = TryRunSchedule(seed, minimalSchedule, scenario, baseOptions, enableTracing: true);

        return new SimShrinkResult(
            seed,
            schedule.Actions,
            minimalSchedule.Actions,
            attempts,
            finalRun.Failure ?? initialRun.Failure,
            finalRun.SimTime,
            finalRun.StepCount,
            finalRun.TraceTail ?? string.Empty);
    }

    public static SimMinimalRepro? FindShortestFailure(
        int seedCount,
        Func<SimWorld, Task> scenario,
        ulong startSeed,
        Func<Exception, bool>? failurePredicate,
        SimWorldOptions? baseOptions)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seedCount);
        ArgumentNullException.ThrowIfNull(scenario);

        var failingSeeds = 0;
        ulong? bestSeed = null;
        long bestSteps = long.MaxValue;
        DateTimeOffset bestSimTime = DateTimeOffset.MaxValue;

        for (var i = 0; i < seedCount; i++)
        {
            var seed = startSeed + checked((ulong)i);
            var options = (baseOptions ?? new SimWorldOptions()) with { Seed = seed };
            var world = new SimWorld(options);

            try
            {
                world.Run(scenario);
            }
            catch (Exception ex) when (failurePredicate is null || failurePredicate(ex))
            {
                failingSeeds++;
                var isShorter = world.StepCount < bestSteps
                    || (world.StepCount == bestSteps && world.CurrentTime < bestSimTime);

                if (isShorter)
                {
                    bestSeed = seed;
                    bestSteps = world.StepCount;
                    bestSimTime = world.CurrentTime;
                }
            }
        }

        if (bestSeed is not { } shortestSeed)
        {
            return null;
        }

        var replayOptions = (baseOptions ?? new SimWorldOptions()) with
        {
            Seed = shortestSeed,
            EnableTracing = true,
        };
        var replayWorld = new SimWorld(replayOptions);
        Exception? replayFailure = null;
        try
        {
            replayWorld.Run(scenario);
        }
        catch (Exception ex)
        {
            replayFailure = ex;
        }

        return new SimMinimalRepro(
            shortestSeed,
            seedCount,
            failingSeeds,
            replayFailure ?? new InvalidOperationException("Failure did not reproduce during traced replay."),
            replayWorld.CurrentTime,
            replayWorld.StepCount,
            replayWorld.Trace?.FormatTail() ?? string.Empty);
    }

    internal static bool MatchesFailureSignature(Exception expected, Exception candidate)
    {
        if (candidate.GetType() != expected.GetType())
        {
            return false;
        }

        if (IsSimHostRestartPrecondition(candidate) != IsSimHostRestartPrecondition(expected)
            || IsSimHostStaleContextPrecondition(candidate) != IsSimHostStaleContextPrecondition(expected))
        {
            return false;
        }

        if (expected is AggregateException expectedAggregate && candidate is AggregateException candidateAggregate)
        {
            return MatchesAggregateFailure(expectedAggregate, candidateAggregate);
        }

        return (expected.InnerException, candidate.InnerException) switch
        {
            (null, null) => true,
            (not null, not null) => MatchesFailureSignature(expected.InnerException, candidate.InnerException),
            _ => false,
        };
    }

    private static bool MatchesAggregateFailure(AggregateException expected, AggregateException candidate)
    {
        var expectedInner = expected.Flatten().InnerExceptions;
        var candidateInner = candidate.Flatten().InnerExceptions;
        if (expectedInner.Count != candidateInner.Count)
        {
            return false;
        }

        for (var i = 0; i < expectedInner.Count; i++)
        {
            if (!MatchesFailureSignature(expectedInner[i], candidateInner[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsSimHostRestartPrecondition(Exception ex)
        => ex is InvalidOperationException
           && ((ex.TargetSite is { DeclaringType: var declaringType, Name: nameof(SimHost.Restart) }
                && declaringType == typeof(SimHost))
               || (ex.Message.StartsWith("Host '", StringComparison.Ordinal)
                   && (ex.Message.EndsWith("' is already running.", StringComparison.Ordinal)
                       || ex.Message.EndsWith("' has no entrypoint to restart.", StringComparison.Ordinal))));

    private static bool IsSimHostStaleContextPrecondition(Exception ex)
        => ex is InvalidOperationException
           && ((ex.TargetSite is { DeclaringType: var declaringType, Name: "ThrowIfStaleContext" }
                && declaringType == typeof(SimHost))
               || (ex.Message.StartsWith("Simulated host '", StringComparison.Ordinal)
                   && ex.Message.Contains("' has crashed (stale generation ", StringComparison.Ordinal)));

    private static HashSet<string>? CollectPairedCrashRestartHosts(ImmutableArray<SimFaultAction> actions)
    {
        HashSet<string>? crashed = null;
        HashSet<string>? unpairedInOriginal = null;
        HashSet<string>? paired = null;

        foreach (var action in actions)
        {
            if (action.LifecycleHost is not { } host)
            {
                continue;
            }

            if (action.LifecycleKind == SimFaultLifecycleKind.Crash)
            {
                crashed ??= new HashSet<string>(StringComparer.Ordinal);
                crashed.Add(host);
            }
            else if (action.LifecycleKind == SimFaultLifecycleKind.Restart)
            {
                if (crashed is not null && crashed.Remove(host))
                {
                    paired ??= new HashSet<string>(StringComparer.Ordinal);
                    paired.Add(host);
                }
                else
                {
                    unpairedInOriginal ??= new HashSet<string>(StringComparer.Ordinal);
                    unpairedInOriginal.Add(host);
                }
            }
        }

        if (paired is not null && unpairedInOriginal is not null)
        {
            paired.ExceptWith(unpairedInOriginal);
        }

        return paired is { Count: > 0 } ? paired : null;
    }

    private static bool HasOrphanedRestart(ImmutableArray<SimFaultAction> candidate, HashSet<string>? pairedHosts)
    {
        if (pairedHosts is null || pairedHosts.Count == 0)
        {
            return false;
        }

        HashSet<string>? currentlyCrashed = null;
        foreach (var action in candidate)
        {
            if (action.LifecycleHost is not { } host || !pairedHosts.Contains(host))
            {
                continue;
            }

            if (action.LifecycleKind == SimFaultLifecycleKind.Crash)
            {
                currentlyCrashed ??= new HashSet<string>(StringComparer.Ordinal);
                currentlyCrashed.Add(host);
            }
            else if (action.LifecycleKind == SimFaultLifecycleKind.Restart
                && (currentlyCrashed is null || !currentlyCrashed.Remove(host)))
            {
                return true;
            }
        }

        return false;
    }

    private static ImmutableArray<SimFaultAction> MinimizeActions(
        ulong seed,
        ImmutableArray<SimFaultAction> original,
        HashSet<string>? pairedCrashRestartHosts,
        Func<SimWorld, SimFaultSchedule, Task> scenario,
        Func<Exception, bool> matchesFailure,
        SimWorldOptions? baseOptions,
        ref int attempts)
    {
        if (original.IsEmpty)
        {
            return original;
        }

        // Fast-path: check if zero faults already reproduces the failure.
        attempts++;
        if (Reproduces(seed, SimFaultSchedule.Empty, scenario, matchesFailure, baseOptions))
        {
            return [];
        }

        var current = original;
        var granularity = 2;

        while (current.Length > 1)
        {
            var reduced = TryReduceByChunks(
                seed,
                current,
                granularity,
                pairedCrashRestartHosts,
                scenario,
                matchesFailure,
                baseOptions,
                ref attempts,
                out var next,
                out var nextGranularity);
            if (reduced)
            {
                current = next;
                granularity = nextGranularity;
                continue;
            }

            if (granularity >= current.Length)
            {
                break;
            }

            granularity = Math.Min(current.Length, granularity * 2);
        }

        return current;
    }

    private static bool TryReduceByChunks(
        ulong seed,
        ImmutableArray<SimFaultAction> current,
        int granularity,
        HashSet<string>? pairedCrashRestartHosts,
        Func<SimWorld, SimFaultSchedule, Task> scenario,
        Func<Exception, bool> matchesFailure,
        SimWorldOptions? baseOptions,
        ref int attempts,
        out ImmutableArray<SimFaultAction> reduced,
        out int nextGranularity)
    {
        var chunks = SplitIntoChunks(current, granularity);

        // 1. Try each individual chunk alone (fastest reduction when few faults matter).
        foreach (var (start, length) in chunks)
        {
            var candidate = current.AsSpan(start, length).ToArray().ToImmutableArray();
            if (HasOrphanedRestart(candidate, pairedCrashRestartHosts))
            {
                continue;
            }

            attempts++;
            if (Reproduces(seed, new SimFaultSchedule(candidate), scenario, matchesFailure, baseOptions))
            {
                reduced = candidate;
                nextGranularity = 2;
                return true;
            }
        }

        // 2. Try each complement (current without chunk[i]).
        if (granularity > 2)
        {
            foreach (var (start, length) in chunks)
            {
                var candidate = RemoveRange(current, start, length);
                if (HasOrphanedRestart(candidate, pairedCrashRestartHosts))
                {
                    continue;
                }

                attempts++;
                if (Reproduces(seed, new SimFaultSchedule(candidate), scenario, matchesFailure, baseOptions))
                {
                    reduced = candidate;
                    nextGranularity = Math.Max(granularity - 1, 2);
                    return true;
                }
            }
        }

        reduced = current;
        nextGranularity = granularity;
        return false;
    }

    private static List<(int Start, int Length)> SplitIntoChunks(ImmutableArray<SimFaultAction> items, int granularity)
    {
        var count = Math.Min(granularity, items.Length);
        var chunks = new List<(int Start, int Length)>(count);
        var baseSize = items.Length / count;
        var remainder = items.Length % count;
        var offset = 0;

        for (var i = 0; i < count; i++)
        {
            var size = baseSize + (i < remainder ? 1 : 0);
            chunks.Add((offset, size));
            offset += size;
        }

        return chunks;
    }

    private static ImmutableArray<SimFaultAction> RemoveRange(ImmutableArray<SimFaultAction> items, int start, int length)
    {
        var builder = ImmutableArray.CreateBuilder<SimFaultAction>(items.Length - length);
        for (var i = 0; i < items.Length; i++)
        {
            if (i < start || i >= start + length)
            {
                builder.Add(items[i]);
            }
        }

        return builder.MoveToImmutable();
    }

    private static bool Reproduces(
        ulong seed,
        SimFaultSchedule candidate,
        Func<SimWorld, SimFaultSchedule, Task> scenario,
        Func<Exception, bool> matchesFailure,
        SimWorldOptions? baseOptions)
    {
        var run = TryRunSchedule(seed, candidate, scenario, baseOptions, enableTracing: false);
        return run.Failure is not null && matchesFailure(run.Failure);
    }

    private static (Exception? Failure, DateTimeOffset SimTime, long StepCount, string? TraceTail) TryRunSchedule(
        ulong seed,
        SimFaultSchedule schedule,
        Func<SimWorld, SimFaultSchedule, Task> scenario,
        SimWorldOptions? baseOptions,
        bool enableTracing)
    {
        var options = (baseOptions ?? new SimWorldOptions()) with
        {
            Seed = seed,
            EnableTracing = enableTracing || (baseOptions?.EnableTracing ?? false),
        };

        var world = new SimWorld(options);
        try
        {
            world.Run(sim => scenario(sim, schedule));
            return (null, world.CurrentTime, world.StepCount, world.Trace?.FormatTail());
        }
        catch (Exception ex)
        {
            return (ex, world.CurrentTime, world.StepCount, world.Trace?.FormatTail());
        }
    }
}
