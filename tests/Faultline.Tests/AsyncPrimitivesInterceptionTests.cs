using System.Diagnostics;
using Faultline.Interception;
using Faultline.TestSubject;

namespace Faultline.Tests;

public sealed class AsyncPrimitivesInterceptionTests
{
    [Fact]
    public void UnmodifiedStopwatchGetElapsedTime_MatchesVirtualTime()
    {
        var sw = Stopwatch.StartNew();
        var world = new SimWorld(seed: 101);

        var (single, pair) = world.Run(_ => UnmodifiedPrimitives.MeasureVirtualStopwatchAsync(TimeSpan.FromMinutes(15)));

        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1));
        Assert.Equal(TimeSpan.FromMinutes(15), single);
        Assert.Equal(TimeSpan.FromMinutes(15), pair);
    }

    [Fact]
    public void UnmodifiedTaskWaitAsync_UsesVirtualClockForTimeout()
    {
        var sw = Stopwatch.StartNew();
        var world = new SimWorld(seed: 102);

        world.Run(async sim =>
        {
            var never = new TaskCompletionSource();
            await Assert.ThrowsAsync<TimeoutException>(() =>
                UnmodifiedPrimitives.WaitTaskWithTimeoutAsync(never.Task, TimeSpan.FromMinutes(10)));
            Assert.Equal(TimeSpan.FromMinutes(10), sim.Elapsed);

            var neverGeneric = new TaskCompletionSource<int>();
            await Assert.ThrowsAsync<TimeoutException>(() =>
                UnmodifiedPrimitives.WaitGenericTaskWithTimeoutAsync(neverGeneric.Task, TimeSpan.FromMinutes(5), CancellationToken.None));
            Assert.Equal(TimeSpan.FromMinutes(15), sim.Elapsed);
        });

        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"Expected instant virtual timeout, took {sw.Elapsed}");
    }

    [Fact]
    public void UnmodifiedSemaphoreSlimWaitAsync_UsesVirtualTimeForTimeoutsAndAcquire()
    {
        var sw = Stopwatch.StartNew();
        var world = new SimWorld(seed: 103);

        world.Run(async sim =>
        {
            using var sem = new SemaphoreSlim(initialCount: 0, maxCount: 1);

            // Times out instantaneously in virtual time.
            var acquired1 = await UnmodifiedPrimitives.WaitSemaphoreWithTimeoutAsync(sem, TimeSpan.FromMinutes(5), CancellationToken.None);
            Assert.False(acquired1);
            Assert.Equal(TimeSpan.FromMinutes(5), sim.Elapsed);

            var acquired2 = await UnmodifiedPrimitives.WaitSemaphoreWithMsTimeoutAsync(sem, millisecondsTimeout: 60_000);
            Assert.False(acquired2);
            Assert.Equal(TimeSpan.FromMinutes(6), sim.Elapsed);

            // Succeeds when released before the virtual timeout expires.
            sim.AddHost("releaser", async host =>
            {
                await host.DelayAsync(TimeSpan.FromSeconds(10));
                sem.Release();
            });

            var acquired3 = await UnmodifiedPrimitives.WaitSemaphoreWithTimeoutAsync(sem, TimeSpan.FromMinutes(5), CancellationToken.None);
            Assert.True(acquired3);
            Assert.Equal(TimeSpan.FromMinutes(6) + TimeSpan.FromSeconds(10), sim.Elapsed);
        });

        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"Expected instant virtual semaphore timeout, took {sw.Elapsed}");
    }

    [Fact]
    public void UnmodifiedConfigureAwaitFalse_PreservesSimSynchronizationContextAcrossTaskAndValueTask()
    {
        var world = new SimWorld(seed: 104);

        var result = world.Run(_ => UnmodifiedPrimitives.RunConfigureAwaitFalseChainAsync());

        Assert.True(result.HasSyncCtxAfterTask);
        Assert.True(result.HasSyncCtxAfterGenericTask);
        Assert.True(result.HasSyncCtxAfterValueTask);
        Assert.True(result.HasSyncCtxAfterGenericValueTask);
        Assert.Equal("v=42", result.Result);
        Assert.Equal(TimeSpan.FromMilliseconds(20), world.Elapsed);
    }

    [Fact]
    public async Task NewTimeAndSchedulerHooks_PassThroughOutsideSimulation()
    {
        var ts = SimTimeHooks.GetTimestamp();
        Assert.True(SimTimeHooks.GetElapsedTime(ts) >= TimeSpan.Zero);
        Assert.Equal(TimeSpan.Zero, SimTimeHooks.GetElapsedTime(ts, ts));

        await SimTimeHooks.WaitAsync(Task.CompletedTask, TimeSpan.FromSeconds(1));
        await SimTimeHooks.WaitAsync(Task.CompletedTask, TimeSpan.FromSeconds(1), CancellationToken.None);
        Assert.Equal(7, await SimTimeHooks.WaitAsync(Task.FromResult(7), TimeSpan.FromSeconds(1)));
        Assert.Equal(8, await SimTimeHooks.WaitAsync(Task.FromResult(8), TimeSpan.FromSeconds(1), CancellationToken.None));

        using var sem = new SemaphoreSlim(1, 1);
        Assert.True(await SimTimeHooks.WaitAsync(sem, TimeSpan.FromSeconds(1)));
        sem.Release();
        Assert.True(await SimTimeHooks.WaitAsync(sem, 1000));
        sem.Release();

        await SimSchedulerHooks.ConfigureAwait(Task.CompletedTask, false);
        await SimSchedulerHooks.ConfigureAwait(Task.CompletedTask, ConfigureAwaitOptions.None);
        Assert.Equal(9, await SimSchedulerHooks.ConfigureAwait(Task.FromResult(9), false));
        Assert.Equal(10, await SimSchedulerHooks.ConfigureAwait(Task.FromResult(10), ConfigureAwaitOptions.None));
        var vt = ValueTask.CompletedTask;
        await SimSchedulerHooks.ConfigureAwait(in vt, false);
        var gvt = ValueTask.FromResult(11);
        Assert.Equal(11, await SimSchedulerHooks.ConfigureAwait(in gvt, false));
    }
}
