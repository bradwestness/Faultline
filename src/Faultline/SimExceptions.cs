namespace Faultline;

/// <summary>
/// Base exception for simulation failures, always carrying the reproduction seed and virtual time.
/// </summary>
public class SimException : Exception
{
    public SimException(string message, ulong seed, DateTimeOffset simTime, long stepCount, Exception? innerException = null)
        : base($"{message} [Seed={seed}, SimTime={simTime:O}, Steps={stepCount}]", innerException)
    {
        Seed = seed;
        SimTime = simTime;
        StepCount = stepCount;
    }

    public ulong Seed { get; }

    public DateTimeOffset SimTime { get; }

    public long StepCount { get; }
}

/// <summary>
/// Thrown when the simulation has no ready continuations and no pending timed events,
/// yet the scenario task has not completed.
/// </summary>
public sealed class SimDeadlockException(ulong seed, DateTimeOffset simTime, long stepCount)
    : SimException("Simulation deadlocked: no ready tasks or pending events remain while the scenario is incomplete.", seed, simTime, stepCount);

/// <summary>
/// Thrown when the simulation exceeds its configured maximum virtual duration or step budget.
/// </summary>
public sealed class SimTimeoutException(string reason, ulong seed, DateTimeOffset simTime, long stepCount)
    : SimException(reason, seed, simTime, stepCount);
