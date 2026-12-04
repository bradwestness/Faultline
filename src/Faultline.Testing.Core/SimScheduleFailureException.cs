using System.Globalization;
using System.Text;

namespace Faultline.Testing;

/// <summary>
/// Thrown when <see cref="SimRunner.ExploreSchedules(Func{SimWorld, Task}, SimScheduleExplorationOptions?)"/>
/// or <see cref="SimRunner.ReplaySchedule(SimScheduleId, Func{SimWorld, Task}, SimWorldOptions?)"/>
/// discovers a failing interleaving, carrying the exact replayable <see cref="ScheduleId"/> and trace tail.
/// </summary>
public sealed class SimScheduleFailureException : Exception
{
    public SimScheduleFailureException(
        SimScheduleId scheduleId,
        int schedulesExplored,
        DateTimeOffset simTime,
        long stepCount,
        string? traceTail,
        Exception innerException)
        : base(BuildMessage(scheduleId, schedulesExplored, simTime, stepCount, traceTail, innerException), innerException)
    {
        ArgumentNullException.ThrowIfNull(scheduleId);
        ScheduleId = scheduleId;
        SchedulesExplored = schedulesExplored;
        SimTime = simTime;
        StepCount = stepCount;
        TraceTail = traceTail;
    }

    public SimScheduleId ScheduleId { get; }

    public ulong Seed => ScheduleId.Seed;

    public int SchedulesExplored { get; }

    public DateTimeOffset SimTime { get; }

    public long StepCount { get; }

    public string? TraceTail { get; }

    private static string BuildMessage(
        SimScheduleId scheduleId,
        int schedulesExplored,
        DateTimeOffset simTime,
        long stepCount,
        string? traceTail,
        Exception inner)
    {
        var sb = new StringBuilder();
        sb.Append("Faultline schedule exploration failed on Schedule=")
          .Append(scheduleId.Format())
          .Append(" (Explored=")
          .Append(schedulesExplored.ToString(CultureInfo.InvariantCulture))
          .Append(", SimTime=")
          .Append(simTime.ToString("O", CultureInfo.InvariantCulture))
          .Append(", Steps=")
          .Append(stepCount.ToString(CultureInfo.InvariantCulture))
          .AppendLine(").");
        sb.Append("Reproduce with: SimRunner.ReplaySchedule(\"")
          .Append(scheduleId.Format())
          .AppendLine("\", ...)");
        sb.Append("Failure: ").Append(inner.GetType().Name).Append(": ").AppendLine(inner.Message);

        if (!string.IsNullOrWhiteSpace(traceTail))
        {
            sb.AppendLine("--- Trace Tail ---").AppendLine(traceTail);
        }

        return sb.ToString().TrimEnd();
    }
}
