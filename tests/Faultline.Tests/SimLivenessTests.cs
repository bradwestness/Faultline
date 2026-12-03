using System.Text;
using Faultline.Interception;
using Faultline.Testing;

namespace Faultline.Tests;

[Collection("EnvVarTests")]
public sealed class SimLivenessTests
{
    [Fact]
    public void AssertProgressAsync_ConditionAlreadyTrue_ReturnsImmediatelyWithoutAdvancingTime()
    {
        var world = new SimWorld(seed: 1);

        world.Run(async sim =>
        {
            await sim.AssertProgressAsync(() => true, TimeSpan.FromSeconds(5), "already true");
            Assert.Equal(TimeSpan.Zero, sim.Elapsed);
        });
    }

    [Fact]
    public void AssertProgressAsync_ConditionBecomesTrueBeforeDeadline_CompletesAtExactTime()
    {
        var world = new SimWorld(seed: 42);
        var ready = false;

        world.Run(async sim =>
        {
            sim.AddHost("worker", async host =>
            {
                await host.DelayAsync(TimeSpan.FromMilliseconds(250));
                ready = true;
            });

            await sim.AssertProgressAsync(() => ready, TimeSpan.FromSeconds(10), "worker becomes ready");
            Assert.Equal(TimeSpan.FromMilliseconds(250), sim.Elapsed);
        });
    }

    [Fact]
    public void AssertProgressAsync_SuccessCancelsInternalDeadline_DoesNotMaskSubsequentDeadlock()
    {
        var world = new SimWorld(seed: 7);
        var flag = false;

        var ex = Assert.Throws<SimDeadlockException>(() =>
        {
            world.Run(async sim =>
            {
                sim.AddHost("worker", async host =>
                {
                    await host.DelayAsync(TimeSpan.FromMilliseconds(50));
                    flag = true;
                });

                await sim.AssertProgressAsync(() => flag, TimeSpan.FromMinutes(30), "flag flips");
                Assert.Equal(TimeSpan.FromMilliseconds(50), sim.Elapsed);

                // Now deadlock intentionally: the cancelled 30-minute internal deadline must not advance time.
                await new TaskCompletionSource().Task;
            });
        });

        Assert.Equal(TimeSpan.FromMilliseconds(50), ex.SimTime - world.Engine.StartTime);
    }

