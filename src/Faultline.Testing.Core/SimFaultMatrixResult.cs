using System.Collections.Immutable;

namespace Faultline.Testing;

/// <summary>
/// Summary returned by <see cref="SimRunner.ExploreFaultMatrix(Func{SimWorld, SimFaultSchedule, Task}, SimFaultMatrixOptions)"/>
/// detailing every fault-matrix case executed, total schedules explored, DPOR pruned schedules,
/// and whether <see cref="SimFaultMatrixOptions.MaxTotalSchedules"/> stopped the campaign early.
/// </summary>
public sealed record SimFaultMatrixResult(
    ulong Seed,
    SimScheduleExplorationStrategy Strategy,
    int TotalCasesConfigured,
    int CasesExecuted,
    int TotalSchedulesExplored,
    int TotalPrunedSchedules,
    bool BudgetExhausted,
    ImmutableArray<SimFaultMatrixCaseResult> CaseResults);
