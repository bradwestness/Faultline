using System.Globalization;

namespace Faultline.Testing;

/// <summary>
/// Schedule explorer supporting CHESS-style iterative preemption-bounded BFS (with DPOR-style
/// schedule-space reduction), Probabilistic Concurrency Testing (PCT), and Hybrid exploration.
/// </summary>
internal static class SimScheduleExplorer
{
    public static SimScheduleExplorationResult Explore(
        Func<SimWorld, Task> scenario,
        SimScheduleExplorationOptions? options)
    {
        ArgumentNullException.ThrowIfNull(scenario);

        var opts = options ?? new SimScheduleExplorationOptions();
        ArgumentOutOfRangeException.ThrowIfNegative(opts.MaxPreemptions);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(opts.MaxSchedules);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(opts.PctBugDepth);

        return opts.Strategy switch
        {
            SimScheduleExplorationStrategy.BoundedPreemption => ExploreBounded(scenario, opts),
            SimScheduleExplorationStrategy.Pct => ExplorePct(scenario, opts),
            SimScheduleExplorationStrategy.Hybrid => ExploreHybrid(scenario, opts),
            _ => throw new ArgumentOutOfRangeException(nameof(options), $"Unsupported exploration strategy '{opts.Strategy}'."),
        };
    }

    public static SimWorld Replay(
        SimScheduleId schedule,
        Func<SimWorld, Task> scenario,
        SimWorldOptions? baseOptions,
        bool coalesceSimultaneousTimers = true)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentNullException.ThrowIfNull(scenario);

        var opts = new SimScheduleExplorationOptions
        {
            Seed = schedule.Seed,
            CoalesceSimultaneousTimers = coalesceSimultaneousTimers,
            BaseOptions = baseOptions,
        };

