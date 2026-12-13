namespace Faultline.Testing;

/// <summary>
/// Summary returned by <see cref="SimRunner.ExploreSchedules(Func{SimWorld, Task}, SimScheduleExplorationOptions?)"/>
/// reporting how many schedules were explored, the highest preemption depth completely exhausted,
/// whether the <see cref="SimScheduleExplorationOptions.MaxSchedules"/> budget cap was hit, and
/// strategy/reduction telemetry (DPOR pruned branches and PCT trial count).
/// </summary>
public sealed record SimScheduleExplorationResult(
    ulong Seed,
    int SchedulesExplored,
    int MaxPreemptionsConfigured,
    int HighestCompletedPreemptionDepth,
    bool BudgetExhausted,
    int MaxDecisionPointsObserved)
{
    /// <summary>
    /// Search strategy executed for this exploration run.
    /// </summary>
    public SimScheduleSearchStrategy Strategy { get; init; } = SimScheduleSearchStrategy.PreemptionBounded;

    /// <summary>
    /// Partial-order reduction mode applied during preemption-bounded search.
    /// </summary>
    public SimScheduleReductionMode Reduction { get; init; } = SimScheduleReductionMode.None;

    /// <summary>
    /// Number of redundant child branches pruned by DPOR and sleep-set analysis.
    /// </summary>
    public int PrunedBranches { get; init; }

    /// <summary>
    /// Number of Probabilistic Concurrency Testing (PCT) priority-scheduled trials executed.
    /// </summary>
    public int PctTrialsExecuted { get; init; }

    /// <summary>
    /// Configured PCT priority-change bug depth (<c>0</c> when PCT was not used).
    /// </summary>
    public int PriorityChangeDepth { get; init; }
}
