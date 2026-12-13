namespace Faultline.Testing;

/// <summary>
/// Partial-order schedule-space reduction heuristic applied during preemption-bounded exploration.
/// </summary>
public enum SimScheduleReductionMode
{
    /// <summary>
    /// No partial-order reduction; explores every observed branching decision point.
    /// </summary>
    None = 0,

    /// <summary>
    /// Dynamic partial-order reduction (DPOR) with sleep sets using observed Faultline dependencies
    /// (synchronous <see cref="Sim.Yield"/> preemption points, virtual network endpoints/streams,
    /// virtual filesystem paths, semaphores, host crashes/restarts, cross-lane wakeups, shared RNG,
    /// and explicit <see cref="Sim.RecordSharedAccess(string, bool)"/> markers).
    /// Same-host lanes are conservatively treated as dependent to protect uninstrumented in-process
    /// shared state, while independent <see cref="SimHost"/> nodes commute and are pruned.
    /// </summary>
    DynamicPartialOrder = 1,

    /// <summary>
    /// Aggressive lane-level DPOR with sleep sets that treats distinct logical tasks/lanes as
    /// independent even on the same <see cref="SimHost"/> unless they share an observed dependency
    /// (<see cref="Sim.Yield"/>, network, storage, semaphore, wakeup, host lifecycle, shared RNG, or
    /// <see cref="Sim.RecordSharedAccess(string, bool)"/>). Ideal for single-host actor, channel, or
    /// rewritten lock-free workloads with large concurrent fan-out.
    /// </summary>
    Aggressive = 2,
}
