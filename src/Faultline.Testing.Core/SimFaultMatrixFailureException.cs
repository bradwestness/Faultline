using System.Globalization;
using System.Text;

namespace Faultline.Testing;

/// <summary>
/// Thrown when <see cref="SimRunner.ExploreFaultMatrix(Func{SimWorld, SimFaultSchedule, Task}, SimFaultMatrixOptions)"/>
/// or <see cref="SimRunner.ReplayFaultMatrixCase(SimFaultMatrixCase, SimScheduleId, Func{SimWorld, SimFaultSchedule, Task}, SimWorldOptions?, bool)"/>
/// discovers a failing <c>(faultCase, scheduleId)</c> cell, carrying the exact fault schedule, optional
/// delta-debugged minimal fault subset, replayable <see cref="ScheduleId"/>, and trailing simulation trace.
/// </summary>
public sealed class SimFaultMatrixFailureException : Exception
{
    public SimFaultMatrixFailureException(
        int caseIndex,
        string caseName,
        SimFaultCategories category,
        SimFaultSchedule faultSchedule,
        SimScheduleId scheduleId,
        int casesExecuted,
        int totalSchedulesExplored,
        DateTimeOffset simTime,
        long stepCount,
        string? traceTail,
        Exception innerException,
        SimFaultSchedule? minimalFaultSchedule = null,
        int shrinkAttempts = 0)
        : base(
            BuildMessage(
                caseIndex,
                caseName,
                category,
                faultSchedule,
                minimalFaultSchedule,
                shrinkAttempts,
                scheduleId,
                casesExecuted,
                totalSchedulesExplored,
                simTime,
                stepCount,
                traceTail,
                innerException),
            innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(caseName);
        ArgumentNullException.ThrowIfNull(faultSchedule);
        ArgumentNullException.ThrowIfNull(scheduleId);

        CaseIndex = caseIndex;
        CaseName = caseName;
        Category = category;
        FaultSchedule = faultSchedule;
        MinimalFaultSchedule = minimalFaultSchedule;
        ShrinkAttempts = shrinkAttempts;
        ScheduleId = scheduleId;
        CasesExecuted = casesExecuted;
        TotalSchedulesExplored = totalSchedulesExplored;
        SimTime = simTime;
        StepCount = stepCount;
        TraceTail = traceTail;
    }

    public int CaseIndex { get; }

    public string CaseName { get; }

    public SimFaultCategories Category { get; }

    public SimFaultSchedule FaultSchedule { get; }

    public SimFaultSchedule? MinimalFaultSchedule { get; }

    public int ShrinkAttempts { get; }

    public SimScheduleId ScheduleId { get; }

    public ulong Seed => ScheduleId.Seed;

    public int CasesExecuted { get; }

    public int TotalSchedulesExplored { get; }

    public DateTimeOffset SimTime { get; }

    public long StepCount { get; }

    public string? TraceTail { get; }

    private static string BuildMessage(
        int caseIndex,
        string caseName,
        SimFaultCategories category,
        SimFaultSchedule faultSchedule,
        SimFaultSchedule? minimalFaultSchedule,
        int shrinkAttempts,
        SimScheduleId scheduleId,
        int casesExecuted,
        int totalSchedulesExplored,
        DateTimeOffset simTime,
        long stepCount,
        string? traceTail,
        Exception inner)
    {
        var sb = new StringBuilder();
        sb.Append("Faultline fault-matrix fuzzing failed on Case #")
          .Append(caseIndex.ToString(CultureInfo.InvariantCulture))
          .Append(" '")
          .Append(caseName)
          .Append("' [")
          .Append(category)
          .Append("] with Schedule=")
          .Append(scheduleId.Format())
          .Append(" (CasesExecuted=")
          .Append(casesExecuted.ToString(CultureInfo.InvariantCulture))
          .Append(", TotalSchedules=")
          .Append(totalSchedulesExplored.ToString(CultureInfo.InvariantCulture))
          .Append(", SimTime=")
          .Append(simTime.ToString("O", CultureInfo.InvariantCulture))
          .Append(", Steps=")
          .Append(stepCount.ToString(CultureInfo.InvariantCulture))
          .AppendLine(").");

        sb.Append("Reproduce with: SimRunner.ReplayFaultMatrixCase(options, \"")
          .Append(caseName)
          .Append("\", \"")
          .Append(scheduleId.Format())
          .AppendLine("\", ...)");
        sb.Append("Or via env: FAULTLINE_FAULT_CASE=\"")
          .Append(caseName)
          .Append("\" FAULTLINE_SCHEDULE=\"")
          .Append(scheduleId.Format())
          .AppendLine("\"");

        var timeline = minimalFaultSchedule ?? faultSchedule;
        if (minimalFaultSchedule is not null)
        {
            sb.Append(string.Create(
                CultureInfo.InvariantCulture,
                $"Minimal Faults ({minimalFaultSchedule.Count}/{faultSchedule.Count} action(s), {shrinkAttempts} shrink attempt(s)):"))
              .AppendLine();
        }
        else
        {
            sb.Append(string.Create(
                CultureInfo.InvariantCulture,
                $"Fault Schedule ({faultSchedule.Count} action(s)):"))
              .AppendLine();
        }

        if (timeline.Count == 0)
        {
            sb.AppendLine("  (none - fails without injected faults)");
        }
        else
        {
            foreach (var action in timeline.Actions)
            {
                sb.AppendLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"  [+{action.At.TotalMilliseconds:0.###}ms] {action.Description}"));
            }
        }

        sb.Append("Failure: ").Append(inner.GetType().Name).Append(": ").AppendLine(inner.Message);

        if (!string.IsNullOrWhiteSpace(traceTail))
        {
            sb.AppendLine("--- Trace Tail ---").AppendLine(traceTail);
        }

        return sb.ToString().TrimEnd();
    }
}
