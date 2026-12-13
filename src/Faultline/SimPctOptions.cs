namespace Faultline;

/// <summary>
/// Configuration for a single Probabilistic Concurrency Testing (PCT) priority-scheduled run
/// on <see cref="SimWorld"/> (Burckhardt et al., ASPLOS 2010).
/// </summary>
public sealed record SimPctOptions
{
    /// <summary>
    /// Target bug depth <c>d</c> (&gt;= 1). Selects up to <c>d - 1</c> random priority-change points
    /// where the active logical task has its priority lowered below all initial priorities.
    /// Defaults to <c>3</c> (2 priority-change points).
    /// </summary>
    public int PriorityChangeDepth { get; init; } = 3;

    /// <summary>
    /// Estimated number of scheduling decision points in the scenario, used to distribute
    /// priority-change points uniformly across execution. Defaults to <c>64</c>.
    /// </summary>
    public int EstimatedDecisionPoints { get; init; } = 64;

    /// <summary>
    /// Deterministic seed governing PCT initial task priorities and priority-change points,
    /// decoupled from <see cref="SimWorldOptions.Seed"/> so application PRNG draws stay identical
    /// when replaying the recorded <see cref="SimScheduleId"/>.
    /// </summary>
    public ulong ScheduleSeed { get; init; } = 1;
}
