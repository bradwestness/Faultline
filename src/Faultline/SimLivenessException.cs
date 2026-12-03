using System.Text;

namespace Faultline;

/// <summary>
/// Thrown when a liveness or bounded-progress assertion fails — either because a condition
/// did not become true within its virtual-time budget or because the simulation reached quiescence
/// (only idle timers or no work remaining) while work was still outstanding.
/// </summary>
public sealed class SimLivenessException : SimException
{
    private readonly string _fullMessage;

    public SimLivenessException(
        string message,
        ulong seed,
        DateTimeOffset simTime,
        long stepCount,
        string? description = null,
        TimeSpan? boundedDuration = null,
        int pendingTimerCount = 0,
        string? traceTail = null)
        : base(message, seed, simTime, stepCount)
    {
        Description = description;
        BoundedDuration = boundedDuration;
        PendingTimerCount = pendingTimerCount;
        TraceTail = traceTail;
        _fullMessage = BuildFullMessage(base.Message, traceTail);
    }

    public string? Description { get; }

    public TimeSpan? BoundedDuration { get; }

    public int PendingTimerCount { get; }

    public string? TraceTail { get; }

    public override string Message => _fullMessage;

    private static string BuildFullMessage(string baseMessage, string? traceTail)
    {
        if (string.IsNullOrWhiteSpace(traceTail))
        {
            return baseMessage;
        }

        var sb = new StringBuilder(baseMessage.Length + traceTail.Length + 32);
        sb.AppendLine(baseMessage)
          .AppendLine("--- Trace Tail ---")
          .Append(traceTail);
        return sb.ToString();
    }
}
