namespace Faultline.Testing;

/// <summary>
/// Executes Probabilistic Concurrency Testing (PCT) priority-scheduled trials with dynamic
/// decision-point length calibration and exact <see cref="SimScheduleId"/> replay on failure.
/// </summary>
internal static class SimPctScheduleExplorer
{
    private const ulong TrialSeedSalt = 0x5043_5453_4545_4431UL;

    public static (int TrialsExecuted, int MaxDecisionPoints) RunTrials(
        Func<SimWorld, Task> scenario,
        SimScheduleExplorationOptions opts,
        int trialCount,
        int initialMaxDecisionPoints,
        int priorSchedulesExplored)
    {
        var trialSeedRng = new SimRandom(opts.Seed ^ TrialSeedSalt);
        var maxDecisionPoints = initialMaxDecisionPoints;
        var executed = 0;

        for (var i = 0; i < trialCount; i++)
        {
            executed++;
            var estimatedDecisions = opts.PctEstimatedDecisionPoints
                ?? (maxDecisionPoints > 0 ? maxDecisionPoints : 64);

            var pctOptions = new SimPctOptions
            {
                PriorityChangeDepth = opts.PriorityChangeDepth,
                EstimatedDecisionPoints = estimatedDecisions,
                ScheduleSeed = trialSeedRng.NextUInt64(),
            };

            var world = ExecutePctTrial(scenario, opts, pctOptions, priorSchedulesExplored + executed);
            var observedCount = world.ObservedDecisionPoints.Count;
            if (observedCount > maxDecisionPoints)
            {
                maxDecisionPoints = observedCount;
            }
        }

        return (executed, maxDecisionPoints);
    }

    private static SimWorld ExecutePctTrial(
        Func<SimWorld, Task> scenario,
        SimScheduleExplorationOptions opts,
        SimPctOptions pctOptions,
        int totalSchedulesExplored)
    {
        var baseOptions = opts.BaseOptions;
        var worldOptions = (baseOptions ?? new SimWorldOptions()) with
        {
            Seed = opts.Seed,
            Schedule = null,
            Pct = pctOptions,
            TrackScheduleDependencies = false,
            CoalesceSimultaneousTimers = opts.CoalesceSimultaneousTimers || (baseOptions?.CoalesceSimultaneousTimers ?? false),
            EnableTracing = baseOptions?.EnableTracing ?? false,
        };

        var world = new SimWorld(worldOptions);
        try
        {
            world.Run(scenario);
            return world;
        }
        catch (Exception ex)
        {
            var failingSchedule = world.ExecutedSchedule ?? new SimScheduleId(opts.Seed);

            // Replay via standard SimScheduleController with tracing enabled to prove exact replayability.
            _ = SimScheduleExplorer.ExecuteSchedule(
                failingSchedule,
                scenario,
                opts,
                totalSchedulesExplored,
                enableTracing: true,
                trackDependencies: false);

            // Defensive fallback if a non-deterministic scenario did not fail on scripted replay.
            throw new SimScheduleFailureException(
                failingSchedule,
                totalSchedulesExplored,
                world.CurrentTime,
                world.StepCount,
                world.Trace?.FormatTail(),
                ex);
        }
    }
}
