using System.Globalization;
using System.Text;

namespace Faultline.Testing;

/// <summary>
/// Thrown when <see cref="SimRunner.SweepCancellation(Func{SimWorld, CancellationToken, Task}, Func{SimWorld, Task}, ulong, int?, SimWorldOptions?)"/>
/// or <see cref="SimRunner.SweepException(Func{SimWorld, Task}, Func{Exception}, Func{SimWorld, Task}, ulong, int?, SimWorldOptions?)"/>
/// detects a cleanup invariant violation, unexpected exception, or unobserved host task fault at a specific await point.
/// </summary>
public sealed class SimFaultSweepFailureException : Exception
{
    public SimFaultSweepFailureException(
        ulong seed,
        int faultPoint,
        int totalAwaitPoints,
        SimFaultKind faultKind,
        string? awaitSite,
        DateTimeOffset simTime,
        long stepCount,
        string? traceTail,
        Exception innerException)
        : base(BuildMessage(seed, faultPoint, totalAwaitPoints, faultKind, awaitSite, simTime, stepCount, traceTail, innerException), innerException)
    {
        Seed = seed;
        FaultPoint = faultPoint;
        TotalAwaitPoints = totalAwaitPoints;
        FaultKind = faultKind;
        AwaitSite = awaitSite;
        SimTime = simTime;
        StepCount = stepCount;
        TraceTail = traceTail;
    }

    public ulong Seed { get; }

    /// <summary>
    /// 1-based await point at which the fault was injected (or <c>0</c> if the baseline run failed).
    /// </summary>
    public int FaultPoint { get; }

    public int TotalAwaitPoints { get; }

    public SimFaultKind FaultKind { get; }

    public string? AwaitSite { get; }

    public DateTimeOffset SimTime { get; }

    public long StepCount { get; }

    public string? TraceTail { get; }

    private static string BuildMessage(
        ulong seed,
        int faultPoint,
        int totalAwaitPoints,
        SimFaultKind faultKind,
        string? awaitSite,
        DateTimeOffset simTime,
        long stepCount,
        string? traceTail,
        Exception inner)
    {
        var sb = new StringBuilder();
        sb.Append("Faultline ")
          .Append(faultKind)
          .Append(" sweep failed at await #")
          .Append(faultPoint.ToString(CultureInfo.InvariantCulture))
          .Append('/')
          .Append(totalAwaitPoints.ToString(CultureInfo.InvariantCulture))
          .Append(" on Seed=")
          .Append(seed.ToString(CultureInfo.InvariantCulture))
          .Append(" (SimTime=")
          .Append(simTime.ToString("O", CultureInfo.InvariantCulture))
          .Append(", Steps=")
          .Append(stepCount.ToString(CultureInfo.InvariantCulture))
          .AppendLine(").");

        if (!string.IsNullOrWhiteSpace(awaitSite))
        {
            sb.Append("Await site: ").AppendLine(awaitSite);
        }

        sb.Append("Failure: ").Append(inner.GetType().Name).Append(": ").AppendLine(inner.Message);

        if (!string.IsNullOrWhiteSpace(traceTail))
        {
            sb.AppendLine("--- Trace Tail ---").AppendLine(traceTail);
        }

        return sb.ToString().TrimEnd();
    }
}
