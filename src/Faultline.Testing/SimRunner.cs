using System.Text;

namespace Faultline.Testing;

/// <summary>
/// Thrown when a simulation fails during <see cref="SimRunner.Explore"/> or <see cref="SimRunner.Replay"/>,
/// including the exact reproduction seed and trailing simulation trace.
/// </summary>
public sealed class SimRunFailureException : Exception
{
    public SimRunFailureException(ulong seed, DateTimeOffset simTime, long steps, string? traceTail, Exception innerException)
        : base(BuildMessage(seed, simTime, steps, traceTail, innerException), innerException)
    {
        Seed = seed;
        SimTime = simTime;
        StepCount = steps;
        TraceTail = traceTail;
    }

    public ulong Seed { get; }

    public DateTimeOffset SimTime { get; }

    public long StepCount { get; }

    public string? TraceTail { get; }

    private static string BuildMessage(ulong seed, DateTimeOffset simTime, long steps, string? traceTail, Exception inner)
    {
        var sb = new StringBuilder();
        sb.Append("Faultline simulation failed on Seed=").Append(seed)
          .Append(" (SimTime=").Append(simTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture))
          .Append(", Steps=").Append(steps).AppendLine(").")
          .Append("Reproduce with: SimRunner.Replay(").Append(seed).AppendLine("UL, ...)")
          .Append("Failure: ").Append(inner.GetType().Name).Append(": ").AppendLine(inner.Message);

        if (!string.IsNullOrWhiteSpace(traceTail))
        {
            sb.AppendLine("--- Trace Tail ---").AppendLine(traceTail);
        }

        return sb.ToString().TrimEnd();
    }
}

/// <summary>
/// Multi-seed exploration, single-seed replay, and determinism assertion helpers for Faultline tests.
/// </summary>
public static class SimRunner
{
    /// <summary>
    /// Runs <paramref name="scenario"/> across <paramref name="seedCount"/> sequential seeds.
    /// On the first failure, automatically replays with tracing enabled and throws <see cref="SimRunFailureException"/>.
    /// </summary>
    public static void Explore(
        int seedCount,
        Func<SimWorld, Task> scenario,
        ulong startSeed = 1,
        SimWorldOptions? baseOptions = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seedCount);
        ArgumentNullException.ThrowIfNull(scenario);

        if (SimWorldOptions.TryGetEnvironmentSeed() is { } overrideSeed)
        {
            Replay(overrideSeed, scenario, baseOptions);
            return;
        }

        for (var i = 0; i < seedCount; i++)
        {
            var seed = startSeed + checked((ulong)i);
            var options = (baseOptions ?? new SimWorldOptions()) with { Seed = seed };
            var world = new SimWorld(options);

            try
            {
                world.Run(scenario);
            }
            catch (Exception)
            {
                // Replay the failing seed with tracing enabled for rich diagnostics.
                Replay(seed, scenario, baseOptions);
                throw;
            }
        }
    }

    /// <summary>
    /// Replays a single deterministic seed with tracing enabled by default.
    /// </summary>
    public static SimWorld Replay(
        ulong seed,
        Func<SimWorld, Task> scenario,
        SimWorldOptions? baseOptions = null)
    {
        ArgumentNullException.ThrowIfNull(scenario);

        var options = (baseOptions ?? new SimWorldOptions()) with
        {
            Seed = seed,
            EnableTracing = true,
        };

        var world = new SimWorld(options);
        try
        {
            world.Run(scenario);
            return world;
        }
        catch (Exception ex)
        {
            throw new SimRunFailureException(
                seed,
                world.CurrentTime,
                world.StepCount,
                world.Trace?.FormatTail(),
                ex);
        }
    }

    /// <summary>
    /// Runs <paramref name="scenario"/> <paramref name="runs"/> times with the same seed and
    /// verifies that every run returns an equal result.
    /// </summary>
    public static T AssertDeterministic<T>(
        ulong seed,
        Func<SimWorld, Task<T>> scenario,
        int runs = 5,
        SimWorldOptions? baseOptions = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(runs, 2);
        ArgumentNullException.ThrowIfNull(scenario);

        var options = (baseOptions ?? new SimWorldOptions()) with { Seed = seed };
        var baseline = new SimWorld(options).Run(scenario);

        for (var i = 1; i < runs; i++)
        {
            var replay = new SimWorld(options).Run(scenario);
            if (!EqualityComparer<T>.Default.Equals(baseline, replay))
            {
                throw new InvalidOperationException(
                    $"Non-determinism detected on Seed={seed} (run {i + 1}): expected '{baseline}', got '{replay}'.");
            }
        }

        return baseline;
    }
}
