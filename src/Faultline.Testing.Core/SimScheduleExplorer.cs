using System.Globalization;

namespace Faultline.Testing;

/// <summary>
/// Schedule-space explorer supporting iterative preemption-bounded search (CHESS-style),
/// dynamic partial-order reduction (DPOR) with sleep sets, Probabilistic Concurrency Testing (PCT),
/// and adaptive hybrid portfolio search.
/// </summary>
internal static class SimScheduleExplorer
{
    private sealed record FrontierNode(
        SimScheduleId Schedule,
        SimScheduleId? ParentSchedule,
        int SplitDecisionIndex,
        Dictionary<int, SimScheduleStepSummary>? InheritedSleepLanes);

    private readonly record struct BoundedPhaseOutcome(
        int SchedulesExplored,
        int HighestCompletedDepth,
        bool BudgetExhausted,
        int MaxDecisionPoints,
        int PrunedBranches);

    public static SimScheduleExplorationResult Explore(
        Func<SimWorld, Task> scenario,
        SimScheduleExplorationOptions? options)
    {
        ArgumentNullException.ThrowIfNull(scenario);

        var opts = options ?? new SimScheduleExplorationOptions();
        ValidateOptions(opts);

        return opts.Strategy switch
        {
            SimScheduleSearchStrategy.PreemptionBounded => ExplorePreemptionBounded(scenario, opts),
            SimScheduleSearchStrategy.ProbabilisticConcurrencyTesting => ExplorePctOnly(scenario, opts),
            SimScheduleSearchStrategy.Hybrid => ExploreHybrid(scenario, opts),
            _ => throw new ArgumentOutOfRangeException(nameof(options), opts.Strategy, "Unsupported schedule search strategy."),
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

        return ExecuteSchedule(schedule, scenario, opts, schedulesExplored: 1, enableTracing: true, trackDependencies: false);
    }

    internal static SimWorld ExecuteSchedule(
        SimScheduleId schedule,
        Func<SimWorld, Task> scenario,
        SimScheduleExplorationOptions explorationOptions,
        int schedulesExplored,
        bool enableTracing,
        bool trackDependencies)
    {
        var baseOptions = explorationOptions.BaseOptions;
        var worldOptions = (baseOptions ?? new SimWorldOptions()) with
        {
            Seed = schedule.Seed,
            Schedule = schedule,
            Pct = null,
            TrackScheduleDependencies = trackDependencies,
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
            _ = ExecuteSchedule(schedule, scenario, explorationOptions, schedulesExplored, enableTracing: true, trackDependencies: false);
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

    private static void ValidateOptions(SimScheduleExplorationOptions opts)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(opts.MaxPreemptions);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(opts.MaxSchedules);
        ArgumentOutOfRangeException.ThrowIfLessThan(opts.PriorityChangeDepth, 1);

        if (opts.PctEstimatedDecisionPoints is <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(opts),
                opts.PctEstimatedDecisionPoints,
                "PctEstimatedDecisionPoints must be positive when specified.");
        }

        if (!Enum.IsDefined(opts.Strategy))
        {
            throw new ArgumentOutOfRangeException(nameof(opts), opts.Strategy, "Unsupported schedule search strategy.");
        }

        if (!Enum.IsDefined(opts.Reduction))
        {
            throw new ArgumentOutOfRangeException(nameof(opts), opts.Reduction, "Unsupported schedule reduction mode.");
        }

        if (opts.Strategy == SimScheduleSearchStrategy.Hybrid
            && (double.IsNaN(opts.HybridBoundedShare) || opts.HybridBoundedShare <= 0.0 || opts.HybridBoundedShare >= 1.0))
        {
            throw new ArgumentOutOfRangeException(
                nameof(opts),
                opts.HybridBoundedShare,
                "HybridBoundedShare must be strictly between 0.0 and 1.0.");
        }
    }

    private static SimScheduleExplorationResult ExplorePreemptionBounded(
        Func<SimWorld, Task> scenario,
        SimScheduleExplorationOptions opts)
    {
        var bounded = RunBoundedPhase(scenario, opts, opts.MaxSchedules);
        if (bounded.BudgetExhausted && opts.ThrowOnBudgetExhausted)
        {
            ThrowBudgetExhausted(opts, bounded.HighestCompletedDepth, bounded.MaxDecisionPoints);
        }

        return new SimScheduleExplorationResult(
            opts.Seed,
            bounded.SchedulesExplored,
            opts.MaxPreemptions,
            bounded.HighestCompletedDepth,
            bounded.BudgetExhausted,
            bounded.MaxDecisionPoints)
        {
            Strategy = SimScheduleSearchStrategy.PreemptionBounded,
            Reduction = opts.Reduction,
            PrunedBranches = bounded.PrunedBranches,
            PctTrialsExecuted = 0,
            PriorityChangeDepth = 0,
        };
    }

    private static SimScheduleExplorationResult ExplorePctOnly(
        Func<SimWorld, Task> scenario,
        SimScheduleExplorationOptions opts)
    {
        var (trialsExecuted, maxDecisionPoints) = SimPctScheduleExplorer.RunTrials(
            scenario,
            opts,
            trialCount: opts.MaxSchedules,
            initialMaxDecisionPoints: 0,
            priorSchedulesExplored: 0);

        return new SimScheduleExplorationResult(
            opts.Seed,
            trialsExecuted,
            opts.MaxPreemptions,
            HighestCompletedPreemptionDepth: -1,
            BudgetExhausted: false,
            maxDecisionPoints)
        {
            Strategy = SimScheduleSearchStrategy.ProbabilisticConcurrencyTesting,
            Reduction = SimScheduleReductionMode.None,
            PrunedBranches = 0,
            PctTrialsExecuted = trialsExecuted,
            PriorityChangeDepth = opts.PriorityChangeDepth,
        };
    }

    private static SimScheduleExplorationResult ExploreHybrid(
        Func<SimWorld, Task> scenario,
        SimScheduleExplorationOptions opts)
    {
        var boundedBudget = opts.MaxSchedules == 1
            ? 1
            : Math.Clamp(checked((int)Math.Round(opts.MaxSchedules * opts.HybridBoundedShare)), 1, opts.MaxSchedules - 1);

        var bounded = RunBoundedPhase(scenario, opts, boundedBudget);
        var pctTrials = 0;
        var maxDecisionPoints = bounded.MaxDecisionPoints;

        if (bounded.BudgetExhausted)
        {
            var remainingBudget = opts.MaxSchedules - bounded.SchedulesExplored;
            if (remainingBudget > 0)
            {
                (pctTrials, maxDecisionPoints) = SimPctScheduleExplorer.RunTrials(
                    scenario,
                    opts,
                    trialCount: remainingBudget,
                    initialMaxDecisionPoints: maxDecisionPoints,
                    priorSchedulesExplored: bounded.SchedulesExplored);
            }

            if (opts.ThrowOnBudgetExhausted)
            {
                ThrowBudgetExhausted(opts, bounded.HighestCompletedDepth, maxDecisionPoints);
            }
        }

        return new SimScheduleExplorationResult(
            opts.Seed,
            bounded.SchedulesExplored + pctTrials,
            opts.MaxPreemptions,
            bounded.HighestCompletedDepth,
            bounded.BudgetExhausted,
            maxDecisionPoints)
        {
            Strategy = SimScheduleSearchStrategy.Hybrid,
            Reduction = opts.Reduction,
            PrunedBranches = bounded.PrunedBranches,
            PctTrialsExecuted = pctTrials,
            PriorityChangeDepth = pctTrials > 0 ? opts.PriorityChangeDepth : 0,
        };
    }

    private static BoundedPhaseOutcome RunBoundedPhase(
        Func<SimWorld, Task> scenario,
        SimScheduleExplorationOptions opts,
        int phaseBudget)
    {
        var useDpor = opts.Reduction != SimScheduleReductionMode.None;
        var treatSameHostAsDependent = opts.Reduction == SimScheduleReductionMode.DynamicPartialOrder;
        var explored = 0;
        var maxDecisionPoints = 0;
        var highestCompletedDepth = -1;
        var budgetExhausted = false;
        var prunedBranches = 0;

        var currentFrontier = new Queue<FrontierNode>();
        currentFrontier.Enqueue(new FrontierNode(new SimScheduleId(opts.Seed), ParentSchedule: null, SplitDecisionIndex: -1, InheritedSleepLanes: null));

        for (var depth = 0; depth <= opts.MaxPreemptions && currentFrontier.Count > 0; depth++)
        {
            var nextFrontier = depth < opts.MaxPreemptions ? new Queue<FrontierNode>() : null;
            var siblingSummaries = useDpor && nextFrontier is not null
                ? new Dictionary<(SimScheduleId Parent, int DecisionIndex), List<(int LaneId, SimScheduleStepSummary Summary)>>()
                : null;

            while (currentFrontier.Count > 0)
            {
                if (explored >= phaseBudget)
                {
                    budgetExhausted = true;
                    break;
                }

                var node = currentFrontier.Dequeue();
                explored++;

                var world = ExecuteSchedule(
                    node.Schedule,
                    scenario,
                    opts,
                    explored,
                    enableTracing: false,
                    trackDependencies: useDpor && nextFrontier is not null);

                var observed = world.ObservedDecisionPoints;
                if (observed.Count > maxDecisionPoints)
                {
                    maxDecisionPoints = observed.Count;
                }

                if (nextFrontier is not null)
                {
                    prunedBranches += useDpor && world.ScheduleDependencies is { } report && siblingSummaries is not null
                        ? EnqueueChildrenDpor(node, observed, report, treatSameHostAsDependent, siblingSummaries, nextFrontier)
                        : EnqueueChildrenExhaustive(node.Schedule, observed, nextFrontier);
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

        if (!budgetExhausted)
        {
            highestCompletedDepth = opts.MaxPreemptions;
        }

        return new BoundedPhaseOutcome(explored, highestCompletedDepth, budgetExhausted, maxDecisionPoints, prunedBranches);
    }

    private static int EnqueueChildrenExhaustive(
        SimScheduleId parent,
        IReadOnlyList<SimScheduleDecisionPoint> observed,
        Queue<FrontierNode> nextFrontier)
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
                nextFrontier.Enqueue(new FrontierNode(
                    parent.WithAdditionalPreemption(dp.DecisionIndex, choice),
                    parent,
                    dp.DecisionIndex,
                    InheritedSleepLanes: null));
            }
        }

        return 0;
    }

    private static int EnqueueChildrenDpor(
        FrontierNode node,
        IReadOnlyList<SimScheduleDecisionPoint> observed,
        SimScheduleDependencyReport report,
        bool treatSameHostAsDependent,
        Dictionary<(SimScheduleId Parent, int DecisionIndex), List<(int LaneId, SimScheduleStepSummary Summary)>> siblingSummaries,
        Queue<FrontierNode> nextFrontier)
    {
        var pruned = 0;
        var minDecisionIndex = node.Schedule.PreemptionCount > 0
            ? node.Schedule.Preemptions[^1].DecisionIndex + 1
            : 0;

        var activeSleep = BuildInitialSleepSet(node, report, treatSameHostAsDependent, siblingSummaries);
        var previousDecisionIndex = node.ParentSchedule is not null ? node.SplitDecisionIndex : -1;

        for (var i = 0; i < observed.Count; i++)
        {
            var dp = observed[i];
            if (dp.DecisionIndex < minDecisionIndex || dp.ChoiceCount <= 1)
            {
                continue;
            }

            if (previousDecisionIndex >= 0 && activeSleep is { Count: > 0 })
            {
                activeSleep = report.AdvanceSleepSet(previousDecisionIndex, dp.DecisionIndex, activeSleep, treatSameHostAsDependent);
            }

            for (var choice = 1; choice < dp.ChoiceCount; choice++)
            {
                if (report.ShouldExploreBranch(dp.DecisionIndex, choice, treatSameHostAsDependent, activeSleep))
                {
                    var inherited = activeSleep is { Count: > 0 }
                        ? new Dictionary<int, SimScheduleStepSummary>(activeSleep)
                        : null;
                    nextFrontier.Enqueue(new FrontierNode(
                        node.Schedule.WithAdditionalPreemption(dp.DecisionIndex, choice),
                        node.Schedule,
                        dp.DecisionIndex,
                        inherited));
                }
                else
                {
                    pruned++;
                }
            }

            previousDecisionIndex = dp.DecisionIndex;
        }

        return pruned;
    }

    private static Dictionary<int, SimScheduleStepSummary>? BuildInitialSleepSet(
        FrontierNode node,
        SimScheduleDependencyReport report,
        bool treatSameHostAsDependent,
        Dictionary<(SimScheduleId Parent, int DecisionIndex), List<(int LaneId, SimScheduleStepSummary Summary)>> siblingSummaries)
    {
        var activeSleep = node.InheritedSleepLanes is { Count: > 0 }
            ? new Dictionary<int, SimScheduleStepSummary>(node.InheritedSleepLanes)
            : null;

        if (node.ParentSchedule is null || node.SplitDecisionIndex < 0 || report.IsSyncPreemptionDecision(node.SplitDecisionIndex))
        {
            return activeSleep;
        }

        var executedSplit = report.GetExecutedStepSummary(node.SplitDecisionIndex);
        if (executedSplit is null || executedSplit.LaneId <= 0)
        {
            return activeSleep;
        }

        var groupKey = (node.ParentSchedule, node.SplitDecisionIndex);
        if (!siblingSummaries.TryGetValue(groupKey, out var earlierSiblings))
        {
            earlierSiblings = [];
            siblingSummaries.Add(groupKey, earlierSiblings);
        }

        HashSet<int>? conflictingSiblingLanes = null;
        for (var i = 0; i < earlierSiblings.Count; i++)
        {
            var (siblingLaneId, siblingSummary) = earlierSiblings[i];
            if (siblingLaneId == executedSplit.LaneId
                || !report.HasUniqueCandidateLane(node.SplitDecisionIndex, siblingLaneId))
            {
                continue;
            }

            if (executedSplit.ConflictsWith(siblingSummary, treatSameHostAsDependent))
            {
                conflictingSiblingLanes ??= [];
                conflictingSiblingLanes.Add(siblingLaneId);
                activeSleep?.Remove(siblingLaneId);
                continue;
            }

            if (executedSplit.EnqueuedWork && siblingSummary.EnqueuedWork)
            {
                continue;
            }

            if (conflictingSiblingLanes is null || !conflictingSiblingLanes.Contains(siblingLaneId))
            {
                activeSleep ??= [];
                activeSleep[siblingLaneId] = siblingSummary;
            }
        }

        if (report.HasUniqueCandidateLane(node.SplitDecisionIndex, executedSplit.LaneId))
        {
            earlierSiblings.Add((executedSplit.LaneId, executedSplit));
        }

        return activeSleep;
    }

    private static void ThrowBudgetExhausted(
        SimScheduleExplorationOptions opts,
        int highestCompletedDepth,
        int maxDecisionPoints)
    {
        throw new InvalidOperationException(
            string.Create(
                CultureInfo.InvariantCulture,
                $"Schedule exploration exhausted MaxSchedules={opts.MaxSchedules} after completing preemption depth {highestCompletedDepth} of {opts.MaxPreemptions} (max decision points observed: {maxDecisionPoints})."));
    }
}
