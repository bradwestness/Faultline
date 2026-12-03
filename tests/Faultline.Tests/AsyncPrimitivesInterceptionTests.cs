using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using Faultline.Interception;
using Faultline.Testing;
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
    public void UnmodifiedTaskWaitAsyncWithCachedSystemTimeProvider_UsesVirtualClock()
    {
        var cachedSystemTime = TimeProvider.System;
        var sw = Stopwatch.StartNew();
        var world = new SimWorld(seed: 105);

        world.Run(async sim =>
        {
            var never = new TaskCompletionSource();
            await Assert.ThrowsAsync<TimeoutException>(() =>
                UnmodifiedPrimitives.WaitTaskWithTimeProviderAsync(never.Task, TimeSpan.FromMinutes(8), cachedSystemTime));
            Assert.Equal(TimeSpan.FromMinutes(8), sim.Elapsed);

            using var cts = new CancellationTokenSource();
            await Assert.ThrowsAsync<TimeoutException>(() =>
                UnmodifiedPrimitives.WaitTaskWithTimeProviderAndTokenAsync(never.Task, TimeSpan.FromMinutes(2), cachedSystemTime, cts.Token));
            Assert.Equal(TimeSpan.FromMinutes(10), sim.Elapsed);

            var neverGeneric = new TaskCompletionSource<int>();
            await Assert.ThrowsAsync<TimeoutException>(() =>
                UnmodifiedPrimitives.WaitGenericTaskWithTimeProviderAsync(neverGeneric.Task, TimeSpan.FromMinutes(4), cachedSystemTime));
            Assert.Equal(TimeSpan.FromMinutes(14), sim.Elapsed);

            await Assert.ThrowsAsync<TimeoutException>(() =>
                UnmodifiedPrimitives.WaitGenericTaskWithTimeProviderAndTokenAsync(neverGeneric.Task, TimeSpan.FromMinutes(1), cachedSystemTime, cts.Token));
            Assert.Equal(TimeSpan.FromMinutes(15), sim.Elapsed);

            // Explicit SimClock continues to work directly without substitution.
            var completed = await UnmodifiedPrimitives.WaitGenericTaskWithTimeProviderAsync(
                Task.FromResult(99),
                TimeSpan.FromSeconds(30),
                sim.Clock);
            Assert.Equal(99, completed);
        });

        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"Expected instant virtual timeout, took {sw.Elapsed}");
    }

    [Fact]
    public void UnmodifiedCancelAsync_RunsDeterministicallyOnSimulationThread()
    {
        var simThreadId = Environment.CurrentManagedThreadId;
        var world = new SimWorld(seed: 106);

        world.Run(async sim =>
        {
            using var cts = new CancellationTokenSource();
            var callbackThreadId = -1;
            using var reg = cts.Token.Register(() => callbackThreadId = Environment.CurrentManagedThreadId);
            var waiterDone = new TaskCompletionSource();

            sim.AddHost("waiter", async host =>
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.DelayAsync(TimeSpan.FromHours(1), cts.Token));
                waiterDone.TrySetResult();
            });

            await sim.DelayAsync(TimeSpan.FromSeconds(5));

            var cancelTask = UnmodifiedPrimitives.CancelCtsAsync(cts);
            Assert.True(cts.IsCancellationRequested);
            await cancelTask;

            Assert.Equal(simThreadId, callbackThreadId);
            await waiterDone.Task;
            Assert.Equal(TimeSpan.FromSeconds(5), sim.Elapsed);

            // Callback exceptions surface as a faulted Task matching BCL CancelAsync.
            using var throwingCts = new CancellationTokenSource();
            using var throwingReg = throwingCts.Token.Register(() => throw new InvalidOperationException("boom"));
            await Assert.ThrowsAsync<AggregateException>(() => UnmodifiedPrimitives.CancelCtsAsync(throwingCts));

            // Disposed CTS returns a faulted Task with ObjectDisposedException matching BCL CancelAsync.
            var disposedCts = new CancellationTokenSource();
            disposedCts.Dispose();
            await Assert.ThrowsAsync<ObjectDisposedException>(() => UnmodifiedPrimitives.CancelCtsAsync(disposedCts));
        });
    }

    [Fact]
    public void UnmodifiedSemaphoreSlimTokenOnlyAndParameterlessWaitAsync_StayOnSimulationThreadWithoutDeadlock()
    {
        var simThreadId = Environment.CurrentManagedThreadId;
        var world = new SimWorld(seed: 107);

        var trace = world.Run(async sim =>
        {
            using var sem = new SemaphoreSlim(initialCount: 0, maxCount: 2);
            var events = new List<string>();
            var observedThreads = new List<int>();

            using var cts = new CancellationTokenSource();
            var w1Done = new TaskCompletionSource();
            var w2Done = new TaskCompletionSource();
            var w3Done = new TaskCompletionSource();

            // Two contended waiters with NO timers at all: must stay single-threaded and not deadlock.
            sim.AddHost("w1", async _ =>
            {
                await UnmodifiedPrimitives.WaitSemaphoreWithTokenAsync(sem, cts.Token);
                observedThreads.Add(Environment.CurrentManagedThreadId);
                events.Add("w1-acquired");
                w1Done.TrySetResult();
            });

            sim.AddHost("w2", async _ =>
            {
                await UnmodifiedPrimitives.WaitSemaphoreAsync(sem);
                observedThreads.Add(Environment.CurrentManagedThreadId);
                events.Add("w2-acquired");
                w2Done.TrySetResult();
            });

            // Third waiter that will be cancelled via CancelAsync while queued.
            using var cancelMe = new CancellationTokenSource();
            sim.AddHost("w3", async _ =>
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    UnmodifiedPrimitives.WaitSemaphoreWithTokenAsync(sem, cancelMe.Token));
                observedThreads.Add(Environment.CurrentManagedThreadId);
                events.Add("w3-cancelled");
                w3Done.TrySetResult();
            });

            await sim.YieldAsync();
            await sim.YieldAsync();

            // Cancel w3 while queued; must not consume a semaphore slot.
            await UnmodifiedPrimitives.CancelCtsAsync(cancelMe);
            await w3Done.Task;

            // Release both remaining waiters via rewritten Release(int).
            var prev = UnmodifiedPrimitives.ReleaseSemaphoreCount(sem, 2);
            Assert.Equal(0, prev);

            await Task.WhenAll(w1Done.Task, w2Done.Task);
            Assert.Equal(0, sem.CurrentCount);

            // Rewritten single-slot Release() and unrewritten Release() both wake token-only waiters.
            var w4Done = new TaskCompletionSource();
            sim.AddHost("w4", async _ =>
            {
                await UnmodifiedPrimitives.WaitSemaphoreWithTokenAsync(sem, CancellationToken.None);
                observedThreads.Add(Environment.CurrentManagedThreadId);
                events.Add("w4-acquired");
                w4Done.TrySetResult();
            });

            await sim.YieldAsync();
            Assert.Equal(0, UnmodifiedPrimitives.ReleaseSemaphore(sem));
            await w4Done.Task;

            var w5Done = new TaskCompletionSource();
            sim.AddHost("w5", async _ =>
            {
                await UnmodifiedPrimitives.WaitSemaphoreWithTokenAsync(sem, CancellationToken.None);
                observedThreads.Add(Environment.CurrentManagedThreadId);
                events.Add("w5-unrewritten-release");
                w5Done.TrySetResult();
            });

            await sim.YieldAsync();
            sem.Release(); // Intentionally unrewritten (in Faultline.Tests)
            await w5Done.Task;

            Assert.All(observedThreads, tid => Assert.Equal(simThreadId, tid));
            return events;
        });

        Assert.Contains("w1-acquired", trace);
        Assert.Contains("w2-acquired", trace);
        Assert.Contains("w3-cancelled", trace);
        Assert.Contains("w4-acquired", trace);
        Assert.Contains("w5-unrewritten-release", trace);
    }

    [Fact]
    public void SemaphoreSlimVirtualWait_HandlesZeroInfiniteInvalidAndCancelledEdgeCases()
    {
        var world = new SimWorld(seed: 108);

        world.Run(async sim =>
        {
            using var sem = new SemaphoreSlim(initialCount: 0, maxCount: 1);

            // Zero timeouts return false immediately when count is 0, true when available.
            Assert.False(await UnmodifiedPrimitives.WaitSemaphoreWithMsTimeoutAsync(sem, 0));
            Assert.False(await UnmodifiedPrimitives.WaitSemaphoreWithTimeoutAsync(sem, TimeSpan.Zero, CancellationToken.None));

            Assert.Equal(0, UnmodifiedPrimitives.ReleaseSemaphore(sem));
            Assert.True(await UnmodifiedPrimitives.WaitSemaphoreWithTimeoutAsync(sem, TimeSpan.Zero, CancellationToken.None));
            Assert.Equal(0, sem.CurrentCount);

            // Invalid negative timeouts throw ArgumentOutOfRangeException.
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => UnmodifiedPrimitives.WaitSemaphoreWithMsTimeoutAsync(sem, -2));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => UnmodifiedPrimitives.WaitSemaphoreWithTimeoutAsync(sem, TimeSpan.FromMilliseconds(-2), CancellationToken.None));

            // Pre-cancelled token returns a canceled task without consuming slots.
            using var preCancelled = new CancellationTokenSource();
            await UnmodifiedPrimitives.CancelCtsAsync(preCancelled);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                UnmodifiedPrimitives.WaitSemaphoreWithTokenAsync(sem, preCancelled.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                UnmodifiedPrimitives.WaitSemaphoreWithTimeoutAsync(sem, TimeSpan.Zero, preCancelled.Token));

            // Timeout.Infinite / Timeout.InfiniteTimeSpan wait deterministically until released.
            sim.AddHost("releaser", async host =>
            {
                await host.DelayAsync(TimeSpan.FromSeconds(3));
                UnmodifiedPrimitives.ReleaseSemaphore(sem);
                await host.DelayAsync(TimeSpan.FromSeconds(2));
                UnmodifiedPrimitives.ReleaseSemaphore(sem);
            });

            Assert.True(await UnmodifiedPrimitives.WaitSemaphoreWithMsTimeoutAsync(sem, Timeout.Infinite));
            Assert.Equal(TimeSpan.FromSeconds(3), sim.Elapsed);

            Assert.True(await UnmodifiedPrimitives.WaitSemaphoreWithTimeoutAsync(sem, Timeout.InfiniteTimeSpan, CancellationToken.None));
            Assert.Equal(TimeSpan.FromSeconds(5), sim.Elapsed);

            // Disposing a semaphore with a queued waiter does not crash simulation stepping.
            var disposableSem = new SemaphoreSlim(0, 1);
            _ = UnmodifiedPrimitives.WaitSemaphoreAsync(disposableSem);
            disposableSem.Dispose();
            await sim.YieldAsync();
        });
    }

    [Fact]
    public void SemaphoreSlimVirtualWait_DetectsDeadlockDeterministically()
    {
        var world = new SimWorld(seed: 109);

        Assert.Throws<SimDeadlockException>(() =>
            world.Run(async _ =>
            {
                using var sem = new SemaphoreSlim(0, 1);
                await UnmodifiedPrimitives.WaitSemaphoreWithTokenAsync(sem, CancellationToken.None);
            }));
    }

    [Fact]
    public void UnmodifiedTaskDelayInfinite_ParksUntilCancelledWithoutTimer()
    {
        var world = new SimWorld(seed: 110);

        world.Run(async sim =>
        {
            using var cts1 = new CancellationTokenSource();
            using var cts2 = new CancellationTokenSource();
            var parked1Done = new TaskCompletionSource();
            var parked2Done = new TaskCompletionSource();

            sim.AddHost("lane1", async _ =>
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    UnmodifiedPrimitives.DelayInfiniteTimeSpanAsync(cts1.Token));
                parked1Done.TrySetResult();
            });

            sim.AddHost("lane2", async _ =>
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    UnmodifiedPrimitives.DelayInfiniteMsAsync(cts2.Token));
                parked2Done.TrySetResult();
            });

            await sim.YieldAsync();
            Assert.Equal(0, sim.PendingTimerCount);

            await sim.DelayAsync(TimeSpan.FromMinutes(30));
            Assert.False(parked1Done.Task.IsCompleted);
            Assert.False(parked2Done.Task.IsCompleted);

            await UnmodifiedPrimitives.CancelCtsAsync(cts1);
            await parked1Done.Task;
            Assert.False(parked2Done.Task.IsCompleted);

            await UnmodifiedPrimitives.CancelCtsAsync(cts2);
            await parked2Done.Task;
            Assert.Equal(TimeSpan.FromMinutes(30), sim.Elapsed);

            // CancelAfter(Timeout.InfiniteTimeSpan) cancels a previously scheduled CancelAfter timer.
            using var infiniteCts = UnmodifiedPrimitives.CreateInfiniteCts();
            UnmodifiedPrimitives.ResetCtsCancelAfter(infiniteCts, TimeSpan.FromMinutes(1));
            UnmodifiedPrimitives.ResetCtsCancelAfter(infiniteCts, Timeout.InfiniteTimeSpan);
            await sim.DelayAsync(TimeSpan.FromMinutes(10));
            Assert.False(infiniteCts.IsCancellationRequested);
        });
    }

    [Fact]
    public void UnmodifiedTokenOnlyTaskWaitAsync_AndBatchJoin_StayOnSimulationThread()
    {
        var simThreadId = Environment.CurrentManagedThreadId;

        SimRunner.Explore(seedCount: 20, async sim =>
        {
            using var cts = new CancellationTokenSource();
            var sharedGate = new TaskCompletionSource<int>();
            var observedThreads = new List<int>();
            var results = new int[4];

            var joiners = Enumerable.Range(0, 4).Select(i =>
            {
                var done = new TaskCompletionSource();
                sim.AddHost($"joiner-{i}", async _ =>
                {
                    results[i] = await UnmodifiedPrimitives.WaitGenericTaskWithTokenAsync(sharedGate.Task, cts.Token);
                    observedThreads.Add(Environment.CurrentManagedThreadId);
                    done.TrySetResult();
                });
                return done.Task;
            }).ToArray();

            var voidGate = new TaskCompletionSource();
            var cancelledJoinerDone = new TaskCompletionSource();
            using var cancelMe = new CancellationTokenSource();
            sim.AddHost("cancel-joiner", async _ =>
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    UnmodifiedPrimitives.WaitTaskWithTokenAsync(voidGate.Task, cancelMe.Token));
                observedThreads.Add(Environment.CurrentManagedThreadId);
                cancelledJoinerDone.TrySetResult();
            });

            await sim.DelayAsync(TimeSpan.FromMilliseconds(50));
            await UnmodifiedPrimitives.CancelCtsAsync(cancelMe);
            await cancelledJoinerDone.Task;

            sharedGate.TrySetResult(42);
            await Task.WhenAll(joiners);

            Assert.All(results, r => Assert.Equal(42, r));
            Assert.All(observedThreads, tid => Assert.Equal(simThreadId, tid));
        });
    }

    [Fact]
    public void UnmodifiedCachedTimeProviderAPIs_UseVirtualClockAndPreserveBaseCalls()
    {
        var cachedSystemTime = TimeProvider.System;
        var sw = Stopwatch.StartNew();
        var world = new SimWorld(seed: 111);

        world.Run(async sim =>
        {
            // Task.Delay(TimeSpan, TimeProvider, CT) with cached TimeProvider.System
            await UnmodifiedPrimitives.DelayWithTimeProviderAsync(TimeSpan.FromMinutes(3), cachedSystemTime, CancellationToken.None);
            Assert.Equal(TimeSpan.FromMinutes(3), sim.Elapsed);

            // new CancellationTokenSource(TimeSpan, TimeProvider) with cached TimeProvider.System
            using var cts = UnmodifiedPrimitives.CreateCtsWithTimeProvider(TimeSpan.FromMinutes(2), cachedSystemTime);
            await sim.DelayAsync(TimeSpan.FromMinutes(2));
            Assert.True(cts.IsCancellationRequested);

            // new PeriodicTimer(TimeSpan, TimeProvider) with cached TimeProvider.System
            var ticks = await UnmodifiedPrimitives.TickPeriodicTimerWithTimeProviderAsync(TimeSpan.FromMinutes(1), cachedSystemTime, ticks: 3);
            Assert.Equal(3, ticks);
            Assert.Equal(TimeSpan.FromMinutes(8), sim.Elapsed);

            // Cached TimeProvider.System instance methods (GetUtcNow, GetLocalNow, GetTimestamp, GetElapsedTime, CreateTimer)
            var probe = await UnmodifiedPrimitives.ExerciseCachedTimeProviderInstanceAsync(cachedSystemTime, TimeSpan.FromMinutes(5));
            Assert.Equal(TimeSpan.FromMinutes(5), probe.UtcAfter - probe.UtcBefore);
            Assert.Equal(TimeSpan.FromMinutes(5), probe.Elapsed);
            Assert.Equal(probe.UtcAfter.UtcDateTime, probe.LocalAfter.UtcDateTime);
            Assert.True(probe.TimerFired);

            // Subclass calling base.GetUtcNow() must not recurse infinitely (CallvirtOnly guard).
            var customTp = new UnmodifiedPrimitives.PassthroughTimeProvider();
            Assert.True(customTp.GetUtcNow() > DateTimeOffset.MinValue);
        });

        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"Expected virtual time, took {sw.Elapsed}");
    }

    [Fact]
    public void UnmodifiedChannelReadAllConfigureAwaitFalse_StaysOnSimulationThread()
    {
        var simThreadId = Environment.CurrentManagedThreadId;
        var world = new SimWorld(seed: 112);

        var (items, threads) = world.Run(async sim =>
        {
            var channel = Channel.CreateUnbounded<int>();
            var readerTask = UnmodifiedPrimitives.ReadChannelAllConfigureAwaitFalseAsync(channel.Reader, CancellationToken.None);

            sim.AddHost("producer", async host =>
            {
                for (var i = 1; i <= 5; i++)
                {
                    await host.DelayAsync(TimeSpan.FromMilliseconds(10));
                    Assert.True(channel.Writer.TryWrite(i));
                }

                await host.DelayAsync(TimeSpan.FromMilliseconds(10));
                channel.Writer.Complete();
            });

            return await readerTask;
        });

        Assert.Equal([1, 2, 3, 4, 5], items);
        Assert.All(threads, tid => Assert.Equal(simThreadId, tid));
    }

    [Fact]
    public void UnmodifiedWhenEachAsyncDisposableContinueWithAndThreadPool_StayOnSimulationThread()
    {
        var simThreadId = Environment.CurrentManagedThreadId;
        var world = new SimWorld(seed: 113);

        world.Run(async sim =>
        {
            async Task<int> DelayResultAsync(int ms)
            {
                await sim.DelayAsync(TimeSpan.FromMilliseconds(ms));
                return ms;
            }

            var t1 = DelayResultAsync(30);
            var t2 = DelayResultAsync(10);
            var t3 = DelayResultAsync(20);

            var (results, whenEachThreads) = await UnmodifiedPrimitives.RunWhenEachConfigureAwaitFalseAsync(t1, t2, t3);
            Assert.Equal([10, 20, 30], results);
            Assert.All(whenEachThreads, tid => Assert.Equal(simThreadId, tid));

            var disposed = false;
            var disposable = new CallbackAsyncDisposable(async () =>
            {
                await sim.DelayAsync(TimeSpan.FromMilliseconds(5));
                disposed = true;
            });
            var postDisposeThread = await UnmodifiedPrimitives.RunAsyncDisposableConfigureAwaitFalseAsync(disposable);
            Assert.True(disposed);
            Assert.Equal(simThreadId, postDisposeThread);

            var (val, tpThreads) = await UnmodifiedPrimitives.RunContinueWithAndThreadPoolAsync();
            Assert.Equal(43, val);
            Assert.All(tpThreads, tid => Assert.Equal(simThreadId, tid));
        });
    }

    [Fact]
    public void UnmodifiedStopwatchFileHttpClientHandlerAndDnsFamily_WorkDeterministically()
    {
        var swReal = Stopwatch.StartNew();
        var world = new SimWorld(seed: 114);

        world.Run(async sim =>
        {
            var probe = await UnmodifiedPrimitives.MeasureVirtualStopwatchInstanceAsync();
            Assert.Equal(TimeSpan.FromMinutes(2), probe.First);
            Assert.Equal(TimeSpan.FromMinutes(2), probe.Paused);
            Assert.Equal(TimeSpan.FromSeconds(16), probe.AfterRestart);
            Assert.Equal(15_000, probe.Ms);
            Assert.Equal(TimeSpan.FromSeconds(15).Ticks, probe.Ticks);
            Assert.True(probe.RunningBeforeStop);
            Assert.False(probe.RunningAfterStop);

            var fileDone = new TaskCompletionSource<(string[] Lines, string Text, byte[] Bytes)>();
            sim.AddHost("storage", async _ =>
            {
                var res = await UnmodifiedPrimitives.ExerciseFileAsyncOverloadsAsync("/data/test");
                fileDone.TrySetResult(res);
            });
            var fileResult = await fileDone.Task;
            Assert.Equal(["alpha", "beta", "gamma"], fileResult.Lines);
            Assert.Equal("hello world", fileResult.Text);
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, fileResult.Bytes);

            sim.AddHost("api", async host =>
            {
                using var listener = host.Listen(8080);
                using var stream = await listener.AcceptAsync();
                var reqBuf = new byte[512];
                _ = await stream.ReadAsync(reqBuf);
                var resp = "HTTP/1.1 200 OK\r\nContent-Length: 4\r\nConnection: close\r\n\r\npong";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(resp));
                await stream.FlushAsync();
            });

            var clientDone = new TaskCompletionSource<(string Body, System.Net.IPAddress[] V4, System.Net.IPAddress[] V6, string Host)>();
            sim.AddHost("caller", async host =>
            {
                await host.DelayAsync(TimeSpan.FromMilliseconds(5));
                var res = await UnmodifiedPrimitives.ExerciseHttpClientHandlerAndDnsFamilyAsync("api", 8080);
                clientDone.TrySetResult(res);
            });
            var netResult = await clientDone.Task;
            Assert.Equal("pong", netResult.Body);
            Assert.Single(netResult.V4);
            Assert.Empty(netResult.V6);
            Assert.Equal("api", netResult.Host);
        });

        swReal.Stop();
        Assert.True(swReal.Elapsed < TimeSpan.FromSeconds(1), $"Expected virtual time, took {swReal.Elapsed}");
    }

    [Fact]
    public void NewInterceptions_ReplayBitForBitDeterministically()
    {
        var cachedSystemTime = TimeProvider.System;

        SimRunner.AssertDeterministic(seed: 777, async sim =>
        {
            using var sem = new SemaphoreSlim(initialCount: 0, maxCount: 2);
            using var cts = new CancellationTokenSource();
            var log = new List<string>();
            var t1Done = new TaskCompletionSource();
            var t2Done = new TaskCompletionSource();
            var t3Done = new TaskCompletionSource();

            sim.AddHost("h1", async _ =>
            {
                await UnmodifiedPrimitives.WaitSemaphoreWithTokenAsync(sem, cts.Token);
                log.Add($"h1@{sim.Elapsed.TotalMilliseconds}");
                t1Done.TrySetResult();
            });

            sim.AddHost("h2", async host =>
            {
                var never = new TaskCompletionSource<int>();
                try
                {
                    _ = await UnmodifiedPrimitives.WaitGenericTaskWithTimeProviderAndTokenAsync(
                        never.Task,
                        TimeSpan.FromSeconds(10),
                        cachedSystemTime,
                        cts.Token);
                }
                catch (TimeoutException)
                {
                    log.Add($"{host.Name}-timeout@{sim.Elapsed.TotalMilliseconds}");
                    UnmodifiedPrimitives.ReleaseSemaphore(sem);
                }

                t2Done.TrySetResult();
            });

            sim.AddHost("h3", async _ =>
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    UnmodifiedPrimitives.WaitSemaphoreWithTokenAsync(sem, cts.Token));
                log.Add($"h3-cancel@{sim.Elapsed.TotalMilliseconds}");
                t3Done.TrySetResult();
            });

            await Task.WhenAll(t1Done.Task, t2Done.Task);
            await UnmodifiedPrimitives.CancelCtsAsync(cts);
            await t3Done.Task;

            return string.Join("|", log);
        });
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

        await SimTimeHooks.WaitAsync(Task.CompletedTask, CancellationToken.None);
        await SimTimeHooks.WaitAsync(Task.CompletedTask, TimeSpan.FromSeconds(1));
        await SimTimeHooks.WaitAsync(Task.CompletedTask, TimeSpan.FromSeconds(1), CancellationToken.None);
        await SimTimeHooks.WaitAsync(Task.CompletedTask, TimeSpan.FromSeconds(1), TimeProvider.System);
        await SimTimeHooks.WaitAsync(Task.CompletedTask, TimeSpan.FromSeconds(1), TimeProvider.System, CancellationToken.None);
        Assert.Equal(6, await SimTimeHooks.WaitAsync(Task.FromResult(6), CancellationToken.None));
        Assert.Equal(7, await SimTimeHooks.WaitAsync(Task.FromResult(7), TimeSpan.FromSeconds(1)));
        Assert.Equal(8, await SimTimeHooks.WaitAsync(Task.FromResult(8), TimeSpan.FromSeconds(1), CancellationToken.None));
        Assert.Equal(12, await SimTimeHooks.WaitAsync(Task.FromResult(12), TimeSpan.FromSeconds(1), TimeProvider.System));
        Assert.Equal(13, await SimTimeHooks.WaitAsync(Task.FromResult(13), TimeSpan.FromSeconds(1), TimeProvider.System, CancellationToken.None));

        await SimTimeHooks.Delay(TimeSpan.Zero, TimeProvider.System);
        await SimTimeHooks.Delay(TimeSpan.Zero, TimeProvider.System, CancellationToken.None);
        using var tpCts = SimTimeHooks.CreateCancellationTokenSource(Timeout.InfiniteTimeSpan, TimeProvider.System);
        Assert.False(tpCts.IsCancellationRequested);
        using var tpTimer = SimTimeHooks.CreatePeriodicTimer(TimeSpan.FromSeconds(10), TimeProvider.System);
        Assert.True(SimTimeHooks.GetUtcNow(TimeProvider.System) > DateTimeOffset.MinValue);
        Assert.True(SimTimeHooks.GetLocalNow(TimeProvider.System) > DateTimeOffset.MinValue);
        var tpTs = SimTimeHooks.GetTimestamp(TimeProvider.System);
        Assert.True(SimTimeHooks.GetElapsedTime(TimeProvider.System, tpTs) >= TimeSpan.Zero);
        Assert.Equal(TimeSpan.Zero, SimTimeHooks.GetElapsedTime(TimeProvider.System, tpTs, tpTs));
        using var tpItimer = SimTimeHooks.CreateTimer(TimeProvider.System, static _ => { }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        Assert.NotNull(tpItimer);

        using var cts = new CancellationTokenSource();
        await SimTimeHooks.CancelAsync(cts);
        Assert.True(cts.IsCancellationRequested);

        using var sem = new SemaphoreSlim(1, 1);
        await SimTimeHooks.WaitAsync(sem);
        Assert.Equal(0, SimTimeHooks.Release(sem));
        await SimTimeHooks.WaitAsync(sem, CancellationToken.None);
        Assert.Equal(0, SimTimeHooks.Release(sem, 1));
        Assert.True(await SimTimeHooks.WaitAsync(sem, TimeSpan.FromSeconds(1)));
        SimTimeHooks.Release(sem);
        Assert.True(await SimTimeHooks.WaitAsync(sem, 1000));
        SimTimeHooks.Release(sem);

        await SimSchedulerHooks.ConfigureAwait(Task.CompletedTask, false);
        await SimSchedulerHooks.ConfigureAwait(Task.CompletedTask, ConfigureAwaitOptions.None);
        Assert.Equal(9, await SimSchedulerHooks.ConfigureAwait(Task.FromResult(9), false));
        Assert.Equal(10, await SimSchedulerHooks.ConfigureAwait(Task.FromResult(10), ConfigureAwaitOptions.None));
        var vt = ValueTask.CompletedTask;
        await SimSchedulerHooks.ConfigureAwait(in vt, false);
        var gvt = ValueTask.FromResult(11);
        Assert.Equal(11, await SimSchedulerHooks.ConfigureAwait(in gvt, false));

        // Channel, WhenEach, ContinueWith, ThreadPool, StartNew pass-through outside simulation.
        var ch = Channel.CreateUnbounded<int>();
        ch.Writer.TryWrite(1);
        ch.Writer.Complete();
        var chItems = new List<int>();
        await foreach (var x in SimChannelHooks.ReadAllAsync(ch.Reader, CancellationToken.None).ConfigureAwait(false))
        {
            chItems.Add(x);
        }

        Assert.Equal([1], chItems);
        var whenEachCount = 0;
        await foreach (var _ in SimChannelHooks.WhenEach((IEnumerable<Task>)[Task.CompletedTask]))
        {
            whenEachCount++;
        }

        Assert.Equal(1, whenEachCount);
        await foreach (var t in SimChannelHooks.WhenEach((IEnumerable<Task<int>>)[Task.FromResult(5)]))
        {
            Assert.Equal(5, await t);
        }

        var done = new TaskCompletionSource();
        Assert.True(SimSchedulerHooks.QueueUserWorkItem(static d => d.TrySetResult(), done, preferLocal: false));
        await done.Task;

        var done2 = new TaskCompletionSource();
        Assert.True(SimSchedulerHooks.UnsafeQueueUserWorkItem(static d => d.TrySetResult(), done2, preferLocal: false));
        await done2.Task;

        var done3 = new TaskCompletionSource();
        Assert.True(SimSchedulerHooks.UnsafeQueueUserWorkItem(static s => ((TaskCompletionSource)s!).TrySetResult(), done3));
        await done3.Task;

        var done4 = new TaskCompletionSource();
        Assert.True(SimSchedulerHooks.UnsafeQueueUserWorkItem(new WorkItemStub(done4), preferLocal: false));
        await done4.Task;

        await SimContinuationHooks.ContinueWith(Task.CompletedTask, static _ => { });
        await SimContinuationHooks.ContinueWith(Task.CompletedTask, static _ => { }, CancellationToken.None);
        await SimContinuationHooks.ContinueWith(Task.CompletedTask, static _ => { }, TaskContinuationOptions.None);
        await SimContinuationHooks.ContinueWith(Task.CompletedTask, static _ => { }, TaskScheduler.Default);
        await SimContinuationHooks.ContinueWith(Task.CompletedTask, static _ => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        Assert.Equal(1, await SimContinuationHooks.ContinueWith(Task.CompletedTask, static _ => 1));
        Assert.Equal(2, await SimContinuationHooks.ContinueWith(Task.CompletedTask, static _ => 2, CancellationToken.None));
        Assert.Equal(3, await SimContinuationHooks.ContinueWith(Task.CompletedTask, static _ => 3, TaskContinuationOptions.None));
        Assert.Equal(4, await SimContinuationHooks.ContinueWith(Task.CompletedTask, static _ => 4, TaskScheduler.Default));
        Assert.Equal(5, await SimContinuationHooks.ContinueWith(Task.CompletedTask, static _ => 5, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default));
        await SimContinuationHooks.ContinueWith(Task.FromResult(1), static _ => { });
        await SimContinuationHooks.ContinueWith(Task.FromResult(1), static _ => { }, CancellationToken.None);
        await SimContinuationHooks.ContinueWith(Task.FromResult(1), static _ => { }, TaskContinuationOptions.None);
        await SimContinuationHooks.ContinueWith(Task.FromResult(1), static _ => { }, TaskScheduler.Default);
        await SimContinuationHooks.ContinueWith(Task.FromResult(1), static _ => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        Assert.Equal(10, await SimContinuationHooks.ContinueWith(Task.FromResult(5), static t => t.Result * 2));
        Assert.Equal(10, await SimContinuationHooks.ContinueWith(Task.FromResult(5), static t => t.Result * 2, CancellationToken.None));
        Assert.Equal(10, await SimContinuationHooks.ContinueWith(Task.FromResult(5), static t => t.Result * 2, TaskContinuationOptions.None));
        Assert.Equal(10, await SimContinuationHooks.ContinueWith(Task.FromResult(5), static t => t.Result * 2, TaskScheduler.Default));
        Assert.Equal(10, await SimContinuationHooks.ContinueWith(Task.FromResult(5), static t => t.Result * 2, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default));

        await SimSchedulerHooks.StartNew(Task.Factory, static () => { }, TaskCreationOptions.None);
        await SimSchedulerHooks.StartNew(Task.Factory, static () => { }, CancellationToken.None, TaskCreationOptions.None, TaskScheduler.Default);
        await SimSchedulerHooks.StartNew(Task.Factory, static _ => { }, null);
        await SimSchedulerHooks.StartNew(Task.Factory, static _ => { }, null, CancellationToken.None);
        await SimSchedulerHooks.StartNew(Task.Factory, static _ => { }, null, TaskCreationOptions.None);
        await SimSchedulerHooks.StartNew(Task.Factory, static _ => { }, null, CancellationToken.None, TaskCreationOptions.None, TaskScheduler.Default);
        Assert.Equal(1, await SimSchedulerHooks.StartNew(Task.Factory, static () => 1, TaskCreationOptions.None));
        Assert.Equal(2, await SimSchedulerHooks.StartNew(Task.Factory, static () => 2, CancellationToken.None, TaskCreationOptions.None, TaskScheduler.Default));
        Assert.Equal(3, await SimSchedulerHooks.StartNew(Task.Factory, static _ => 3, null));
        Assert.Equal(4, await SimSchedulerHooks.StartNew(Task.Factory, static _ => 4, null, CancellationToken.None));
        Assert.Equal(5, await SimSchedulerHooks.StartNew(Task.Factory, static _ => 5, null, TaskCreationOptions.None));
        Assert.Equal(6, await SimSchedulerHooks.StartNew(Task.Factory, static _ => 6, null, CancellationToken.None, TaskCreationOptions.None, TaskScheduler.Default));

        // Stopwatch, HttpClientHandler, Dns family, and File pass-through outside simulation.
        var realSw = SimStopwatchHooks.CreateStopwatch();
        SimStopwatchHooks.Start(realSw);
        Assert.True(SimStopwatchHooks.GetIsRunning(realSw));
        SimStopwatchHooks.Stop(realSw);
        Assert.False(SimStopwatchHooks.GetIsRunning(realSw));
        Assert.True(SimStopwatchHooks.GetElapsed(realSw) >= TimeSpan.Zero);
        Assert.True(SimStopwatchHooks.GetElapsedTicks(realSw) >= 0);
        Assert.True(SimStopwatchHooks.GetElapsedMilliseconds(realSw) >= 0);
        SimStopwatchHooks.Restart(realSw);
        SimStopwatchHooks.Reset(realSw);
        var startedSw = SimStopwatchHooks.StartNewStopwatch();
        Assert.True(SimStopwatchHooks.GetIsRunning(startedSw));

        using var realHandler = SimNetworkHooks.CreateHttpClientHandler();
        Assert.NotNull(realHandler);
        var loopbackAddrs = await SimNetworkHooks.GetHostAddressesAsync("127.0.0.1", AddressFamily.InterNetwork, CancellationToken.None);
        Assert.NotEmpty(loopbackAddrs);
        var loopbackEntry = await SimNetworkHooks.GetHostEntryAsync("127.0.0.1", AddressFamily.InterNetwork, CancellationToken.None);
        Assert.NotNull(loopbackEntry);

        var tempFile = Path.Combine(Path.GetTempPath(), $"faultline-file-pt-{Guid.NewGuid():N}");
        try
        {
            await SimFileHooks.WriteAllBytesAsync(tempFile, (ReadOnlyMemory<byte>)new byte[] { 9, 8 }, CancellationToken.None);
            await SimFileHooks.WriteAllTextAsync(tempFile, "a", Encoding.UTF8, CancellationToken.None);
            await SimFileHooks.AppendAllTextAsync(tempFile, "b", Encoding.UTF8, CancellationToken.None);
            Assert.Equal("ab", await SimFileHooks.ReadAllTextAsync(tempFile, Encoding.UTF8, CancellationToken.None));
            await SimFileHooks.WriteAllLinesAsync(tempFile, ["x"], CancellationToken.None);
            await SimFileHooks.AppendAllLinesAsync(tempFile, ["y"], CancellationToken.None);
            Assert.Equal(["x", "y"], await SimFileHooks.ReadAllLinesAsync(tempFile, CancellationToken.None));
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    private sealed class CallbackAsyncDisposable(Func<Task> onDispose) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await onDispose();
    }

    private sealed class WorkItemStub(TaskCompletionSource tcs) : IThreadPoolWorkItem
    {
        public void Execute() => tcs.TrySetResult();
    }
}
