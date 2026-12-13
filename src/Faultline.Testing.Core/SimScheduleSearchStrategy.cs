namespace Faultline.Testing;

/// <summary>
/// Schedule-space search strategy used by
/// <see cref="SimRunner.ExploreSchedules(Func{SimWorld, Task}, SimScheduleExplorationOptions?)"/>.
/// </summary>
public enum SimScheduleSearchStrategy
{
    /// <summary>
    /// Exhaustive iterative preemption-bounded search (CHESS-style: depth <c>0, 1, ..., MaxPreemptions</c>).
    /// Guarantees finding the minimal-preemption counterexample first when within
    /// <see cref="SimScheduleExplorationOptions.MaxSchedules"/>.
    /// </summary>
    PreemptionBounded = 0,

    /// <summary>
    /// Probabilistic Concurrency Testing (PCT) priority-change depth scheduling (Burckhardt et al., ASPLOS 2010).
    /// Assigns randomized deterministic priorities to logical tasks per trial and lowers the active task's
    /// priority at <see cref="SimScheduleExplorationOptions.PriorityChangeDepth"/> - 1 random change points,
    /// scaling to large concurrent state spaces with polynomial bug-finding guarantees.
    /// </summary>
    ProbabilisticConcurrencyTesting = 1,

    /// <summary>
    /// Adaptive portfolio strategy: starts with preemption-bounded search (with optional DPOR reduction)
    /// for up to <see cref="SimScheduleExplorationOptions.HybridBoundedShare"/> of
    /// <see cref="SimScheduleExplorationOptions.MaxSchedules"/>, and if exhaustive search hits that cap
    /// before exhausting <see cref="SimScheduleExplorationOptions.MaxPreemptions"/>, seamlessly switches
    /// to PCT priority-change scheduling for the remaining schedule budget.
    /// </summary>
    Hybrid = 2,
}
