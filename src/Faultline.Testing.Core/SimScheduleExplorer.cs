using System.Globalization;

namespace Faultline.Testing;

/// <summary>
/// Iterative preemption-bounded schedule explorer (CHESS-style iterative context-bounding).
/// Explores schedules in increasing preemption count (<c>0, 1, ..., MaxPreemptions</c>) so the
/// minimal-preemption counterexample is always found first, subject to a hard <c>MaxSchedules</c> budget.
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

        var explored = 0;
        var maxDecisionPoints = 0;
        var highestCompletedDepth = -1;
        var budgetExhausted = false;

        var currentFrontier = new Queue<SimScheduleId>();
        currentFrontier.Enqueue(new SimScheduleId(opts.Seed));

        for (var depth = 0; depth <= opts.MaxPreemptions && currentFrontier.Count > 0; depth++)
        {
            var nextFrontier = depth < opts.MaxPreemptions ? new Queue<SimScheduleId>() : null;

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

                if (nextFrontier is not null)
                {
                    EnqueueChildren(schedule, observed, nextFrontier);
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

        if (budgetExhausted && opts.ThrowOnBudgetExhausted)
        {
            throw new InvalidOperationException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Schedule exploration exhausted MaxSchedules={opts.MaxSchedules} after completing preemption depth {highestCompletedDepth} of {opts.MaxPreemptions} (max decision points observed: {maxDecisionPoints})."));
        }

        return new SimScheduleExplorationResult(
            opts.Seed,
            explored,
            opts.MaxPreemptions,
            highestCompletedDepth,
            budgetExhausted,
            maxDecisionPoints);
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

    private static void EnqueueChildren(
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
}
