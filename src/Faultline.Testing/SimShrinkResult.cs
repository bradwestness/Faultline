using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace Faultline.Testing;

/// <summary>
/// Result of shrinking a failing <see cref="SimFaultSchedule"/> via delta debugging (<c>ddmin</c>).
/// </summary>
public sealed class SimShrinkResult
{
    public SimShrinkResult(
        ulong seed,
        ImmutableArray<SimFaultAction> originalActions,
        ImmutableArray<SimFaultAction> minimalActions,
        int attempts,
        Exception failure,
        DateTimeOffset failureSimTime,
        long failureStepCount,
        string minimalTrace)
    {
        Seed = seed;
        OriginalActions = originalActions;
        MinimalActions = minimalActions;
        Attempts = attempts;
        Failure = failure;
        FailureSimTime = failureSimTime;
        FailureStepCount = failureStepCount;
        MinimalTrace = minimalTrace;
    }

    public ulong Seed { get; }

    public ImmutableArray<SimFaultAction> OriginalActions { get; }

    public ImmutableArray<SimFaultAction> MinimalActions { get; }

    public int Attempts { get; }

    public Exception Failure { get; }

    public DateTimeOffset FailureSimTime { get; }

    public long FailureStepCount { get; }

    public string MinimalTrace { get; }

    /// <summary>
    /// Formats a human-readable minimal reproduction timeline including the seed, minimized fault schedule,
    /// failure exception, and trace tail.
    /// </summary>
    public string FormatTimeline()
    {
        var sb = new StringBuilder();
        sb.Append("Minimal Repro Timeline (Seed=")
          .Append(Seed.ToString(CultureInfo.InvariantCulture))
          .Append(", Faults: ")
          .Append(OriginalActions.Length.ToString(CultureInfo.InvariantCulture))
          .Append(" -> ")
          .Append(MinimalActions.Length.ToString(CultureInfo.InvariantCulture))
          .Append(", Attempts=")
          .Append(Attempts.ToString(CultureInfo.InvariantCulture))
          .Append(", SimTime=")
          .Append(FailureSimTime.ToString("O", CultureInfo.InvariantCulture))
          .Append(", Steps=")
          .Append(FailureStepCount.ToString(CultureInfo.InvariantCulture))
          .AppendLine(")");

        sb.AppendLine("--- Minimal Fault Schedule ---");
        if (MinimalActions.IsEmpty)
        {
            sb.AppendLine("(no faults required)");
        }
        else
        {
            for (var i = 0; i < MinimalActions.Length; i++)
            {
                var action = MinimalActions[i];
                sb.Append("  ")
                  .Append((i + 1).ToString(CultureInfo.InvariantCulture))
                  .Append(". @+")
                  .Append(action.At.ToString(@"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture))
                  .Append(' ')
                  .AppendLine(action.Description);
            }
        }

        sb.Append("Failure: ")
          .Append(Failure.GetType().Name)
          .Append(": ")
          .AppendLine(Failure.Message);

        if (!string.IsNullOrWhiteSpace(MinimalTrace))
        {
            sb.AppendLine("--- Trace Tail ---")
              .AppendLine(MinimalTrace);
        }

        return sb.ToString().TrimEnd();
    }
}

/// <summary>
/// Shortest failing seed reproduction discovered by <see cref="SimRunner.FindShortestFailure"/>.
/// </summary>
public sealed class SimMinimalRepro
{
    public SimMinimalRepro(
        ulong seed,
        int testedSeeds,
        int failingSeeds,
        Exception failure,
        DateTimeOffset failureSimTime,
        long failureStepCount,
        string traceTail)
    {
        Seed = seed;
        TestedSeeds = testedSeeds;
        FailingSeeds = failingSeeds;
        Failure = failure;
        FailureSimTime = failureSimTime;
        FailureStepCount = failureStepCount;
        TraceTail = traceTail;
    }

    public ulong Seed { get; }

    public int TestedSeeds { get; }

    public int FailingSeeds { get; }

    public Exception Failure { get; }

    public DateTimeOffset FailureSimTime { get; }

    public long FailureStepCount { get; }

    public string TraceTail { get; }

    /// <summary>
    /// Formats a human-readable minimal reproduction report for the shortest failing seed.
    /// </summary>
    public string FormatTimeline()
    {
        var sb = new StringBuilder();
        sb.Append("Shortest Failure Repro (Seed=")
          .Append(Seed.ToString(CultureInfo.InvariantCulture))
          .Append(", Tested=")
          .Append(TestedSeeds.ToString(CultureInfo.InvariantCulture))
          .Append(", Failing=")
          .Append(FailingSeeds.ToString(CultureInfo.InvariantCulture))
          .Append(", SimTime=")
          .Append(FailureSimTime.ToString("O", CultureInfo.InvariantCulture))
          .Append(", Steps=")
          .Append(FailureStepCount.ToString(CultureInfo.InvariantCulture))
          .AppendLine(")")
          .Append("Reproduce with: SimRunner.Replay(")
          .Append(Seed.ToString(CultureInfo.InvariantCulture))
          .AppendLine("UL, ...)")
          .Append("Failure: ")
          .Append(Failure.GetType().Name)
          .Append(": ")
          .AppendLine(Failure.Message);

        if (!string.IsNullOrWhiteSpace(TraceTail))
        {
            sb.AppendLine("--- Trace Tail ---")
              .AppendLine(TraceTail);
        }

        return sb.ToString().TrimEnd();
    }
}
