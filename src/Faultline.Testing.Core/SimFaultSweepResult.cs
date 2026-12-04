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
        ArgumentNullException.ThrowIfNull(verifyCleanup);
        return SweepCancellation(
            scenario,
            (sim, _) => verifyCleanup(sim),
            new SimFaultSweepOptions
            {
                Seed = seed,
                MaxAwaitPoints = maxAwaitPoints,
                BaseOptions = baseOptions,
                AllowScenarioCancellation = true,
                RequireMatchingCancellationToken = false,
            });
    }

    public static SimFaultSweepResult SweepCancellation(
        Func<SimWorld, CancellationToken, Task> scenario,
        Func<SimWorld, SimFaultSweepContext, Task> verifyInvariant,
        SimFaultSweepOptions? options)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(verifyInvariant);

        var effectiveOptions = options ?? new SimFaultSweepOptions();
        if (effectiveOptions.MaxAwaitPoints is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MaxAwaitPoints must be positive when specified.");
        }

        var totalPoints = RunCancellationPass(scenario, verifyInvariant, effectiveOptions, faultPoint: 0, totalPoints: 0, enableTracing: false);
        var limit = effectiveOptions.MaxAwaitPoints.HasValue
            ? Math.Min(totalPoints, effectiveOptions.MaxAwaitPoints.Value)
            : totalPoints;

        for (var n = 1; n <= limit; n++)
        {
            RunCancellationPass(scenario, verifyInvariant, effectiveOptions, faultPoint: n, totalPoints: totalPoints, enableTracing: false);
        }

        return new SimFaultSweepResult(effectiveOptions.Seed, limit, SimFaultKind.Cancellation);
    }

    public static SimFaultSweepResult SweepException(
        Func<SimWorld, Task> scenario,
        Func<Exception> exceptionFactory,
        Func<SimWorld, Task> verifyCleanup,
        ulong seed,
        int? maxAwaitPoints,
        SimWorldOptions? baseOptions)
    {
        ArgumentNullException.ThrowIfNull(verifyCleanup);
        return SweepException(
            scenario,
            exceptionFactory,
            (sim, _) => verifyCleanup(sim),
            new SimFaultSweepOptions
            {
                Seed = seed,
                MaxAwaitPoints = maxAwaitPoints,
                BaseOptions = baseOptions,
            });
    }

    public static SimFaultSweepResult SweepException(
        Func<SimWorld, Task> scenario,
        Func<Exception> exceptionFactory,
        Func<SimWorld, SimFaultSweepContext, Task> verifyInvariant,
        SimFaultSweepOptions? options)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(exceptionFactory);
        ArgumentNullException.ThrowIfNull(verifyInvariant);

        var effectiveOptions = options ?? new SimFaultSweepOptions();
        if (effectiveOptions.MaxAwaitPoints is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MaxAwaitPoints must be positive when specified.");
        }

        var totalPoints = RunExceptionPass(scenario, exceptionFactory, verifyInvariant, effectiveOptions, faultPoint: 0, totalPoints: 0, enableTracing: false);
        var limit = effectiveOptions.MaxAwaitPoints.HasValue
            ? Math.Min(totalPoints, effectiveOptions.MaxAwaitPoints.Value)
            : totalPoints;

        for (var n = 1; n <= limit; n++)
        {
            RunExceptionPass(scenario, exceptionFactory, verifyInvariant, effectiveOptions, faultPoint: n, totalPoints: totalPoints, enableTracing: false);
        }

        return new SimFaultSweepResult(effectiveOptions.Seed, limit, SimFaultKind.Exception);
    }

    private static int RunCancellationPass(
        Func<SimWorld, CancellationToken, Task> scenario,
        Func<SimWorld, SimFaultSweepContext, Task> verifyInvariant,
        SimFaultSweepOptions sweepOptions,
        int faultPoint,
        int totalPoints,
        bool enableTracing)
    {
        var baseOptions = sweepOptions.BaseOptions;
        var options = (baseOptions ?? new SimWorldOptions()) with
        {
            Seed = sweepOptions.Seed,
            EnableTracing = enableTracing || (baseOptions?.EnableTracing ?? false),
            FailOnHostFault = false,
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
                Exception? surfaced = null;
                var scenarioCanceled = false;

                try
                {
                    await scenario(sim, cts.Token);
                }
                catch (OperationCanceledException oce) when (IsExpectedCancellation(oce, faultPoint, cts, sweepOptions))
                {
                    surfaced = oce;
                    scenarioCanceled = true;
                    sim.Trace?.Record(sim.StepCount, sim.CurrentTime, hostName: null, "fault-sweep", "observed expected cancellation");
                }

                sim.Engine.AwaitFaults.Pause();
                var context = new SimFaultSweepContext(
                    faultPoint,
                    totalPoints,
                    SimFaultKind.Cancellation,
                    sim.Engine.AwaitFaults.LastFaultSite,
                    sim.Engine.AwaitFaults.FaultInjected,
                    scenarioCanceled,
                    surfaced,
                    cts.Token);
                await verifyInvariant(sim, context);
                CheckForUnobservedHostFaults(sim, injectedException: null);
            });

            return world.Engine.AwaitFaults.ObservedAwaitPoints;
        }
        catch (Exception) when (!enableTracing)
        {
            // Replay the failing await point with tracing enabled for rich diagnostics.
            RunCancellationPass(scenario, verifyInvariant, sweepOptions, faultPoint, totalPoints, enableTracing: true);
            throw;
        }
        catch (Exception ex)
        {
            throw new SimFaultSweepFailureException(
                sweepOptions.Seed,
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

    private static bool IsExpectedCancellation(
        OperationCanceledException oce,
        int faultPoint,
        CancellationTokenSource sweepCts,
        SimFaultSweepOptions sweepOptions)
    {
        if (faultPoint <= 0 || !sweepCts.IsCancellationRequested || !sweepOptions.AllowScenarioCancellation)
        {
            return false;
        }

        if (oce.CancellationToken == sweepCts.Token)
        {
            return true;
        }

        if (oce.CancellationToken.CanBeCanceled)
        {
            return false;
        }

        return !sweepOptions.RequireMatchingCancellationToken;
    }

    private static int RunExceptionPass(
        Func<SimWorld, Task> scenario,
        Func<Exception> exceptionFactory,
        Func<SimWorld, SimFaultSweepContext, Task> verifyInvariant,
        SimFaultSweepOptions sweepOptions,
        int faultPoint,
        int totalPoints,
        bool enableTracing)
    {
        var baseOptions = sweepOptions.BaseOptions;
        var options = (baseOptions ?? new SimWorldOptions()) with
        {
            Seed = sweepOptions.Seed,
            EnableTracing = enableTracing || (baseOptions?.EnableTracing ?? false),
            FailOnHostFault = false,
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
                Exception? surfaced = null;

                try
                {
                    await scenario(sim);
                }
                catch (Exception ex) when (faultPoint > 0
                    && sim.Engine.AwaitFaults.InjectedException is { } injected
                    && ContainsException(ex, injected))
                {
                    surfaced = ex;
                    sim.Trace?.Record(sim.StepCount, sim.CurrentTime, hostName: null, "fault-sweep", $"observed expected {injected.GetType().Name}");
                }

                sim.Engine.AwaitFaults.Pause();
                var context = new SimFaultSweepContext(
                    faultPoint,
                    totalPoints,
                    SimFaultKind.Exception,
                    sim.Engine.AwaitFaults.LastFaultSite,
                    sim.Engine.AwaitFaults.FaultInjected,
                    ScenarioCanceled: false,
                    surfaced,
                    CancellationToken.None);
                await verifyInvariant(sim, context);
                CheckForUnobservedHostFaults(sim, sim.Engine.AwaitFaults.InjectedException);
            });

            return world.Engine.AwaitFaults.ObservedAwaitPoints;
        }
        catch (Exception) when (!enableTracing)
        {
            RunExceptionPass(scenario, exceptionFactory, verifyInvariant, sweepOptions, faultPoint, totalPoints, enableTracing: true);
            throw;
        }
        catch (Exception ex)
        {
            throw new SimFaultSweepFailureException(
                sweepOptions.Seed,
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
