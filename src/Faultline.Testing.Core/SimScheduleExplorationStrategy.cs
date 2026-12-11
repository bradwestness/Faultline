namespace Faultline.Testing;

/// <summary>
/// Schedule exploration strategy used by
/// <see cref="SimRunner.ExploreSchedules(Func{SimWorld, Task}, SimScheduleExplorationOptions?)"/>.
/// </summary>
public enum SimScheduleExplorationStrategy
{
    /// <summary>
    /// CHESS-style iterative preemption-bounded BFS (<c>0, 1, ..., MaxPreemptions</c>),
    /// optionally accelerated by DPOR-style schedule-space reduction.
    /// </summary>
    BoundedPreemption,

    /// <summary>
    /// Probabilistic Concurrency Testing (PCT) priority-change depth scheduling (Burckhardt et al., ASPLOS 2010),
    /// exploring randomized priority permutations with <see cref="SimScheduleExplorationOptions.PctBugDepth"/> - 1
    /// priority-lowering change points per trial.
    /// </summary>
    Pct,

    /// <summary>
    /// Exhaustively explores bounded preemption depths <c>0</c> and <c>1</c> first (guaranteed minimal
    /// 0/1-preemption coverage plus an exact baseline step count), then spends the remaining
    /// <see cref="SimScheduleExplorationOptions.MaxSchedules"/> budget on PCT trials.
    /// </summary>
    Hybrid,
}
