using System.Text;

namespace Faultline.Testing;

/// <summary>
/// Thrown when a simulation fails during <see cref="SimRunner.Explore"/> or <see cref="SimRunner.Replay"/>,
/// including the exact reproduction seed and trailing simulation trace.
/// </summary>
public sealed class SimRunFailureException : Exception
{
    public SimRunFailureException(ulong seed, DateTimeOffset simTime, long steps, string? traceTail, Exception innerException)
        : base(BuildMessage(seed, simTime, steps, traceTail, innerException), innerException)
    {
        Seed = seed;
        SimTime = simTime;
        StepCount = steps;
        TraceTail = traceTail;
    }

    public ulong Seed { get; }

    public DateTimeOffset SimTime { get; }

    public long StepCount { get; }

    public string? TraceTail { get; }

    private static string BuildMessage(ulong seed, DateTimeOffset simTime, long steps, string? traceTail, Exception inner)
    {
        var sb = new StringBuilder();
        sb.Append("Faultline simulation failed on Seed=").Append(seed)
          .Append(" (SimTime=").Append(simTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture))
          .Append(", Steps=").Append(steps).AppendLine(").")
          .Append("Reproduce with: SimRunner.Replay(").Append(seed).AppendLine("UL, ...)")
          .Append("Failure: ").Append(inner.GetType().Name).Append(": ").AppendLine(inner.Message);

        if (!string.IsNullOrWhiteSpace(traceTail))
        {
            sb.AppendLine("--- Trace Tail ---").AppendLine(traceTail);
        }

        return sb.ToString().TrimEnd();
    }
}

/// <summary>
/// Multi-seed exploration, single-seed replay, and determinism assertion helpers for Faultline tests.
/// </summary>
public static class SimRunner
{
    /// <summary>
    /// Runs <paramref name="scenario"/> across <paramref name="seedCount"/> sequential seeds.
    /// On the first failure, automatically replays with tracing enabled and throws <see cref="SimRunFailureException"/>.
    /// </summary>
    public static void Explore(
        int seedCount,
        Func<SimWorld, Task> scenario,
        ulong startSeed = 1,
        SimWorldOptions? baseOptions = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seedCount);
        ArgumentNullException.ThrowIfNull(scenario);

        if (SimWorldOptions.TryGetEnvironmentSeed() is { } overrideSeed)
        {
            Replay(overrideSeed, scenario, baseOptions);
            return;
        }