        return ExecuteSchedule(schedule, scenario, opts, schedulesExplored: 1, enableTracing: true);
    }

    private static SimScheduleExplorationResult ExploreBounded(
        Func<SimWorld, Task> scenario,
        SimScheduleExplorationOptions opts)
    {
        var reducer = opts.EnableScheduleReduction ? new SimScheduleReducer() : null;
        var state = RunBoundedFrontier(scenario, opts, maxDepth: opts.MaxPreemptions, reducer, out _);

        if (state.BudgetExhausted && opts.ThrowOnBudgetExhausted)
        {
            throw new InvalidOperationException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Schedule exploration exhausted MaxSchedules={opts.MaxSchedules} after completing preemption depth {state.HighestCompletedDepth} of {opts.MaxPreemptions} (max decision points observed: {state.MaxDecisionPoints})."));
        }

        return new SimScheduleExplorationResult(
            opts.Seed,
            state.Explored,
            opts.MaxPreemptions,
            state.HighestCompletedDepth,
            state.BudgetExhausted,
            state.MaxDecisionPoints,
            reducer?.PrunedCount ?? 0);
    }

    private static SimScheduleExplorationResult ExplorePct(
        Func<SimWorld, Task> scenario,
        SimScheduleExplorationOptions opts)
    {
        var explored = 0;
        var maxDecisionPoints = 0;

        // Baseline run establishes deterministic step-length estimate for PCT change-point sampling.
        var baseline = ExecuteSchedule(new SimScheduleId(opts.Seed), scenario, opts, ++explored, enableTracing: false);
        var baselineDecisions = baseline.ObservedDecisionPoints.Count;
        maxDecisionPoints = baselineDecisions;
        var stepEstimate = Math.Max(1, baselineDecisions);

        RunPctTrials(scenario, opts, ref explored, ref maxDecisionPoints, ref stepEstimate);

        return new SimScheduleExplorationResult(
            opts.Seed,
            explored,
            opts.PctBugDepth,
            HighestCompletedPreemptionDepth: 0,
            BudgetExhausted: false,
            maxDecisionPoints,
            PrunedSchedules: 0);
    }

    private static SimScheduleExplorationResult ExploreHybrid(
        Func<SimWorld, Task> scenario,
        SimScheduleExplorationOptions opts)
    {
        var reducer = opts.EnableScheduleReduction ? new SimScheduleReducer() : null;
        var boundedCap = Math.Min(1, opts.MaxPreemptions);
        // Reserve at least half the schedule budget for PCT when MaxSchedules >= 4 so large
        // depth-1 frontiers (common in real connection pools/protocols) never starve PCT trials.
        var boundedBudget = opts.MaxSchedules >= 4
            ? Math.Max(1, opts.MaxSchedules / 2)
            : opts.MaxSchedules;
        var boundedOpts = opts with { MaxSchedules = boundedBudget };
        var state = RunBoundedFrontier(scenario, boundedOpts, maxDepth: boundedCap, reducer, out var observedStepEstimate);

        var explored = state.Explored;
        var maxDecisionPoints = state.MaxDecisionPoints;
        var stepEstimate = Math.Max(1, observedStepEstimate);

        if (explored < opts.MaxSchedules)
        {
            RunPctTrials(scenario, opts, ref explored, ref maxDecisionPoints, ref stepEstimate);
        }

        return new SimScheduleExplorationResult(
            opts.Seed,
            explored,
            opts.MaxPreemptions,
            state.HighestCompletedDepth,
            BudgetExhausted: false,
            maxDecisionPoints,
            reducer?.PrunedCount ?? 0);
    }

    private static void RunPctTrials(
        Func<SimWorld, Task> scenario,
        SimScheduleExplorationOptions opts,
        ref int explored,
        ref int maxDecisionPoints,
        ref int stepEstimate)
    {
        var trialIndex = 0UL;
        while (explored < opts.MaxSchedules)
        {
            var trialSeed = unchecked(opts.Seed + trialIndex);
            trialIndex++;
            var schedule = SimScheduleId.ForPct(trialSeed, opts.PctBugDepth, stepEstimate);
            explored++;

            var world = ExecuteSchedule(schedule, scenario, opts, explored, enableTracing: false);
            var observed = world.ObservedDecisionPoints.Count;
            if (observed > maxDecisionPoints)
            {
                maxDecisionPoints = observed;
            }

            if (observed > stepEstimate)
            {
                stepEstimate = observed;
            }
        }
    }

    private static BoundedState RunBoundedFrontier(
        Func<SimWorld, Task> scenario,
        SimScheduleExplorationOptions opts,
        int maxDepth,
        SimScheduleReducer? reducer,
        out int observedStepEstimate)
    {
        var explored = 0;
        var maxDecisionPoints = 0;
        var highestCompletedDepth = -1;
        var budgetExhausted = false;
        observedStepEstimate = 1;

        var currentFrontier = new Queue<SimScheduleId>();
        currentFrontier.Enqueue(new SimScheduleId(opts.Seed));

        for (var depth = 0; depth <= maxDepth && currentFrontier.Count > 0; depth++)
        {
            var nextFrontier = depth < maxDepth ? new Queue<SimScheduleId>() : null;

            while (currentFrontier.Count > 0)
            {
                if (explored >= opts.MaxSchedules)
                {
                    budgetExhausted = true;
                    break;
                }

                var schedule = currentFrontier.Dequeue();
                explored++;

                var world = ExecuteSchedule(schedule, scenario, opts, explored, enableTracing: false);
                var observed = world.ObservedDecisionPoints;
                if (observed.Count > maxDecisionPoints)
                {
                    maxDecisionPoints = observed.Count;
                }

                if (observed.Count > observedStepEstimate)
                {
                    observedStepEstimate = observed.Count;
                }

                if (nextFrontier is not null)
                {
                    if (reducer is not null)
                    {
                        var fingerprint = observed.Count > 0 ? observed[^1].StateFingerprint : 0UL;
                        if (reducer.ShouldExpandSubtree(depth, fingerprint))
                        {
                            reducer.EnqueueReducedChildren(schedule, observed, nextFrontier);
                        }
                    }
                    else
                    {
                        EnqueueAllChildren(schedule, observed, nextFrontier);
                    }
                }
            }

            if (budgetExhausted)
            {
                break;
            }

            highestCompletedDepth = depth;
            if (nextFrontier is not null)
            {
                currentFrontier = nextFrontier;
            }
        }

        return new BoundedState(explored, maxDecisionPoints, highestCompletedDepth, budgetExhausted);
    }

    private static void EnqueueAllChildren(
        SimScheduleId parent,
        IReadOnlyList<SimScheduleDecisionPoint> observed,
        Queue<SimScheduleId> nextFrontier)
    {
        var minDecisionIndex = parent.PreemptionCount > 0
            ? parent.Preemptions[^1].DecisionIndex + 1
            : 0;

        for (var i = 0; i < observed.Count; i++)
        {
            var dp = observed[i];
            if (dp.DecisionIndex < minDecisionIndex || dp.ChoiceCount <= 1)
            {
                continue;
            }

            for (var choice = 1; choice < dp.ChoiceCount; choice++)
            {
                nextFrontier.Enqueue(parent.WithAdditionalPreemption(dp.DecisionIndex, choice));
            }
        }
    }

    private static SimWorld ExecuteSchedule(
        SimScheduleId schedule,
        Func<SimWorld, Task> scenario,
        SimScheduleExplorationOptions explorationOptions,
        int schedulesExplored,
        bool enableTracing)
    {
        var baseOptions = explorationOptions.BaseOptions;
        var worldOptions = (baseOptions ?? new SimWorldOptions()) with
        {
            Seed = schedule.Seed,
            Schedule = schedule,
            CoalesceSimultaneousTimers = explorationOptions.CoalesceSimultaneousTimers || (baseOptions?.CoalesceSimultaneousTimers ?? false),
            EnableTracing = enableTracing || (baseOptions?.EnableTracing ?? false),
        };

        var world = new SimWorld(worldOptions);
        try
        {
            world.Run(scenario);
            return world;
        }
        catch (Exception) when (!enableTracing)
        {
            // Replay the exact failing schedule with tracing enabled for rich diagnostics.
            _ = ExecuteSchedule(schedule, scenario, explorationOptions, schedulesExplored, enableTracing: true);
            throw;
        }
        catch (Exception ex)
        {
            throw new SimScheduleFailureException(
                schedule,
                schedulesExplored,
                world.CurrentTime,
                world.StepCount,
                world.Trace?.FormatTail(),
                ex);
        }
    }

    private readonly record struct BoundedState(
        int Explored,
        int MaxDecisionPoints,
        int HighestCompletedDepth,
        bool BudgetExhausted);
}
