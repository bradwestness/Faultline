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
    /// to interleave another ready continuation before execution continues; outside a simulation,
    /// this method returns immediately without side effects.
    /// </summary>
    public static void Yield()
    {
        SimContext.CurrentEngine?.PreemptSync();
    }
}
