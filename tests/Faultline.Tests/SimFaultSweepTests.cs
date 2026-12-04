using System.Text;
using Faultline.Testing;

namespace Faultline.Tests;

public sealed class SimFaultSweepTests
{
    [Fact]
    public void SweepCancellation_CleanTryFinallyCleanup_PassesEveryAwaitPoint()
    {
        var activePermits = 0;
        var activeLeases = 0;

        var result = SimRunner.SweepCancellation(
            scenario: async (sim, ct) =>
            {
                activePermits = 0;
                activeLeases = 0;

                activePermits++;
                try
                {
                    await sim.DelayAsync(TimeSpan.FromMilliseconds(10), ct);

                    activeLeases++;
                    try
                    {
                        await sim.YieldAsync();
                        ct.ThrowIfCancellationRequested();
                        await sim.DelayAsync(TimeSpan.FromMilliseconds(20), ct);
                    }
                    finally
                    {
                        activeLeases--;
                    }
                }
                finally
                {
                    activePermits--;
                }
            },
            verifyCleanup: _ =>
            {
                Assert.Equal(0, activePermits);
                Assert.Equal(0, activeLeases);
            },
            seed: 42);

        Assert.Equal(42UL, result.Seed);
        Assert.Equal(SimFaultKind.Cancellation, result.FaultKind);
        Assert.True(result.TestedPoints >= 3, $"Expected >= 3 await points, got {result.TestedPoints}");
    }

