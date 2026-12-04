namespace Faultline.Testing;

/// <summary>
/// Per-pass metadata passed to sweep invariant callbacks in <see cref="SimRunner.SweepCancellation(Func{SimWorld, CancellationToken, Task}, Func{SimWorld, SimFaultSweepContext, Task}, SimFaultSweepOptions?)"/>
/// and <see cref="SimRunner.SweepException(Func{SimWorld, Task}, Func{Exception}, Func{SimWorld, SimFaultSweepContext, Task}, SimFaultSweepOptions?)"/>.
/// </summary>
public sealed record SimFaultSweepContext(
    int FaultPoint,
    int TotalAwaitPoints,
    SimFaultKind FaultKind,
    string? AwaitSite,
    bool FaultInjected,
    bool ScenarioCanceled,
    Exception? SurfacedException,
    CancellationToken SweepCancellationToken);
