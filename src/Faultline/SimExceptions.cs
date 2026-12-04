using System.Text;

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

/// <summary>
/// Thrown when a simulated host's entrypoint or background task faults with an unhandled exception
/// while <see cref="SimWorldOptions.FailOnHostFault"/> is <see langword="true"/>.
/// </summary>
public sealed class SimHostFaultException : SimException
{
    public SimHostFaultException(
        string hostName,
        ulong seed,
        DateTimeOffset simTime,
        long stepCount,
        string? traceTail,
        Exception innerException)
        : base(BuildMessage(hostName, traceTail, innerException), seed, simTime, stepCount, innerException)
    {
        HostName = hostName;
        TraceTail = traceTail;
    }

    public string HostName { get; }

    public string? TraceTail { get; }

    private static string BuildMessage(string hostName, string? traceTail, Exception innerException)
    {
        var sb = new StringBuilder();
        sb.Append("Host '").Append(hostName).Append("' faulted with ")
          .Append(innerException.GetType().Name).Append(": ").Append(innerException.Message);

        if (!string.IsNullOrWhiteSpace(traceTail))
        {
            sb.AppendLine()
              .AppendLine("--- Trace Tail ---")
              .Append(traceTail);
        }

        return sb.ToString();
    }
}
