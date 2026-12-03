namespace Faultline.Testing;

/// <summary>
/// Summary returned when an await-point cancellation or exception sweep completes with all cleanup invariants satisfied.
/// </summary>
public sealed record SimFaultSweepResult(ulong Seed, int TestedPoints, SimFaultKind FaultKind);

internal static class SimFaultSweepRunner
{
    public static SimFaultSweepResult SweepCancellation(
        Func<SimWorld, CancellationToken, Task> scenario,
        Func<SimWorld, Task> verifyCleanup,
        ulong seed,
        int? maxAwaitPoints,
        SimWorldOptions? baseOptions)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(verifyCleanup);
        if (maxAwaitPoints is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxAwaitPoints), "maxAwaitPoints must be positive when specified.");
        }

        var totalPoints = RunCancellationPass(scenario, verifyCleanup, seed, faultPoint: 0, totalPoints: 0, baseOptions, enableTracing: false);
        var limit = maxAwaitPoints.HasValue ? Math.Min(totalPoints, maxAwaitPoints.Value) : totalPoints;

        for (var n = 1; n <= limit; n++)
        {
            RunCancellationPass(scenario, verifyCleanup, seed, faultPoint: n, totalPoints: totalPoints, baseOptions, enableTracing: false);
        }

        return new SimFaultSweepResult(seed, limit, SimFaultKind.Cancellation);
    }

    public static SimFaultSweepResult SweepException(
        Func<SimWorld, Task> scenario,
        Func<Exception> exceptionFactory,
        Func<SimWorld, Task> verifyCleanup,
        ulong seed,
        int? maxAwaitPoints,
        SimWorldOptions? baseOptions)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(exceptionFactory);
        ArgumentNullException.ThrowIfNull(verifyCleanup);
        if (maxAwaitPoints is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxAwaitPoints), "maxAwaitPoints must be positive when specified.");
        }

        var totalPoints = RunExceptionPass(scenario, exceptionFactory, verifyCleanup, seed, faultPoint: 0, totalPoints: 0, baseOptions, enableTracing: false);
        var limit = maxAwaitPoints.HasValue ? Math.Min(totalPoints, maxAwaitPoints.Value) : totalPoints;

        for (var n = 1; n <= limit; n++)
        {
            RunExceptionPass(scenario, exceptionFactory, verifyCleanup, seed, faultPoint: n, totalPoints: totalPoints, baseOptions, enableTracing: false);
        }

        return new SimFaultSweepResult(seed, limit, SimFaultKind.Exception);
    }

    private static int RunCancellationPass(
        Func<SimWorld, CancellationToken, Task> scenario,
        Func<SimWorld, Task> verifyCleanup,
        ulong seed,
        int faultPoint,
        int totalPoints,
        SimWorldOptions? baseOptions,
        bool enableTracing)
    {
        var options = (baseOptions ?? new SimWorldOptions()) with
        {
            Seed = seed,
            EnableTracing = enableTracing || (baseOptions?.EnableTracing ?? false),
        };

        var world = new SimWorld(options);
        using var cts = new CancellationTokenSource();

        if (faultPoint == 0)
        {
            world.Engine.AwaitFaults.EnableCounting(SimFaultKind.Cancellation);
        }
        else
        {
            world.Engine.AwaitFaults.InjectCancellationAt(faultPoint, cts);
        }

        try
        {
            world.Run(async sim =>
            {
                try
                {
                    await scenario(sim, cts.Token);
                }
                catch (OperationCanceledException) when (faultPoint > 0 && cts.IsCancellationRequested)
                {
                    sim.Trace?.Record(sim.StepCount, sim.CurrentTime, hostName: null, "fault-sweep", "observed expected cancellation");
                }

                sim.Engine.AwaitFaults.Pause();
                await verifyCleanup(sim);
                CheckForUnobservedHostFaults(sim, injectedException: null);
            });

            return world.Engine.AwaitFaults.ObservedAwaitPoints;
        }
        catch (Exception) when (!enableTracing)
        {
            // Replay the failing await point with tracing enabled for rich diagnostics.
            RunCancellationPass(scenario, verifyCleanup, seed, faultPoint, totalPoints, baseOptions, enableTracing: true);
            throw;
        }
        catch (Exception ex)
        {
            throw new SimFaultSweepFailureException(
                seed,
                faultPoint,
                totalPoints,
                SimFaultKind.Cancellation,
                world.Engine.AwaitFaults.LastFaultSite,
                world.CurrentTime,
                world.StepCount,
                world.Trace?.FormatTail(),
                ex);
        }
    }

    private static int RunExceptionPass(
        Func<SimWorld, Task> scenario,
        Func<Exception> exceptionFactory,
        Func<SimWorld, Task> verifyCleanup,
        ulong seed,
        int faultPoint,
        int totalPoints,
        SimWorldOptions? baseOptions,
        bool enableTracing)
    {
        var options = (baseOptions ?? new SimWorldOptions()) with
        {
            Seed = seed,
            EnableTracing = enableTracing || (baseOptions?.EnableTracing ?? false),
        };

        var world = new SimWorld(options);

        if (faultPoint == 0)
        {
            world.Engine.AwaitFaults.EnableCounting(SimFaultKind.Exception);
        }
        else
        {
            world.Engine.AwaitFaults.InjectExceptionAt(faultPoint, exceptionFactory);
        }

        try
        {
            world.Run(async sim =>
            {
                try
                {
                    await scenario(sim);
                }
                catch (Exception ex) when (faultPoint > 0
                    && sim.Engine.AwaitFaults.InjectedException is { } injected
                    && ContainsException(ex, injected))
                {
                    sim.Trace?.Record(sim.StepCount, sim.CurrentTime, hostName: null, "fault-sweep", $"observed expected {injected.GetType().Name}");
                }

                sim.Engine.AwaitFaults.Pause();
                await verifyCleanup(sim);
                CheckForUnobservedHostFaults(sim, sim.Engine.AwaitFaults.InjectedException);
            });

            return world.Engine.AwaitFaults.ObservedAwaitPoints;
        }
        catch (Exception) when (!enableTracing)
        {
            RunExceptionPass(scenario, exceptionFactory, verifyCleanup, seed, faultPoint, totalPoints, baseOptions, enableTracing: true);
            throw;
        }
        catch (Exception ex)
        {
            throw new SimFaultSweepFailureException(
                seed,
                faultPoint,
                totalPoints,
                SimFaultKind.Exception,
                world.Engine.AwaitFaults.LastFaultSite,
                world.CurrentTime,
                world.StepCount,
                world.Trace?.FormatTail(),
                ex);
        }
    }

    private static void CheckForUnobservedHostFaults(SimWorld world, Exception? injectedException)
    {
        foreach (var host in world.Hosts.Values)
        {
            if (!host.HasFaultedTask || host.FaultException is not { } fault)
            {
                continue;
            }

            if (injectedException is not null && ContainsException(fault, injectedException))
            {
                continue;
            }

            var root = fault.GetBaseException();
            throw new InvalidOperationException(
                $"Unobserved task fault on host '{host.Name}': {root.Message}",
                root);
        }
    }

    private static bool ContainsException(Exception actual, Exception target)
    {
        if (ReferenceEquals(actual, target))
        {
            return true;
        }

        if (actual is AggregateException aggregate)
        {
            foreach (var inner in aggregate.InnerExceptions)
            {
                if (ContainsException(inner, target))
                {
                    return true;
                }
            }

            return false;
        }

        return actual.InnerException is not null && ContainsException(actual.InnerException, target);
    }
}
