using System.ComponentModel;

namespace Faultline;

/// <summary>
/// Ambient simulation hooks that are safe to call from synchronous code.
/// Outside an active <see cref="SimWorld"/>, every method is a zero-cost no-op.
/// </summary>
public static class Sim
{
    /// <summary>
    /// Marks a cooperative preemption point inside synchronous code.
    /// When running inside a Faultline simulation, allows the active <see cref="SimSchedulingPolicy"/>
    /// to interleave another ready continuation before execution continues (unless the current task
    /// holds a synchronous mutual-exclusion lock entered via <see cref="EnterSyncLock"/>); outside a
    /// simulation, this method returns immediately without side effects.
    /// </summary>
    public static void Yield()
    {
        SimContext.CurrentEngine?.PreemptSync();
    }

    /// <summary>
    /// Marks entry into a synchronous mutual-exclusion critical section (such as <c>lock</c>,
    /// <see cref="Monitor.Enter(object)"/>, or <see cref="Lock.EnterScope()"/>).
    /// While one or more synchronous locks are held, <see cref="Yield"/> is suppressed so another
    /// simulated task running on the same OS thread cannot re-enter a reentrant lock mid-critical-section.
    /// Outside an active simulation, this method is a zero-cost no-op.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void EnterSyncLock()
    {
        SimContext.CurrentEngine?.EnterSyncLock();
    }

    /// <summary>
    /// Marks exit from a synchronous mutual-exclusion critical section previously entered via
    /// <see cref="EnterSyncLock"/>. Outside an active simulation, this method is a zero-cost no-op.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void ExitSyncLock()
    {
        SimContext.CurrentEngine?.ExitSyncLock();
    }

    /// <summary>
    /// Records an explicit read or write access to a named shared resource for dynamic partial-order
    /// reduction (DPOR) dependency tracking. Useful when concurrent tasks across hosts or lanes share
    /// custom in-memory state outside intercepted BCL/network/storage primitives. Outside an active
    /// simulation (or when <see cref="SimWorldOptions.TrackScheduleDependencies"/> is <see langword="false"/>),
    /// this method is a zero-cost no-op.
    /// </summary>
    public static void RecordSharedAccess(string resourceName, bool isWrite = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceName);
        SimContext.CurrentEngine?.RecordCustomResourceAccess(resourceName, isWrite);
    }
}