        for (var i = 0; i < seedCount; i++)
        {
            var seed = startSeed + checked((ulong)i);
            var options = (baseOptions ?? new SimWorldOptions()) with { Seed = seed };
            var world = new SimWorld(options);

            try
            {
                world.Run(scenario);
            }
            catch (Exception)
            {
                // Replay the failing seed with tracing enabled for rich diagnostics.
                Replay(seed, scenario, baseOptions);
                throw;
            }
        }
    }

    /// <summary>
    /// Replays a single deterministic seed with tracing enabled by default.
    /// </summary>
    public static SimWorld Replay(
        ulong seed,
        Func<SimWorld, Task> scenario,
        SimWorldOptions? baseOptions = null)
    {
        ArgumentNullException.ThrowIfNull(scenario);

        var options = (baseOptions ?? new SimWorldOptions()) with
        {
            Seed = seed,
            EnableTracing = true,
        };

        var world = new SimWorld(options);
        try
        {
            world.Run(scenario);
            return world;
        }
        catch (Exception ex)
        {
            throw new SimRunFailureException(
                seed,
                world.CurrentTime,
                world.StepCount,
                world.Trace?.FormatTail(),
                ex);
        }
    }

    /// <summary>
    /// Runs <paramref name="scenario"/> <paramref name="runs"/> times with the same seed and
    /// verifies that every run returns an equal result.
    /// </summary>
    public static T AssertDeterministic<T>(
        ulong seed,
        Func<SimWorld, Task<T>> scenario,
        int runs = 5,
        SimWorldOptions? baseOptions = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(runs, 2);
        ArgumentNullException.ThrowIfNull(scenario);

        var options = (baseOptions ?? new SimWorldOptions()) with { Seed = seed };
        var baseline = new SimWorld(options).Run(scenario);

        for (var i = 1; i < runs; i++)
        {
            var replay = new SimWorld(options).Run(scenario);
            if (!EqualityComparer<T>.Default.Equals(baseline, replay))
            {
                throw new InvalidOperationException(
                    $"Non-determinism detected on Seed={seed} (run {i + 1}): expected '{baseline}', got '{replay}'.");
            }
        }

        return baseline;
    }

    /// <summary>
    /// Sweeps <paramref name="scenario"/> by cancelling its <see cref="CancellationToken"/> at every
    /// await point <c>N = 1..M</c> and asserting <paramref name="verifyCleanup"/> (plus no unobserved
    /// host task faults). On the first failure, replays with tracing enabled and throws
    /// <see cref="SimFaultSweepFailureException"/> reporting the failing <c>N</c>, seed, and await site.
    /// </summary>
    public static SimFaultSweepResult SweepCancellation(
        Func<SimWorld, CancellationToken, Task> scenario,
        Func<SimWorld, Task> verifyCleanup,
        ulong seed = 1,
        int? maxAwaitPoints = null,
        SimWorldOptions? baseOptions = null)
        => SimFaultSweepRunner.SweepCancellation(scenario, verifyCleanup, seed, maxAwaitPoints, baseOptions);

    /// <summary>
    /// Sweeps <paramref name="scenario"/> by cancelling its <see cref="CancellationToken"/> at every
    /// await point <c>N = 1..M</c> and asserting synchronous <paramref name="verifyCleanup"/> invariants.
    /// </summary>
    public static SimFaultSweepResult SweepCancellation(
        Func<SimWorld, CancellationToken, Task> scenario,
        Action<SimWorld> verifyCleanup,
        ulong seed = 1,
        int? maxAwaitPoints = null,
        SimWorldOptions? baseOptions = null)
    {
        ArgumentNullException.ThrowIfNull(verifyCleanup);
        return SimFaultSweepRunner.SweepCancellation(
            scenario,
            sim =>
            {
                verifyCleanup(sim);
                return Task.CompletedTask;
            },
            seed,
            maxAwaitPoints,
            baseOptions);
    }

    /// <summary>
    /// Sweeps <paramref name="scenario"/> by cancelling its <see cref="CancellationToken"/> at every
    /// await point <c>N = 1..M</c> using configurable <see cref="SimFaultSweepOptions"/> and invoking
    /// <paramref name="verifyInvariant"/> with per-pass <see cref="SimFaultSweepContext"/> metadata.
    /// </summary>
    public static SimFaultSweepResult SweepCancellation(
        Func<SimWorld, CancellationToken, Task> scenario,
        Func<SimWorld, SimFaultSweepContext, Task> verifyInvariant,
        SimFaultSweepOptions? options = null)
        => SimFaultSweepRunner.SweepCancellation(scenario, verifyInvariant, options);

    /// <summary>
    /// Sweeps <paramref name="scenario"/> by cancelling its <see cref="CancellationToken"/> at every
    /// await point <c>N = 1..M</c> using configurable <see cref="SimFaultSweepOptions"/> and invoking
    /// synchronous <paramref name="verifyInvariant"/> with per-pass <see cref="SimFaultSweepContext"/> metadata.
    /// </summary>
    public static SimFaultSweepResult SweepCancellation(
        Func<SimWorld, CancellationToken, Task> scenario,
        Action<SimWorld, SimFaultSweepContext> verifyInvariant,
        SimFaultSweepOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(verifyInvariant);
        return SimFaultSweepRunner.SweepCancellation(
            scenario,
            (sim, context) =>
            {
                verifyInvariant(sim, context);
                return Task.CompletedTask;
            },
            options);
    }

    /// <summary>
    /// Sweeps <paramref name="scenario"/> by throwing the exception from <paramref name="exceptionFactory"/>
    /// at every simulated await point <c>N = 1..M</c> and asserting <paramref name="verifyCleanup"/>
    /// (plus no unobserved host task faults). On the first failure, replays with tracing enabled and throws
    /// <see cref="SimFaultSweepFailureException"/> reporting the failing <c>N</c>, seed, and await site.
    /// </summary>
    public static SimFaultSweepResult SweepException(
        Func<SimWorld, Task> scenario,
        Func<Exception> exceptionFactory,
        Func<SimWorld, Task> verifyCleanup,
        ulong seed = 1,
        int? maxAwaitPoints = null,
        SimWorldOptions? baseOptions = null)
        => SimFaultSweepRunner.SweepException(scenario, exceptionFactory, verifyCleanup, seed, maxAwaitPoints, baseOptions);

    /// <summary>
    /// Sweeps <paramref name="scenario"/> by throwing the exception from <paramref name="exceptionFactory"/>
    /// at every simulated await point <c>N = 1..M</c> using configurable <see cref="SimFaultSweepOptions"/>
    /// and invoking <paramref name="verifyInvariant"/> with per-pass <see cref="SimFaultSweepContext"/> metadata.
    /// </summary>
    public static SimFaultSweepResult SweepException(
        Func<SimWorld, Task> scenario,
        Func<Exception> exceptionFactory,
        Func<SimWorld, SimFaultSweepContext, Task> verifyInvariant,
        SimFaultSweepOptions? options = null)
        => SimFaultSweepRunner.SweepException(scenario, exceptionFactory, verifyInvariant, options);

    /// <summary>
    /// Sweeps <paramref name="scenario"/> by throwing the exception from <paramref name="exceptionFactory"/>
    /// at every simulated await point <c>N = 1..M</c> using configurable <see cref="SimFaultSweepOptions"/>
    /// and invoking synchronous <paramref name="verifyInvariant"/> with per-pass <see cref="SimFaultSweepContext"/> metadata.
    /// </summary>
    public static SimFaultSweepResult SweepException(
        Func<SimWorld, Task> scenario,
        Func<Exception> exceptionFactory,
        Action<SimWorld, SimFaultSweepContext> verifyInvariant,
        SimFaultSweepOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(verifyInvariant);
        return SimFaultSweepRunner.SweepException(
            scenario,
            exceptionFactory,
            (sim, context) =>
            {
                verifyInvariant(sim, context);
                return Task.CompletedTask;
            },
            options);
    }

    /// <summary>
    /// Sweeps <paramref name="scenario"/> by throwing the exception from <paramref name="exceptionFactory"/>
    /// at every simulated await point <c>N = 1..M</c> and asserting synchronous <paramref name="verifyCleanup"/> invariants.
    /// </summary>
    public static SimFaultSweepResult SweepException(
        Func<SimWorld, Task> scenario,
        Func<Exception> exceptionFactory,
        Action<SimWorld> verifyCleanup,
        ulong seed = 1,
        int? maxAwaitPoints = null,
        SimWorldOptions? baseOptions = null)
    {
        ArgumentNullException.ThrowIfNull(verifyCleanup);
        return SimFaultSweepRunner.SweepException(
            scenario,
            exceptionFactory,
            sim =>
            {
                verifyCleanup(sim);
                return Task.CompletedTask;
            },
            seed,
            maxAwaitPoints,
            baseOptions);
    }

    /// <summary>
    /// Runs <paramref name="scenario"/> across <paramref name="seedCount"/> sequential seeds with
    /// the supplied <paramref name="schedule"/> (typically built or composed from <see cref="SimChaosProfiles"/>).
    /// On the first failure, automatically replays with tracing enabled and throws <see cref="SimRunFailureException"/>.
    /// </summary>
    public static void ExploreWithSchedule(
        int seedCount,
        SimFaultSchedule schedule,
        Func<SimWorld, SimFaultSchedule, Task> scenario,
        ulong startSeed = 1,
        SimWorldOptions? baseOptions = null)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentNullException.ThrowIfNull(scenario);
        Explore(seedCount, sim => scenario(sim, schedule), startSeed, baseOptions);
    }

    /// <summary>
    /// Automatically bisects and minimizes a failing <see cref="SimFaultSchedule"/> using delta debugging
    /// (<c>ddmin</c>) to find a 1-minimal subset of fault actions that still reproduces the failure,
    /// returning a <see cref="SimShrinkResult"/> with a formatted human-readable minimal repro timeline.
    /// </summary>
    public static SimShrinkResult ShrinkFaultSchedule(
        ulong seed,
        SimFaultSchedule schedule,
        Func<SimWorld, SimFaultSchedule, Task> scenario,
        Func<Exception, bool>? failurePredicate = null,
        SimWorldOptions? baseOptions = null)
        => SimFaultShrinker.Shrink(seed, schedule, scenario, failurePredicate, baseOptions);

    /// <summary>
    /// Explores <paramref name="seedCount"/> sequential seeds and returns the failing seed with the
    /// fewest simulation steps (replayed with tracing enabled) as a <see cref="SimMinimalRepro"/>,
    /// or <see langword="null"/> if all seeds pass.
    /// </summary>
    public static SimMinimalRepro? FindShortestFailure(
        int seedCount,
        Func<SimWorld, Task> scenario,
        ulong startSeed = 1,
        Func<Exception, bool>? failurePredicate = null,
        SimWorldOptions? baseOptions = null)
        => SimFaultShrinker.FindShortestFailure(seedCount, scenario, startSeed, failurePredicate, baseOptions);

    /// <summary>
    /// Systematically explores interleavings of <paramref name="scenario"/> using iterative
    /// preemption-bounded search (exploring depth <c>0, 1, ..., MaxPreemptions</c> up to
    /// <see cref="SimScheduleExplorationOptions.MaxSchedules"/>). On the first failure, replays the
    /// exact failing schedule with tracing enabled and throws <see cref="SimScheduleFailureException"/>
    /// carrying a replayable <see cref="SimScheduleId"/>.
    /// </summary>
    public static SimScheduleExplorationResult ExploreSchedules(
        Func<SimWorld, Task> scenario,
        SimScheduleExplorationOptions? options = null)
        => SimScheduleExplorer.Explore(scenario, options);

    /// <summary>
    /// Replays a single deterministic <see cref="SimScheduleId"/> with tracing enabled.
    /// </summary>
    public static SimWorld ReplaySchedule(
        SimScheduleId schedule,
        Func<SimWorld, Task> scenario,
        SimWorldOptions? baseOptions = null,
        bool coalesceSimultaneousTimers = true)
        => SimScheduleExplorer.Replay(schedule, scenario, baseOptions, coalesceSimultaneousTimers);

    /// <summary>
    /// Parses <paramref name="scheduleId"/> (e.g. <c>"s1:p1@3=1"</c>) and replays that exact schedule
    /// with tracing enabled.
    /// </summary>
    public static SimWorld ReplaySchedule(
        string scheduleId,
        Func<SimWorld, Task> scenario,
        SimWorldOptions? baseOptions = null,
        bool coalesceSimultaneousTimers = true)
        => SimScheduleExplorer.Replay(SimScheduleId.Parse(scheduleId), scenario, baseOptions, coalesceSimultaneousTimers);

    /// <summary>
    /// Runs a systematic multi-host fault-matrix fuzz campaign combining automated fault schedules
    /// (network partitions, asymmetric split-brain, host crashes/restarts, clock skew storms, packet loss,
    /// storage faults, and compound overlapping faults) with <see cref="SimScheduleExplorationStrategy.Hybrid"/>
    /// (DPOR + PCT) interleaving exploration. On the first failure, replays with tracing enabled, optionally
    /// delta-debug shrinks the failing fault schedule pinned to the exact failing <see cref="SimScheduleId"/>,
    /// and throws <see cref="SimFaultMatrixFailureException"/>.
    /// </summary>
    public static SimFaultMatrixResult ExploreFaultMatrix(
        Func<SimWorld, SimFaultSchedule, Task> scenario,
        SimFaultMatrixOptions options)
        => SimFaultMatrixExplorer.Explore(scenario, options);

    /// <summary>
    /// Replays a specific named case from <paramref name="options"/> under the exact
    /// <see cref="SimScheduleId"/> with tracing enabled.
    /// </summary>
    public static SimWorld ReplayFaultMatrixCase(
        SimFaultMatrixOptions options,
        string caseName,
        SimScheduleId schedule,
        Func<SimWorld, SimFaultSchedule, Task> scenario)
        => SimFaultMatrixExplorer.Replay(options, caseName, schedule, scenario);

    /// <summary>
    /// Replays a specific named case from <paramref name="options"/> under the parsed
    /// <paramref name="scheduleId"/> (e.g. <c>"s1:p1@3=1"</c> or <c>"s42:pct3@120"</c>) with tracing enabled.
    /// </summary>
    public static SimWorld ReplayFaultMatrixCase(
        SimFaultMatrixOptions options,
        string caseName,
        string scheduleId,
        Func<SimWorld, SimFaultSchedule, Task> scenario)
        => SimFaultMatrixExplorer.Replay(options, caseName, SimScheduleId.Parse(scheduleId), scenario);

    /// <summary>
    /// Replays a single <see cref="SimFaultMatrixCase"/> under the exact <see cref="SimScheduleId"/>
    /// with tracing enabled.
    /// </summary>
    public static SimWorld ReplayFaultMatrixCase(
        SimFaultMatrixCase matrixCase,
        SimScheduleId schedule,
        Func<SimWorld, SimFaultSchedule, Task> scenario,
        SimWorldOptions? baseOptions = null,
        bool coalesceSimultaneousTimers = true)
        => SimFaultMatrixExplorer.ReplayCase(caseIndex: 0, matrixCase, schedule, scenario, baseOptions, coalesceSimultaneousTimers);

    /// <summary>
    /// Replays a single <see cref="SimFaultMatrixCase"/> under the parsed <paramref name="scheduleId"/>
    /// with tracing enabled.
    /// </summary>
    public static SimWorld ReplayFaultMatrixCase(
        SimFaultMatrixCase matrixCase,
        string scheduleId,
        Func<SimWorld, SimFaultSchedule, Task> scenario,
        SimWorldOptions? baseOptions = null,
        bool coalesceSimultaneousTimers = true)
        => SimFaultMatrixExplorer.ReplayCase(caseIndex: 0, matrixCase, SimScheduleId.Parse(scheduleId), scenario, baseOptions, coalesceSimultaneousTimers);
}
