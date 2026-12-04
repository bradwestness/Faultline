namespace Faultline.Testing;

/// <summary>
/// Options controlling systematic bounded-preemption schedule exploration via
/// <see cref="SimRunner.ExploreSchedules(Func{SimWorld, Task}, SimScheduleExplorationOptions?)"/>.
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
    /// Deterministic base seed used for non-scheduling PRNG operations (such as <see cref="SimRandom"/>).
    /// Defaults to <c>1</c>.
    /// </summary>
    public ulong Seed { get; init; } = 1;

    /// <summary>
    /// When <see langword="true"/> (default), timers sharing the exact same virtual timestamp are
    /// promoted into the ready queue together so simultaneous deadlines and concurrent operations can
    /// interleave at <see cref="Sim.Yield"/> points without hand-arranging timing.
    /// </summary>
    public bool CoalesceSimultaneousTimers { get; init; } = true;

    /// <summary>
    /// When <see langword="true"/>, throws <see cref="InvalidOperationException"/> if
    /// <see cref="MaxSchedules"/> is reached before exhausting <see cref="MaxPreemptions"/>.
    /// When <see langword="false"/> (default), stops cleanly and reports
    /// <see cref="SimScheduleExplorationResult.BudgetExhausted"/> as <see langword="true"/>.
    /// </summary>
    public bool ThrowOnBudgetExhausted { get; init; }

    /// <summary>
    /// Optional base simulation options applied to each explored schedule.
    /// </summary>
    public SimWorldOptions? BaseOptions { get; init; }
}
