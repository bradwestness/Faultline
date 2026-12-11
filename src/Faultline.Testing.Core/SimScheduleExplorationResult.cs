namespace Faultline.Testing;

/// <summary>
/// Summary returned by <see cref="SimRunner.ExploreSchedules(Func{SimWorld, Task}, SimScheduleExplorationOptions?)"/>
/// reporting how many schedules were explored, the highest preemption depth completely exhausted,
/// and whether the <see cref="SimScheduleExplorationOptions.MaxSchedules"/> budget cap was hit.
/// </summary>
public sealed record SimScheduleExplorationResult(
    ulong Seed,
    int SchedulesExplored,
    int MaxPreemptionsConfigured,
    int HighestCompletedPreemptionDepth,
    bool BudgetExhausted,
    int MaxDecisionPointsObserved,
    int PrunedSchedules = 0);
