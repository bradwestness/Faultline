namespace Faultline.Testing;

/// <summary>
/// Options controlling systematic schedule exploration via
/// <see cref="SimRunner.ExploreSchedules(Func{SimWorld, Task}, SimScheduleExplorationOptions?)"/>.
/// Supports iterative preemption-bounded search, dynamic partial-order reduction (DPOR),
/// Probabilistic Concurrency Testing (PCT), and adaptive hybrid exploration.
/// </summary>
public sealed record SimScheduleExplorationOptions
{
    /// <summary>
    /// Maximum number of non-default preemptions (<c>k</c>) to explore via iterative context-bounding
    /// (exploring depth <c>0</c>, then <c>1</c>, ..., up to <see cref="MaxPreemptions"/>).
    /// Cost grows as <c>O(C(D, k) * (B - 1)^k)</c> where <c>D</c> is the number of branching decision
    /// points and <c>B</c> is the average branching factor. Defaults to <c>2</c>.
    /// </summary>
    public int MaxPreemptions { get; init; } = 2;

    /// <summary>
    /// Hard upper bound on the total number of schedules executed before stopping.
    /// Defaults to <c>1000</c>.
    /// </summary>
    public int MaxSchedules { get; init; } = 1_000;

    /// <summary>
    /// Deterministic base seed used for non-scheduling PRNG operations (such as <see cref="SimRandom"/>)
    /// and for deriving deterministic PCT trial schedules. Defaults to <c>1</c>.
    /// </summary>
    public ulong Seed { get; init; } = 1;

    /// <summary>
    /// Schedule-space search strategy. Defaults to <see cref="SimScheduleSearchStrategy.PreemptionBounded"/>.
    /// </summary>
    public SimScheduleSearchStrategy Strategy { get; init; } = SimScheduleSearchStrategy.PreemptionBounded;

    /// <summary>
    /// Schedule-space reduction heuristic applied during preemption-bounded search (including the bounded
    /// phase of <see cref="SimScheduleSearchStrategy.Hybrid"/>). Defaults to
    /// <see cref="SimScheduleReductionMode.None"/> to preserve exact exhaustive behavior.
    /// </summary>
    public SimScheduleReductionMode Reduction { get; init; } = SimScheduleReductionMode.None;

    /// <summary>
    /// Target bug depth <c>d</c> (&gt;= 1) for <see cref="SimScheduleSearchStrategy.ProbabilisticConcurrencyTesting"/>
    /// and the PCT fallback phase of <see cref="SimScheduleSearchStrategy.Hybrid"/>. Selects up to
    /// <c>d - 1</c> random priority-change points per trial. Defaults to <c>3</c>.
    /// </summary>
    public int PriorityChangeDepth { get; init; } = 3;

    /// <summary>
    /// Optional explicit decision-point length estimate (<c>L</c> &gt;= 1) for distributing PCT
    /// priority-change points. When <see langword="null"/> (default), automatically calibrated from
    /// observed decision points during exploration.
    /// </summary>
    public int? PctEstimatedDecisionPoints { get; init; }

    /// <summary>
    /// For <see cref="SimScheduleSearchStrategy.Hybrid"/>, the fraction of <see cref="MaxSchedules"/>
    /// in <c>(0.0, 1.0)</c> allocated to the initial preemption-bounded phase before switching to PCT
    /// if <see cref="MaxPreemptions"/> is not exhausted. Defaults to <c>0.5</c>.
    /// </summary>
    public double HybridBoundedShare { get; init; } = 0.5;

    /// <summary>
    /// When <see langword="true"/> (default), timers sharing the exact same virtual timestamp are
    /// promoted into the ready queue together so simultaneous deadlines and concurrent operations can
    /// interleave at <see cref="Sim.Yield"/> points without hand-arranging timing.
    /// </summary>
    public bool CoalesceSimultaneousTimers { get; init; } = true;

    /// <summary>
    /// When <see langword="true"/>, throws <see cref="InvalidOperationException"/> if
    /// <see cref="MaxSchedules"/> is reached before exhausting <see cref="MaxPreemptions"/>
    /// in preemption-bounded or hybrid mode. When <see langword="false"/> (default), stops cleanly
    /// and reports <see cref="SimScheduleExplorationResult.BudgetExhausted"/> as <see langword="true"/>.
    /// </summary>
    public bool ThrowOnBudgetExhausted { get; init; }

    /// <summary>
    /// Optional base simulation options applied to each explored schedule.
    /// </summary>
    public SimWorldOptions? BaseOptions { get; init; }
}
