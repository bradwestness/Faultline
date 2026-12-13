namespace Faultline.Testing;

/// <summary>
/// Options controlling systematic multi-host fault-matrix generation and schedule exploration via
/// <see cref="SimRunner.ExploreFaultMatrix(Func{SimWorld, SimFaultSchedule, Task}, SimFaultMatrixOptions)"/>.
/// Combines automated multi-host fault schedules (network partitions, asymmetric split-brain, crashes,
/// clock skew, packet loss, storage faults, and compound faults) with
/// <see cref="SimScheduleExplorationStrategy.Hybrid"/> (DPOR + PCT) interleaving exploration.
/// </summary>
public sealed record SimFaultMatrixOptions
{
    /// <summary>
    /// Cluster host names targeted by automatically generated fault cases (e.g. <c>["n1", "n2", "n3"]</c>).
    /// May be empty when only <see cref="AdditionalCases"/> (or <see cref="SimFaultCategories.Baseline"/>) are used.
    /// </summary>
    public IReadOnlyList<string> Hosts { get; init; } = [];

    /// <summary>
    /// Fault categories automatically generated into the matrix.
    /// Defaults to <see cref="SimFaultCategories.DistributedProtocol"/>.
    /// </summary>
    public SimFaultCategories Categories { get; init; } = SimFaultCategories.DistributedProtocol;

    /// <summary>
    /// Virtual offset from simulation start at which generated fault actions begin.
    /// Defaults to <c>10ms</c>.
    /// </summary>
    public TimeSpan FaultStartAt { get; init; } = TimeSpan.FromMilliseconds(10);

    /// <summary>
    /// Virtual duration of temporary faults (partitions, isolations, clock skew, packet loss,
    /// storage bursts, and crash downtime before restart). Defaults to <c>50ms</c>.
    /// </summary>
    public TimeSpan FaultDuration { get; init; } = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// Maximum clock offset used for <see cref="SimFaultCategories.ClockSkew"/> and compound cases.
    /// Defaults to <c>500ms</c>.
    /// </summary>
    public TimeSpan MaxClockOffset { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Maximum clock drift rate (ppm) used for <see cref="SimFaultCategories.ClockSkew"/> and compound cases.
    /// Defaults to <c>500.0</c>.
    /// </summary>
    public double MaxClockDriftPpm { get; init; } = 500.0;

    /// <summary>
    /// Packet drop probability in <c>(0.0, 1.0]</c> used for <see cref="SimFaultCategories.PacketLoss"/>
    /// and compound cases. Defaults to <c>0.35</c>.
    /// </summary>
    public double PacketDropProbability { get; init; } = 0.35;

    /// <summary>
    /// Extra fsync delay injected for <see cref="SimFaultCategories.FsyncDelay"/> and compound cases.
    /// Defaults to <c>25ms</c>.
    /// </summary>
    public TimeSpan FsyncDelay { get; init; } = TimeSpan.FromMilliseconds(25);

    /// <summary>
    /// When <see langword="true"/> (default), <see cref="SimFaultCategories.HostCrash"/> cases schedule
    /// a matching <see cref="SimFaultAction.Restart"/> after <see cref="FaultDuration"/>. Set to
    /// <see langword="false"/> for scenarios where hosts do not define restartable entrypoints.
    /// </summary>
    public bool RestartCrashedHosts { get; init; } = true;

    /// <summary>
    /// Number of deterministic randomized compound multi-fault cases generated when
    /// <see cref="SimFaultCategories.Compound"/> is enabled. Defaults to <c>4</c>.
    /// </summary>
    public int CompoundCaseCount { get; init; } = 4;

    /// <summary>
    /// Maximum number of individual fault components combined into each generated compound case.
    /// Defaults to <c>3</c>.
    /// </summary>
    public int MaxFaultsPerCompoundCase { get; init; } = 3;

    /// <summary>
    /// Optional custom named fault cases appended after generated cases.
    /// </summary>
    public IReadOnlyList<SimFaultMatrixCase>? AdditionalCases { get; init; }

    /// <summary>
    /// Deterministic campaign seed controlling compound fault generation and per-case schedule seeds.
    /// Defaults to <c>1</c>.
    /// </summary>
    public ulong Seed { get; init; } = 1;

    /// <summary>
    /// Schedule exploration strategy executed inside each matrix case.
    /// Defaults to <see cref="SimScheduleExplorationStrategy.Hybrid"/> (DPOR-pruned bounded search + PCT).
    /// </summary>
    public SimScheduleExplorationStrategy Strategy { get; init; } = SimScheduleExplorationStrategy.Hybrid;

    /// <summary>
    /// Maximum preemption depth for bounded/hybrid exploration inside each matrix case.
    /// Defaults to <c>2</c>.
    /// </summary>
    public int MaxPreemptions { get; init; } = 2;

    /// <summary>
    /// PCT bug-depth parameter (<c>d &gt;= 1</c>) used by <see cref="SimScheduleExplorationStrategy.Hybrid"/>
    /// and <see cref="SimScheduleExplorationStrategy.Pct"/> inside each matrix case. Defaults to <c>3</c>.
    /// </summary>
    public int PctBugDepth { get; init; } = 3;

    /// <summary>
    /// Hard upper bound on schedules explored inside a single fault-matrix case. Defaults to <c>24</c>.
    /// </summary>
    public int MaxSchedulesPerCase { get; init; } = 24;

    /// <summary>
    /// Optional hard upper bound on total schedules explored across the entire matrix campaign.
    /// When <see langword="null"/> (default), every case may use up to <see cref="MaxSchedulesPerCase"/> schedules.
    /// </summary>
    public int? MaxTotalSchedules { get; init; }

    /// <summary>
    /// When <see langword="true"/> (default), enables DPOR-style schedule-space reduction inside each case.
    /// </summary>
    public bool EnableScheduleReduction { get; init; } = true;

    /// <summary>
    /// When <see langword="true"/> (default), promotes simultaneous timers into the ready queue together
    /// inside each case.
    /// </summary>
    public bool CoalesceSimultaneousTimers { get; init; } = true;

    /// <summary>
    /// When <see langword="true"/> (default), automatically delta-debug shrinks a failing case's
    /// <see cref="SimFaultSchedule"/> pinned to the exact failing <see cref="SimScheduleId"/> and attaches
    /// the minimized subset to <see cref="SimFaultMatrixFailureException.MinimalFaultSchedule"/>.
    /// </summary>
    public bool ShrinkOnFailure { get; init; } = true;

    /// <summary>
    /// When <see langword="true"/>, throws <see cref="InvalidOperationException"/> if
    /// <see cref="MaxTotalSchedules"/> stops the campaign before all matrix cases execute.
    /// </summary>
    public bool ThrowOnBudgetExhausted { get; init; }

    /// <summary>
    /// Optional base <see cref="SimWorldOptions"/> applied to every run in the campaign.
    /// </summary>
    public SimWorldOptions? BaseOptions { get; init; }
}