    [Fact]
    public void AssertProgressAsync_StuckWithLiveIdleTimer_ThrowsSimLivenessExceptionWithTrace()
    {
        var world = new SimWorld(new SimWorldOptions
        {
            Seed = 99,
            EnableTracing = true,
        });

        var ex = Assert.Throws<SimLivenessException>(() =>
        {
            world.Run(async sim =>
            {
                // Live heartbeat timer that prevents SimDeadlockException from ever firing.
                sim.AddHost("heartbeat", async host =>
                {
                    while (!host.ShutdownToken.IsCancellationRequested)
                    {
                        await host.DelayAsync(TimeSpan.FromMilliseconds(100));
                    }
                });

                var stuckWaiter = new TaskCompletionSource();
                await sim.AssertProgressAsync(
                    () => stuckWaiter.Task.IsCompleted,
                    TimeSpan.FromSeconds(2),
                    "waiter should complete after resume");
            });
        });

        Assert.Equal(99UL, ex.Seed);
        Assert.Equal(TimeSpan.FromSeconds(2), ex.BoundedDuration);
        Assert.Equal("waiter should complete after resume", ex.Description);
        Assert.True(ex.PendingTimerCount >= 1);
        Assert.Equal(TimeSpan.FromSeconds(2), world.Elapsed);
        Assert.NotNull(ex.TraceTail);
        Assert.Contains("--- Trace Tail ---", ex.Message, StringComparison.Ordinal);
        Assert.Contains("waiter should complete after resume", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AssertProgressAsync_ZeroTimeoutAndFalseCondition_ThrowsImmediately()
    {
        var world = new SimWorld(seed: 12);

        var ex = Assert.Throws<SimLivenessException>(() =>
        {
            world.Run(async sim =>
            {
                await sim.AssertProgressAsync(() => false, TimeSpan.Zero);
            });
        });

        Assert.Equal(TimeSpan.Zero, ex.BoundedDuration);
        Assert.Null(ex.Description);
        Assert.Null(ex.TraceTail);
        Assert.DoesNotContain("--- Trace Tail ---", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AssertProgressAsync_InvalidArguments_ThrowExpectedExceptions()
    {
        var world = new SimWorld(seed: 1);

        world.Run(async sim =>
        {
            await Assert.ThrowsAsync<ArgumentNullException>(() => sim.AssertProgressAsync((Func<bool>)null!, TimeSpan.FromSeconds(1)));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => sim.AssertProgressAsync(() => true, TimeSpan.FromMilliseconds(-1)));
            await Assert.ThrowsAsync<ArgumentNullException>(() => sim.AssertProgressAsync((Task)null!, TimeSpan.FromSeconds(1)));
            await Assert.ThrowsAsync<ArgumentNullException>(() => sim.AssertProgressAsync((Task<int>)null!, TimeSpan.FromSeconds(1)));
            await Assert.ThrowsAsync<ArgumentNullException>(() => sim.AssertProgressBeforeQuiescenceAsync((Func<bool>)null!));
            await Assert.ThrowsAsync<ArgumentNullException>(() => sim.AssertProgressBeforeQuiescenceAsync((Task)null!));
            await Assert.ThrowsAsync<ArgumentNullException>(() => sim.AssertProgressBeforeQuiescenceAsync((Task<int>)null!));
        });
    }

    [Fact]
    public void AssertProgressAsync_TaskOverloads_ReturnResultPropagateFaultAndTimeoutWhenStuck()
    {
        var world = new SimWorld(seed: 5);

        world.Run(async sim =>
        {
            var host = sim.AddHost("worker");

            var valueTask = host.RunTaskAsync(async () =>
            {
                await host.DelayAsync(TimeSpan.FromMilliseconds(25));
                return 42;
            });

            var result = await sim.AssertProgressAsync(valueTask, TimeSpan.FromSeconds(1), "compute answer");
            Assert.Equal(42, result);

            var voidTask = host.RunTaskAsync(async () =>
            {
                await host.DelayAsync(TimeSpan.FromMilliseconds(10));
            });

            await sim.AssertProgressAsync(voidTask, TimeSpan.FromSeconds(1), "void work");

            var faultingTask = host.RunTaskAsync(async () =>
            {
                await host.DelayAsync(TimeSpan.FromMilliseconds(5));
                throw new InvalidOperationException("boom");
            });

            var fault = await Assert.ThrowsAsync<InvalidOperationException>(
                () => sim.AssertProgressAsync(faultingTask, TimeSpan.FromSeconds(1), "faulting work"));
            Assert.Equal("boom", fault.Message);

            var stuckTask = new TaskCompletionSource<int>().Task;
            await Assert.ThrowsAsync<SimLivenessException>(
                () => sim.AssertProgressAsync(stuckTask, TimeSpan.FromMilliseconds(100), "stuck task"));
        });
    }

    [Fact]
    public void AssertProgressBeforeQuiescenceAsync_CatchesLostWakeupImmediatelyWhenOnlyIdleTimersRemain()
    {
        var world = new SimWorld(new SimWorldOptions
        {
            Seed = 77,
            EnableTracing = true,
        });

        var ex = Assert.Throws<SimLivenessException>(() =>
        {
            world.Run(async sim =>
            {
                // Periodic idle timer that would keep the simulation alive forever.
                sim.AddHost("heartbeat", async host =>
                {
                    while (!host.ShutdownToken.IsCancellationRequested)
                    {
                        await host.DelayAsync(TimeSpan.FromSeconds(1));
                    }
                });

                // Lost-wakeup bug: waiter is never signaled.
                var waiter = new TaskCompletionSource();
                await sim.AssertProgressBeforeQuiescenceAsync(
                    () => waiter.Task.IsCompleted,
                    "lane waiter must complete before quiescence");
            });
        });

        // Caught immediately at t=0 without waiting for the 1s heartbeat timer!
        Assert.Equal(TimeSpan.Zero, world.Elapsed);
        Assert.Equal(1, ex.PendingTimerCount);
        Assert.Contains("1 idle timer(s) remaining", ex.Message, StringComparison.Ordinal);
        Assert.NotNull(ex.TraceTail);
    }

    [Fact]
    public void AssertProgressBeforeQuiescenceAsync_CatchesStuckWorkWithZeroTimers()
    {
        var world = new SimWorld(seed: 13);

        var ex = Assert.Throws<SimLivenessException>(() =>
        {
            world.Run(async sim =>
            {
                var waiter = new TaskCompletionSource();
                await sim.AssertProgressBeforeQuiescenceAsync(waiter.Task);
            });
        });

        Assert.Equal(0, ex.PendingTimerCount);
        Assert.Contains("no pending timers", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AssertProgressBeforeQuiescenceAsync_WaitsForInFlightNetworkAndDiskIo()
    {
        var world = new SimWorld(seed: 21);

        world.Run(async sim =>
        {
            // Live idle heartbeat timer.
            sim.AddHost("heartbeat", async host =>
            {
                while (!host.ShutdownToken.IsCancellationRequested)
                {
                    await host.DelayAsync(TimeSpan.FromSeconds(5));
                }
            });

            var server = sim.AddHost("server", async host =>
            {
                using var listener = host.Listen(8080);
                using var stream = await listener.AcceptAsync(host.ShutdownToken);
                var buf = new byte[4];
                var read = await stream.ReadAsync(buf, host.ShutdownToken);
                Assert.Equal(4, read);
                await host.FileSystem.WriteAllBytesAsync("/wal.bin", buf, flush: true, host.ShutdownToken);
                await stream.WriteAsync(Encoding.UTF8.GetBytes("OK"), host.ShutdownToken);
            });

            var client = sim.AddHost("client");
            sim.Network.SetLatency("client", "server", TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(20));
            sim.Network.SetLatency("server", "client", TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(20));

            // Let server bind its listener first.
            await sim.WaitForQuiescenceAsync();
            Assert.True(sim.IsQuiescent);
            Assert.Equal(0, sim.PendingIoCount);
            Assert.Equal(1, sim.PendingTimerCount);

            var rpcTask = client.RunTaskAsync(async () =>
            {
                using var stream = await client.ConnectAsync("server", 8080);
                await stream.WriteAsync(Encoding.UTF8.GetBytes("PING"));
                var reply = new byte[2];
                var n = await stream.ReadAsync(reply);
                return Encoding.UTF8.GetString(reply, 0, n);
            });

            // Must wait for the 20ms request + disk write + 20ms reply, ignoring the 5s heartbeat timer.
            var reply = await sim.AssertProgressBeforeQuiescenceAsync(rpcTask, "RPC completes with disk flush");
            Assert.Equal("OK", reply);
            Assert.True(sim.Elapsed >= TimeSpan.FromMilliseconds(40));
            Assert.True(sim.Elapsed < TimeSpan.FromSeconds(5));
            Assert.True(server.FileSystem.Exists("/wal.bin"));
        });
    }

    [Fact]
    public void AssertProgressBeforeQuiescenceAsync_AlreadyTrue_ReturnsImmediately()
    {
        var world = new SimWorld(seed: 3);

        world.Run(async sim =>
        {
            await sim.AssertProgressBeforeQuiescenceAsync(() => true, "already done");
            await sim.AssertProgressBeforeQuiescenceAsync(Task.CompletedTask, "done task");
            var val = await sim.AssertProgressBeforeQuiescenceAsync(Task.FromResult(9), "done value");
            Assert.Equal(9, val);
        });
    }

    [Fact]
    public void CancelledAndDisposedTimers_DecrementPendingTimerCount()
    {
        var world = new SimWorld(seed: 31);

        world.Run(async sim =>
        {
            using var cts = new CancellationTokenSource();
            var delayTask = sim.DelayAsync(TimeSpan.FromMinutes(1), cts.Token);
            Assert.Equal(1, sim.PendingTimerCount);

            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => delayTask);
            Assert.Equal(0, sim.PendingTimerCount);

            var bclTimer = SimTimerHooks.CreateTimer(_ => { }, null, 10_000, Timeout.Infinite);
            Assert.Equal(1, sim.PendingTimerCount);
            SimTimerHooks.Dispose(bclTimer);
            Assert.Equal(0, sim.PendingTimerCount);

            var tpTimer = sim.Clock.CreateTimer(_ => { }, null, TimeSpan.FromSeconds(10), Timeout.InfiniteTimeSpan);
            Assert.Equal(1, sim.PendingTimerCount);
            tpTimer.Dispose();
            Assert.Equal(0, sim.PendingTimerCount);
        });
    }

    [Fact]
    public void ConditionException_PropagatesOutOfLivenessAssertions()
    {
        var world = new SimWorld(seed: 19);

        world.Run(async sim =>
        {
            var calls = 0;
            sim.AddHost("tick", async host =>
            {
                await host.YieldAsync();
            });

            var ex1 = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                sim.AssertProgressAsync(() => ++calls > 1 ? throw new InvalidOperationException("predicate blew up") : false, TimeSpan.FromSeconds(1)));
            Assert.Equal("predicate blew up", ex1.Message);

            var qCalls = 0;
            var ex2 = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                sim.AssertProgressBeforeQuiescenceAsync(() => ++qCalls > 1 ? throw new InvalidOperationException("quiescence predicate blew up") : false));
            Assert.Equal("quiescence predicate blew up", ex2.Message);
        });
    }

    [Fact]
    public void SimRunnerExplore_ReplaysFailingLivenessAssertionDeterministically()
    {
        static SimRunFailureException RunOnce()
        {
            return Assert.Throws<SimRunFailureException>(() =>
            {
                SimRunner.Explore(seedCount: 5, startSeed: 10, scenario: async sim =>
                {
                    sim.AddHost("heartbeat", async host =>
                    {
                        while (!host.ShutdownToken.IsCancellationRequested)
                        {
                            await host.DelayAsync(TimeSpan.FromMilliseconds(250));
                        }
                    });

                    var done = sim.Seed != 12;
                    await sim.AssertProgressAsync(() => done, TimeSpan.FromSeconds(1), "seed 12 stalls");
                });
            });
        }

        var first = RunOnce();
        var second = RunOnce();

        Assert.Equal(12UL, first.Seed);
        Assert.IsType<SimLivenessException>(first.InnerException);
        Assert.Equal(first.Seed, second.Seed);
        Assert.Equal(first.SimTime, second.SimTime);
        Assert.Equal(first.StepCount, second.StepCount);
        Assert.Equal(first.TraceTail, second.TraceTail);
    }
}
