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
#if !NET11_0_OR_GREATER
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
    }
}