    [Fact]
    public void SweepCancellation_LeakedLeaseOnCancellation_ReportsFirstFailingAwaitAndSite()
    {
        var activeLeases = 0;

        var ex = Assert.Throws<SimFaultSweepFailureException>(() =>
        {
            SimRunner.SweepCancellation(
                scenario: async (sim, ct) =>
                {
                    activeLeases = 0;
                    await sim.DelayAsync(TimeSpan.FromMilliseconds(5), ct);

                    // Bug: acquires lease without try/finally, so cancellation at the next await leaks it!
                    activeLeases++;
                    await sim.DelayAsync(TimeSpan.FromMilliseconds(10), ct);
                    activeLeases--;
                },
                verifyCleanup: _ =>
                {
                    if (activeLeases != 0)
                    {
                        throw new InvalidOperationException($"Leaked {activeLeases} lease(s).");
                    }
                },
                seed: 101);
        });

        Assert.Equal(101UL, ex.Seed);
        Assert.Equal(SimFaultKind.Cancellation, ex.FaultKind);
        Assert.True(ex.FaultPoint >= 1);
        Assert.True(ex.TotalAwaitPoints >= ex.FaultPoint);
        Assert.NotNull(ex.AwaitSite);
        Assert.Contains("host=world", ex.AwaitSite, StringComparison.Ordinal);
        Assert.Contains("site=", ex.AwaitSite, StringComparison.Ordinal);
#if !RUNTIME_ASYNC
        Assert.Contains("SweepCancellation_LeakedLeaseOnCancellation", ex.AwaitSite, StringComparison.Ordinal);
#endif
        Assert.NotNull(ex.TraceTail);
        Assert.Contains("fault-sweep", ex.TraceTail, StringComparison.Ordinal);
        Assert.IsType<InvalidOperationException>(ex.InnerException);
        Assert.Contains("Leaked 1 lease(s)", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SweepCancellation_SupportsAsyncCleanupAndMaxAwaitPoints()
    {
        var completed = false;

        var result = SimRunner.SweepCancellation(
            scenario: async (sim, ct) =>
            {
                completed = false;
                await sim.DelayAsync(TimeSpan.FromMilliseconds(5), ct);
                await sim.DelayAsync(TimeSpan.FromMilliseconds(5), ct);
                await sim.DelayAsync(TimeSpan.FromMilliseconds(5), ct);
                completed = true;
            },
            verifyCleanup: async sim =>
            {
                await sim.WaitForQuiescenceAsync();
                Assert.True(sim.IsQuiescent);
                _ = completed;
            },
            seed: 7,
            maxAwaitPoints: 2);

        Assert.Equal(2, result.TestedPoints);
    }

    [Fact]
    public void SweepException_CleanTryFinallyAcrossNetworkUdpAndDisk_PassesEveryAwaitPoint()
    {
        var openHandles = 0;

        var result = SimRunner.SweepException(
            scenario: async sim =>
            {
                openHandles = 0;
                var server = sim.AddHost("server");
                var client = sim.AddHost("client");

                using var listener = server.Listen(9000);
                using var udpA = server.BindUdp(9001);
                using var udpB = client.BindUdp(9002);

                openHandles++;
                try
                {
                    await sim.YieldAsync();
                    await sim.DelayAsync(TimeSpan.FromMilliseconds(5));

                    var connectTask = client.ConnectAsync("server", 9000);
                    var acceptTask = listener.AcceptAsync();
                    using var clientStream = await connectTask;
                    using var serverStream = await acceptTask;

                    await clientStream.WriteAsync(Encoding.UTF8.GetBytes("HI"));
                    var buf = new byte[2];
                    _ = await serverStream.ReadAsync(buf);

                    await udpB.SendToAsync("server", 9001, Encoding.UTF8.GetBytes("U"));
                    _ = await udpA.ReceiveFromAsync();

                    await server.FileSystem.WriteAllBytesAsync("/log.bin", buf, flush: true);
                }
                finally
                {
                    openHandles--;
                }
            },
            exceptionFactory: () => new IOException("injected fault"),
            verifyCleanup: _ =>
            {
                Assert.Equal(0, openHandles);
            },
            seed: 55);

        Assert.Equal(55UL, result.Seed);
        Assert.Equal(SimFaultKind.Exception, result.FaultKind);
        Assert.True(result.TestedPoints >= 5, $"Expected >= 5 injectable await points, got {result.TestedPoints}");
    }

    [Fact]
    public void SweepException_LeakedPermitOnInjectedException_ReportsFailingAwaitAndSite()
    {
        var permitsHeld = 0;

        var ex = Assert.Throws<SimFaultSweepFailureException>(() =>
        {
            SimRunner.SweepException(
                scenario: async sim =>
                {
                    permitsHeld = 0;
                    await sim.YieldAsync();

                    // Bug: no finally block releasing the permit if DelayAsync throws!
                    permitsHeld++;
                    await sim.DelayAsync(TimeSpan.FromMilliseconds(10));
                    permitsHeld--;
                },
                exceptionFactory: () => new IOException("disk error"),
                verifyCleanup: _ =>
                {
                    if (permitsHeld != 0)
                    {
                        throw new InvalidOperationException($"Leaked {permitsHeld} permit(s).");
                    }
                },
                seed: 88);
        });

        Assert.Equal(88UL, ex.Seed);
        Assert.Equal(SimFaultKind.Exception, ex.FaultKind);
        Assert.Equal(2, ex.FaultPoint);
        Assert.Equal(2, ex.TotalAwaitPoints);
        Assert.NotNull(ex.AwaitSite);
        Assert.Contains("SimEngine.DelayAsync", ex.AwaitSite, StringComparison.Ordinal);
        Assert.NotNull(ex.TraceTail);
        Assert.IsType<InvalidOperationException>(ex.InnerException);
    }

    [Fact]
    public void SweepException_UnexpectedCleanupException_FailsSweep()
    {
        var ex = Assert.Throws<SimFaultSweepFailureException>(() =>
        {
            SimRunner.SweepException(
                scenario: async sim =>
                {
                    try
                    {
                        await sim.DelayAsync(TimeSpan.FromMilliseconds(5));
                    }
                    catch (IOException)
                    {
                        // Simulate a bug in error-recovery/cleanup throwing an unrelated exception.
                        throw new InvalidOperationException("cleanup crashed");
                    }
                },
                exceptionFactory: () => new IOException("injected"),
                verifyCleanup: _ => { },
                seed: 3);
        });

        Assert.Equal(1, ex.FaultPoint);
        Assert.IsType<InvalidOperationException>(ex.InnerException);
        Assert.Contains("cleanup crashed", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SweepCancellation_UnobservedHostTaskFault_FailsSweep()
    {
        var ex = Assert.Throws<SimFaultSweepFailureException>(() =>
        {
            SimRunner.SweepCancellation(
                scenario: async (sim, ct) =>
                {
                    sim.AddHost("buggy-bg", async host =>
                    {
                        await host.YieldAsync();
                        throw new InvalidOperationException("unobserved host crash");
                    });

                    await sim.DelayAsync(TimeSpan.FromMilliseconds(10), ct);
                },
                verifyCleanup: async sim => await sim.WaitForQuiescenceAsync(),
                seed: 9);
        });

        Assert.IsType<InvalidOperationException>(ex.InnerException);
        Assert.Contains("Unobserved task fault on host 'buggy-bg'", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SweepFailure_IsDeterministicAcrossRepeatedRuns()
    {
        static SimFaultSweepFailureException RunOnce()
        {
            var leaked = false;
            return Assert.Throws<SimFaultSweepFailureException>(() =>
            {
                SimRunner.SweepException(
                    scenario: async sim =>
                    {
                        leaked = false;
                        await sim.YieldAsync();
                        leaked = true;
                        await sim.DelayAsync(TimeSpan.FromMilliseconds(10));
                        leaked = false;
                    },
                    exceptionFactory: () => new IOException("transient"),
                    verifyCleanup: _ =>
                    {
                        if (leaked)
                        {
                            throw new InvalidOperationException("resource leaked");
                        }
                    },
                    seed: 1234);
            });
        }

        var first = RunOnce();
        var second = RunOnce();

        Assert.Equal(first.Seed, second.Seed);
        Assert.Equal(first.FaultPoint, second.FaultPoint);
        Assert.Equal(first.TotalAwaitPoints, second.TotalAwaitPoints);
        Assert.Equal(first.AwaitSite, second.AwaitSite);
        Assert.Equal(first.SimTime, second.SimTime);
        Assert.Equal(first.StepCount, second.StepCount);
        Assert.Equal(first.TraceTail, second.TraceTail);
    }

    [Fact]
    public void SweepValidation_InvalidArguments_ThrowExpectedExceptions()
    {
        Assert.Throws<ArgumentNullException>(() =>
            SimRunner.SweepCancellation(null!, _ => { }));
        Assert.Throws<ArgumentNullException>(() =>
            SimRunner.SweepCancellation((_, _) => Task.CompletedTask, (Action<SimWorld>)null!));
        Assert.Throws<ArgumentNullException>(() =>
            SimRunner.SweepCancellation((_, _) => Task.CompletedTask, (Func<SimWorld, Task>)null!));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SimRunner.SweepCancellation((_, _) => Task.CompletedTask, _ => { }, maxAwaitPoints: 0));

        Assert.Throws<ArgumentNullException>(() =>
            SimRunner.SweepException(null!, () => new IOException(), _ => { }));
        Assert.Throws<ArgumentNullException>(() =>
            SimRunner.SweepException(_ => Task.CompletedTask, null!, _ => { }));
        Assert.Throws<ArgumentNullException>(() =>
            SimRunner.SweepException(_ => Task.CompletedTask, () => new IOException(), (Action<SimWorld>)null!));
        Assert.Throws<ArgumentNullException>(() =>
            SimRunner.SweepException(_ => Task.CompletedTask, () => new IOException(), (Func<SimWorld, Task>)null!));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SimRunner.SweepException(_ => Task.CompletedTask, () => new IOException(), _ => { }, maxAwaitPoints: 0));

        var world = new SimWorld(1);
        using var cts = new CancellationTokenSource();
        Assert.Throws<ArgumentOutOfRangeException>(() => world.Engine.AwaitFaults.InjectCancellationAt(0, cts));
        Assert.Throws<ArgumentNullException>(() => world.Engine.AwaitFaults.InjectCancellationAt(1, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => world.Engine.AwaitFaults.InjectExceptionAt(0, () => new IOException()));
        Assert.Throws<ArgumentNullException>(() => world.Engine.AwaitFaults.InjectExceptionAt(1, null!));

        Assert.Throws<ArgumentNullException>(() =>
            SimRunner.SweepCancellation((_, _) => Task.CompletedTask, (Action<SimWorld, SimFaultSweepContext>)null!));
        Assert.Throws<ArgumentNullException>(() =>
            SimRunner.SweepCancellation((_, _) => Task.CompletedTask, (Func<SimWorld, SimFaultSweepContext, Task>)null!));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SimRunner.SweepCancellation(
                (_, _) => Task.CompletedTask,
                (_, _) => { },
                new SimFaultSweepOptions { MaxAwaitPoints = 0 }));

        Assert.Throws<ArgumentNullException>(() =>
            SimRunner.SweepException(_ => Task.CompletedTask, () => new IOException(), (Action<SimWorld, SimFaultSweepContext>)null!));
        Assert.Throws<ArgumentNullException>(() =>
            SimRunner.SweepException(_ => Task.CompletedTask, () => new IOException(), (Func<SimWorld, SimFaultSweepContext, Task>)null!));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SimRunner.SweepException(
                _ => Task.CompletedTask,
                () => new IOException(),
                (_, _) => { },
                new SimFaultSweepOptions { MaxAwaitPoints = 0 }));
    }

    [Fact]
    public void SweepCancellation_SingleFlightBugCancelsForeignSharedToken_CaughtEvenOnLegacyOverload()
    {
        // Reproduces single-flight mutation A: cancelling caller 1 also cancels the shared flight's
        // own CancellationTokenSource, so the survivor task throws OperationCanceledException with
        // the foreign shared token from a finally block.
        var ex = Assert.Throws<SimFaultSweepFailureException>(() =>
        {
            SimRunner.SweepCancellation(
                scenario: async (sim, callerCt) =>
                {
                    await RunSingleFlightScenarioAsync(sim, SingleFlightMode.BuggyCancelSharedToken, callerCt);
                },
                verifyCleanup: _ => { },
                seed: 1);
        });

        Assert.Equal(SimFaultKind.Cancellation, ex.FaultKind);
        Assert.True(ex.FaultPoint >= 1);
        Assert.IsAssignableFrom<OperationCanceledException>(ex.InnerException);
    }

    [Fact]
    public void SweepCancellation_SingleFlightBugLeaksCallerToken_CaughtWithAllowScenarioCancellationFalse()
    {
        // Reproduces single-flight mutation B: the shared flight mistakenly captures caller 1's
        // CancellationToken directly, so the survivor throws OCE carrying callerCt itself.
        // Setting AllowScenarioCancellation = false requires the scenario to absorb caller 1's
        // cancellation locally and verify survivor completion.
        var ex = Assert.Throws<SimFaultSweepFailureException>(() =>
        {
            SimRunner.SweepCancellation(
                scenario: async (sim, callerCt) =>
                {
                    await RunSingleFlightScenarioAsync(sim, SingleFlightMode.BuggyLeakCallerToken, callerCt);
                },
                verifyInvariant: (_, _) => { },
                options: new SimFaultSweepOptions
                {
                    Seed = 1,
                    AllowScenarioCancellation = false,
                });
        });

        Assert.Equal(SimFaultKind.Cancellation, ex.FaultKind);
        Assert.True(ex.FaultPoint >= 1);
        Assert.IsAssignableFrom<OperationCanceledException>(ex.InnerException);
    }

    [Fact]
    public void SweepCancellation_SingleFlightBugLeaksCallerToken_CanAlsoBeRejectedViaContextMetadata()
    {
        var ex = Assert.Throws<SimFaultSweepFailureException>(() =>
        {
            SimRunner.SweepCancellation(
                scenario: async (sim, callerCt) =>
                {
                    await RunSingleFlightScenarioAsync(sim, SingleFlightMode.BuggyLeakCallerToken, callerCt);
                },
                verifyInvariant: (_, ctx) =>
                {
                    if (ctx.ScenarioCanceled)
                    {
                        throw new InvalidOperationException(
                            $"Scenario unexpectedly escaped with {ctx.SurfacedException?.GetType().Name} at await #{ctx.FaultPoint}.");
                    }
                },
                options: new SimFaultSweepOptions
                {
                    Seed = 1,
                    AllowScenarioCancellation = true,
                });
        });

        Assert.IsType<InvalidOperationException>(ex.InnerException);
        Assert.Contains("Scenario unexpectedly escaped", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SweepCancellation_CleanSingleFlight_PassesEveryAwaitPointWithStrictOptionsAndReplay()
    {
        static (int TestedPoints, int CanceledCount, int TotalFetches) RunCleanSweep()
        {
            var observedFetches = 0;
            var totalFetches = 0;
            var canceledPoints = 0;
            var survivorCompleted = false;

            var result = SimRunner.SweepCancellation(
                scenario: async (sim, callerCt) =>
                {
                    observedFetches = 0;
                    survivorCompleted = false;

                    var outcome = await RunSingleFlightScenarioAsync(sim, SingleFlightMode.Correct, callerCt);
                    observedFetches = outcome.FetchCount;
                    survivorCompleted = outcome.SurvivorCompleted;
                },
                verifyInvariant: (_, ctx) =>
                {
                    Assert.Equal(SimFaultKind.Cancellation, ctx.FaultKind);
                    Assert.False(ctx.ScenarioCanceled);
                    Assert.Null(ctx.SurfacedException);
                    Assert.True(survivorCompleted, $"Survivor must complete at await #{ctx.FaultPoint}.");
                    Assert.Equal(1, observedFetches);
                    totalFetches += observedFetches;
                    if (ctx.FaultInjected)
                    {
                        Assert.True(ctx.SweepCancellationToken.IsCancellationRequested);
                        canceledPoints++;
                    }
                },
                options: new SimFaultSweepOptions
                {
                    Seed = 17,
                    AllowScenarioCancellation = false,
                    RequireMatchingCancellationToken = true,
                });

            return (result.TestedPoints, canceledPoints, totalFetches);
        }

        var first = RunCleanSweep();
        var second = RunCleanSweep();

        Assert.True(first.TestedPoints >= 2, $"Expected >= 2 await points, got {first.TestedPoints}");
        Assert.True(first.CanceledCount >= 1);
        Assert.Equal(first, second);
    }

    [Fact]
    public void SweepCancellation_RequireMatchingCancellationToken_DistinguishesTokenlessOce()
    {
        // Token-less OperationCanceledException is rejected when RequireMatchingCancellationToken = true.
        var ex = Assert.Throws<SimFaultSweepFailureException>(() =>
        {
            SimRunner.SweepCancellation(
                scenario: async (sim, ct) =>
                {
                    try
                    {
                        await sim.DelayAsync(TimeSpan.FromMilliseconds(5), ct);
                        await sim.DelayAsync(TimeSpan.FromMilliseconds(10), ct);
                    }
                    catch (OperationCanceledException)
                    {
                        throw new OperationCanceledException("tokenless rethrow");
                    }
                },
                verifyInvariant: (_, _) => { },
                options: new SimFaultSweepOptions
                {
                    Seed = 5,
                    AllowScenarioCancellation = true,
                    RequireMatchingCancellationToken = true,
                });
        });

        Assert.IsType<OperationCanceledException>(ex.InnerException);

        // Opting out of strict token matching accepts token-less OCE while still reporting it in context.
        var sawTokenless = false;
        var result = SimRunner.SweepCancellation(
            scenario: async (sim, ct) =>
            {
                try
                {
                    await sim.DelayAsync(TimeSpan.FromMilliseconds(5), ct);
                    await sim.DelayAsync(TimeSpan.FromMilliseconds(10), ct);
                }
                catch (OperationCanceledException)
                {
                    throw new OperationCanceledException("tokenless rethrow");
                }
            },
            verifyInvariant: async (sim, ctx) =>
            {
                await sim.WaitForQuiescenceAsync();
                if (ctx.ScenarioCanceled)
                {
                    sawTokenless = true;
                    Assert.NotNull(ctx.SurfacedException);
                }
            },
            options: new SimFaultSweepOptions
            {
                Seed = 5,
                AllowScenarioCancellation = true,
                RequireMatchingCancellationToken = false,
            });

        Assert.True(result.TestedPoints >= 1);
        Assert.True(sawTokenless);
    }

    [Fact]
    public void SweepException_ContextOverloads_ReportFaultMetadata()
    {
        var injectedPoints = 0;

        var syncResult = SimRunner.SweepException(
            scenario: async sim =>
            {
                await sim.YieldAsync();
                await sim.DelayAsync(TimeSpan.FromMilliseconds(5));
            },
            exceptionFactory: () => new IOException("disk glitch"),
            verifyInvariant: (_, ctx) =>
            {
                Assert.Equal(SimFaultKind.Exception, ctx.FaultKind);
                Assert.False(ctx.ScenarioCanceled);
                if (ctx.FaultPoint > 0 && ctx.FaultInjected)
                {
                    injectedPoints++;
                    Assert.IsType<IOException>(ctx.SurfacedException);
                    Assert.NotNull(ctx.AwaitSite);
                }
            },
            options: new SimFaultSweepOptions { Seed = 19 });

        Assert.True(syncResult.TestedPoints >= 2);
        Assert.Equal(syncResult.TestedPoints, injectedPoints);

        var asyncResult = SimRunner.SweepException(
            scenario: async sim =>
            {
                await sim.DelayAsync(TimeSpan.FromMilliseconds(5));
            },
            exceptionFactory: () => new IOException("transient"),
            verifyInvariant: async (sim, ctx) =>
            {
                await sim.WaitForQuiescenceAsync();
                Assert.Equal(SimFaultKind.Exception, ctx.FaultKind);
            },
            options: new SimFaultSweepOptions { Seed = 19, MaxAwaitPoints = 1 });

        Assert.Equal(1, asyncResult.TestedPoints);
    }

    private enum SingleFlightMode
    {
        Correct,
        BuggyCancelSharedToken,
        BuggyLeakCallerToken,
    }

    private static async Task<(int FetchCount, bool SurvivorCompleted)> RunSingleFlightScenarioAsync(
        SimWorld sim,
        SingleFlightMode mode,
        CancellationToken callerCt)
    {
        var fetchCount = 0;
        using var sharedCts = new CancellationTokenSource();
        var sharedToken = mode == SingleFlightMode.BuggyLeakCallerToken ? callerCt : sharedCts.Token;

        async Task<string> SharedFetchAsync()
        {
            fetchCount++;
            // Two awaits so cancellation injected after the first await catches the shared flight mid-flight.
            await sim.DelayAsync(TimeSpan.FromMilliseconds(5), sharedToken);
            await sim.DelayAsync(TimeSpan.FromMilliseconds(15), sharedToken);
            return "value";
        }

        Task<string>? inFlight = null;

        async Task<string> GetOrJoinAsync(CancellationToken ct)
        {
            inFlight ??= SharedFetchAsync();
            try
            {
                return await inFlight.WaitAsync(ct);
            }
            catch (OperationCanceledException) when (mode == SingleFlightMode.BuggyCancelSharedToken)
            {
                // Bug mutation: cancelling one waiter also cancels the shared flight!
                sharedCts.Cancel();
                throw;
            }
        }

        var caller1Task = GetOrJoinAsync(callerCt);
        var survivorTask = GetOrJoinAsync(CancellationToken.None);

        var survivorCompleted = false;
        try
        {
            try
            {
                _ = await caller1Task;
            }
            catch (OperationCanceledException) when (callerCt.IsCancellationRequested)
            {
                // Caller 1 is allowed to cancel cleanly.
            }
        }
        finally
        {
            var value = await survivorTask;
            survivorCompleted = value == "value";
        }

        return (fetchCount, survivorCompleted);
    }
}
