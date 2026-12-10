using System.Diagnostics;
using System.Threading.Channels;
using Faultline.Interception;
using Faultline.Testing;
using Faultline.TestSubject;

namespace Faultline.Tests;

/// <summary>
/// Differential BCL-vs-simulation parity tests verifying that intercepted async/time hooks match
/// real .NET BCL boundary contracts (sentinels, cancellation tokens, disposed states, null guards,
/// and exception types) while staying 100% single-threaded and deterministic across net10.0 and net11.0.
/// </summary>
public sealed class BclParityTests
{
    [Fact]
    public async Task TaskDelay_MatchesBclBoundaryContracts()
    {
        static async Task<string> RunMatrixAsync(Func<Task<string>> action) => await action();

        static async Task<string> ProbeAsync(Func<int, CancellationToken, Task> delayInt, Func<TimeSpan, CancellationToken, Task> delaySpan)
        {
            var results = new List<string>();

            // 0 / TimeSpan.Zero complete cleanly
            await delayInt(0, CancellationToken.None);
            await delaySpan(TimeSpan.Zero, CancellationToken.None);
            results.Add("zero:ok");

            // Negative values other than -1 throw ArgumentOutOfRangeException
            results.Add(await CaptureOutcomeAsync(() => delayInt(-2, CancellationToken.None)));
            results.Add(await CaptureOutcomeAsync(() => delaySpan(TimeSpan.FromMilliseconds(-2), CancellationToken.None)));

            // Pre-cancelled token on Timeout.Infinite / Timeout.InfiniteTimeSpan preserves exact token
            using var preCancelled = new CancellationTokenSource();
            await preCancelled.CancelAsync();
            results.Add(await CaptureCancelTokenMatchAsync(() => delayInt(Timeout.Infinite, preCancelled.Token), preCancelled.Token));
            results.Add(await CaptureCancelTokenMatchAsync(() => delaySpan(Timeout.InfiniteTimeSpan, preCancelled.Token), preCancelled.Token));
            results.Add(await CaptureCancelTokenMatchAsync(() => delaySpan(TimeSpan.FromSeconds(10), preCancelled.Token), preCancelled.Token));

            return string.Join("|", results);
        }

        var bclResult = await RunMatrixAsync(() => ProbeAsync(Task.Delay, Task.Delay));
        var simResult = new SimWorld(seed: 201).Run(_ => ProbeAsync(SimTimeHooks.Delay, SimTimeHooks.Delay));

        Assert.Equal(bclResult, simResult);

        // Huge delay (TimeSpan.MaxValue) must not overflow long ticks in ScheduleTimer when cancelled.
        new SimWorld(seed: 202).Run(async sim =>
        {
            using var cts = new CancellationTokenSource();
            var parked = SimTimeHooks.Delay(TimeSpan.MaxValue, cts.Token);
            await sim.DelayAsync(TimeSpan.FromSeconds(5));
            await SimTimeHooks.CancelAsync(cts);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => parked);
            Assert.Equal(0, sim.PendingTimerCount);
        });
    }

    [Fact]
    public async Task TaskWaitAsync_MatchesBclBoundaryContractsAndPreservesInnerCancellationToken()
    {
        static async Task<string> ProbeAsync(
            Func<Task, CancellationToken, Task> waitCt,
            Func<Task, TimeSpan, CancellationToken, Task> waitTimeoutCt,
            Func<Task<int>, CancellationToken, Task<int>> waitGenericCt,
            Func<Task<int>, TimeSpan, TimeProvider, CancellationToken, Task<int>> waitGenericTpCt)
        {
            var results = new List<string>();
            using var preCancelled = new CancellationTokenSource();
            await preCancelled.CancelAsync();

            // Completed task returns immediately even with TimeSpan.Zero or pre-cancelled token.
            await waitTimeoutCt(Task.CompletedTask, TimeSpan.Zero, preCancelled.Token);
            await waitCt(Task.CompletedTask, preCancelled.Token);
            Assert.Equal(7, await waitGenericCt(Task.FromResult(7), preCancelled.Token));
            Assert.Equal(8, await waitGenericTpCt(Task.FromResult(8), TimeSpan.Zero, TimeProvider.System, preCancelled.Token));
            results.Add("completed:ok");

            // Faulted source task propagates its exception.
            var faulted = Task.FromException(new InvalidOperationException("boom"));
            results.Add(await CaptureOutcomeAsync(() => waitCt(faulted, CancellationToken.None)));

            var faultedGeneric = Task.FromException<int>(new InvalidOperationException("boom"));
            results.Add(await CaptureOutcomeAsync(async () => _ = await waitGenericCt(faultedGeneric, CancellationToken.None)));

            // Incomplete task + TimeSpan.Zero throws TimeoutException; negative < -1ms throws ArgumentOutOfRangeException.
            var never = new TaskCompletionSource();
            var neverGeneric = new TaskCompletionSource<int>();
            results.Add(await CaptureOutcomeAsync(() => waitTimeoutCt(never.Task, TimeSpan.Zero, CancellationToken.None)));
            results.Add(await CaptureOutcomeAsync(() => waitTimeoutCt(never.Task, TimeSpan.FromMilliseconds(-2), CancellationToken.None)));
            results.Add(await CaptureOutcomeAsync(async () => _ = await waitGenericTpCt(neverGeneric.Task, TimeSpan.Zero, TimeProvider.System, CancellationToken.None)));
            results.Add(await CaptureOutcomeAsync(async () => _ = await waitGenericTpCt(neverGeneric.Task, TimeSpan.FromMilliseconds(-2), TimeProvider.System, CancellationToken.None)));

            // Incomplete task + pre-cancelled outer token preserves outer token.
            results.Add(await CaptureCancelTokenMatchAsync(() => waitCt(never.Task, preCancelled.Token), preCancelled.Token));
            results.Add(await CaptureCancelTokenMatchAsync(async () => _ = await waitGenericCt(neverGeneric.Task, preCancelled.Token), preCancelled.Token));

            // Source task canceled later with a specific inner token preserves THAT inner token!
            using var innerCts = new CancellationTokenSource();
            var innerVoidTcs = new TaskCompletionSource();
            var innerGenericTcs = new TaskCompletionSource<int>();
            var waitingVoid = waitCt(innerVoidTcs.Task, CancellationToken.None);
            var waitingGeneric = waitGenericCt(innerGenericTcs.Task, CancellationToken.None);
            await innerCts.CancelAsync();
            innerVoidTcs.TrySetCanceled(innerCts.Token);
            innerGenericTcs.TrySetCanceled(innerCts.Token);
            results.Add(await CaptureCancelTokenMatchAsync(() => waitingVoid, innerCts.Token));
            results.Add(await CaptureCancelTokenMatchAsync(async () => _ = await waitingGeneric, innerCts.Token));

            return string.Join("|", results);
        }

        var bclResult = await ProbeAsync(
            (t, ct) => t.WaitAsync(ct),
            (t, ts, ct) => t.WaitAsync(ts, ct),
            (t, ct) => t.WaitAsync(ct),
            (t, ts, tp, ct) => t.WaitAsync(ts, tp, ct));

        var simResult = new SimWorld(seed: 203).Run(_ => ProbeAsync(
            SimTimeHooks.WaitAsync,
            SimTimeHooks.WaitAsync,
            SimTimeHooks.WaitAsync,
            SimTimeHooks.WaitAsync));

        Assert.Equal(bclResult, simResult);
    }

    [Fact]
    public async Task SemaphoreSlimAndCts_MatchBclBoundaryContracts()
    {
        static async Task<string> ProbeAsync(
            Func<SemaphoreSlim, int, CancellationToken, Task<bool>> waitMs,
            Func<SemaphoreSlim, TimeSpan, CancellationToken, Task<bool>> waitTs,
            Func<SemaphoreSlim, int, int> release,
            Func<int, CancellationTokenSource> createCts,
            Action<CancellationTokenSource, TimeSpan> cancelAfter,
            Func<CancellationTokenSource, Task> cancelAsync)
        {
            var results = new List<string>();

            using var sem = new SemaphoreSlim(initialCount: 0, maxCount: 1);
            results.Add($"zero0={await waitMs(sem, 0, CancellationToken.None)}");
            results.Add(await CaptureOutcomeAsync(async () => _ = await waitMs(sem, -2, CancellationToken.None)));
            results.Add(await CaptureOutcomeAsync(async () => _ = await waitTs(sem, TimeSpan.FromMilliseconds(-2), CancellationToken.None)));
            results.Add(CaptureSyncOutcome(() => _ = release(sem, 0)));
            results.Add(CaptureSyncOutcome(() => _ = release(sem, 2)));
            results.Add($"rel1={release(sem, 1)}");
            results.Add($"zero1={await waitTs(sem, TimeSpan.Zero, CancellationToken.None)}");

            var disposedSem = new SemaphoreSlim(0, 1);
            disposedSem.Dispose();
            results.Add(await CaptureOutcomeAsync(async () => _ = await waitMs(disposedSem, 0, CancellationToken.None)));

            // CTS contracts
            using var infiniteCts = createCts(Timeout.Infinite);
            cancelAfter(infiniteCts, Timeout.InfiniteTimeSpan);
            results.Add($"infCts={infiniteCts.IsCancellationRequested}");
            results.Add(CaptureSyncOutcome(() => _ = createCts(-2)));
            results.Add(CaptureSyncOutcome(() => cancelAfter(infiniteCts, TimeSpan.FromMilliseconds(-2))));

            await cancelAsync(infiniteCts);
            await cancelAsync(infiniteCts); // Second CancelAsync on already-cancelled CTS completes cleanly.
            results.Add($"cancel2={infiniteCts.IsCancellationRequested}");

            var disposedCts = new CancellationTokenSource();
            disposedCts.Dispose();
            results.Add(CaptureSyncOutcome(() => cancelAfter(disposedCts, TimeSpan.FromSeconds(1))));
            results.Add(await CaptureOutcomeAsync(() => cancelAsync(disposedCts)));
            using var overflowCts = new CancellationTokenSource();
            results.Add(CaptureSyncOutcome(() => cancelAfter(overflowCts, TimeSpan.FromDays(50))));
            results.Add(CaptureSyncOutcome(() => cancelAfter(overflowCts, TimeSpan.FromMilliseconds(4_294_967_294))));

            return string.Join("|", results);
        }

        var bclResult = await ProbeAsync(
            (s, ms, ct) => s.WaitAsync(ms, ct),
            (s, ts, ct) => s.WaitAsync(ts, ct),
            (s, n) => s.Release(n),
            ms => new CancellationTokenSource(ms),
            (cts, d) => cts.CancelAfter(d),
            cts => cts.CancelAsync());

        var simResult = new SimWorld(seed: 204).Run(_ => ProbeAsync(
            SimTimeHooks.WaitAsync,
            SimTimeHooks.WaitAsync,
            SimTimeHooks.Release,
            SimTimeHooks.CreateCancellationTokenSource,
            SimTimeHooks.CancelAfter,
            SimTimeHooks.CancelAsync));

        Assert.Equal(bclResult, simResult);
    }

    [Fact]
    public void PreCreatedStopwatch_SimTimerPeriodValidation_AndStartNewNullGuards_WorkAsExpected()
    {
        var preCreatedStart = new Stopwatch();
        var preCreatedRestart = new Stopwatch();

        new SimWorld(seed: 205).Run(async sim =>
        {
            // Pre-created Stopwatch instances attach virtual state when Start/Restart is called inside simulation.
            SimStopwatchHooks.Start(preCreatedStart);
            SimStopwatchHooks.Restart(preCreatedRestart);
            await sim.DelayAsync(TimeSpan.FromMinutes(4));
            SimStopwatchHooks.Stop(preCreatedStart);
            SimStopwatchHooks.Stop(preCreatedRestart);
            Assert.Equal(TimeSpan.FromMinutes(4), SimStopwatchHooks.GetElapsed(preCreatedStart));
            Assert.Equal(TimeSpan.FromMinutes(4), SimStopwatchHooks.GetElapsed(preCreatedRestart));

            // SimClock.CreateTimer & Change reject negative period other than Timeout.InfiniteTimeSpan.
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                sim.Clock.CreateTimer(static _ => { }, null, TimeSpan.Zero, TimeSpan.FromMilliseconds(-2)));
            using var validTimer = sim.Clock.CreateTimer(static _ => { }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                validTimer.Change(TimeSpan.Zero, TimeSpan.FromMilliseconds(-2)));

            // SimSchedulerHooks.StartNew validates null arguments synchronously.
            await Assert.ThrowsAsync<ArgumentNullException>(() => SimSchedulerHooks.StartNew(null!, static () => { }));
            await Assert.ThrowsAsync<ArgumentNullException>(() => SimSchedulerHooks.StartNew(Task.Factory, (Action)null!));
            await Assert.ThrowsAsync<ArgumentNullException>(() => SimSchedulerHooks.StartNew(Task.Factory, static () => { }, CancellationToken.None, TaskCreationOptions.None, null!));
            await Assert.ThrowsAsync<ArgumentNullException>(() => SimSchedulerHooks.StartNew<int>(Task.Factory, (Func<int>)null!));
            await Assert.ThrowsAsync<ArgumentNullException>(() => SimSchedulerHooks.StartNew(Task.Factory, static () => 1, CancellationToken.None, TaskCreationOptions.None, null!));
        });
    }

    [Fact]
    public void CombinedAsyncPrimitives_StressAcross50SeedsAndCancellationSweep()
    {
        var cachedSystemTime = TimeProvider.System;
        var simThreadId = Environment.CurrentManagedThreadId;

        SimRunner.Explore(seedCount: 50, async sim =>
        {
            using var gate = new SemaphoreSlim(initialCount: 1, maxCount: 1);
            using var parkCts = new CancellationTokenSource();
            var channel = Channel.CreateUnbounded<int>();
            var observedThreads = new List<int>();
            var parkedDone = new TaskCompletionSource();
            var producerDone = new TaskCompletionSource();

            // Lane parked with Task.Delay(Timeout.InfiniteTimeSpan, ct)
            sim.AddHost("parked-lane", async _ =>
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    UnmodifiedPrimitives.DelayInfiniteTimeSpanAsync(parkCts.Token));
                observedThreads.Add(Environment.CurrentManagedThreadId);
                parkedDone.TrySetResult();
            });

            // Contended semaphore + cached TimeProvider WaitAsync + Channel producer
            sim.AddHost("producer", async host =>
            {
                for (var i = 1; i <= 3; i++)
                {
                    await UnmodifiedPrimitives.WaitSemaphoreWithTokenAsync(gate, host.ShutdownToken);
                    try
                    {
                        observedThreads.Add(Environment.CurrentManagedThreadId);
                        await UnmodifiedPrimitives.DelayWithTimeProviderAsync(TimeSpan.FromMilliseconds(5), cachedSystemTime, host.ShutdownToken);
                        Assert.True(channel.Writer.TryWrite(i));
                    }
                    finally
                    {
                        UnmodifiedPrimitives.ReleaseSemaphore(gate);
                    }
                }

                channel.Writer.Complete();
                producerDone.TrySetResult();
            });

            // Contender racing on the same SemaphoreSlim
            var contenderDone = new TaskCompletionSource();
            sim.AddHost("contender", async host =>
            {
                await UnmodifiedPrimitives.WaitSemaphoreWithTokenAsync(gate, host.ShutdownToken);
                try
                {
                    observedThreads.Add(Environment.CurrentManagedThreadId);
                    await host.DelayAsync(TimeSpan.FromMilliseconds(2));
                }
                finally
                {
                    UnmodifiedPrimitives.ReleaseSemaphore(gate);
                }

                contenderDone.TrySetResult();
            });

            // Consumer reading via ChannelReader<T>.ReadAllAsync(ct).ConfigureAwait(false)
            var (items, readerThreads) = await UnmodifiedPrimitives.ReadChannelAllConfigureAwaitFalseAsync(channel.Reader, CancellationToken.None);
            await UnmodifiedPrimitives.WaitTaskWithTimeProviderAndTokenAsync(
                Task.WhenAll(producerDone.Task, contenderDone.Task),
                TimeSpan.FromSeconds(10),
                cachedSystemTime,
                CancellationToken.None);

            await UnmodifiedPrimitives.CancelCtsAsync(parkCts);
            await UnmodifiedPrimitives.WaitTaskWithTokenAsync(parkedDone.Task, CancellationToken.None);

            Assert.Equal([1, 2, 3], items);
            Assert.All(observedThreads, tid => Assert.Equal(simThreadId, tid));
            Assert.All(readerThreads, tid => Assert.Equal(simThreadId, tid));
            Assert.Equal(0, sim.PendingTimerCount);
        });

        // Also sweep cancellation at every await point to confirm clean resource/timer cleanup.
        var sweep = SimRunner.SweepCancellation(
            scenario: async (sim, ct) =>
            {
                using var sem = new SemaphoreSlim(initialCount: 0, maxCount: 1);
                sim.AddHost("helper", async host =>
                {
                    try
                    {
                        await host.DelayAsync(TimeSpan.FromMilliseconds(5), ct);
                        UnmodifiedPrimitives.ReleaseSemaphore(sem);
                    }
                    catch (OperationCanceledException)
                    {
                        // Expected on cancellation sweep
                    }
                });

                await UnmodifiedPrimitives.WaitSemaphoreWithTokenAsync(sem, ct);
                await UnmodifiedPrimitives.DelayWithTimeProviderAsync(TimeSpan.FromMilliseconds(5), cachedSystemTime, ct);
            },
            verifyCleanup: sim =>
            {
                Assert.Equal(0, sim.PendingTimerCount);
                return Task.CompletedTask;
            },
            seed: 42);

        Assert.True(sweep.TestedPoints >= 2);
    }

    private static string CaptureSyncOutcome(Action action)
    {
        try
        {
            action();
            return "ok";
        }
        catch (Exception ex)
        {
            return ex.GetType().Name;
        }
    }

    private static async Task<string> CaptureOutcomeAsync(Func<Task> action)
    {
        try
        {
            await action();
            return "ok";
        }
        catch (Exception ex)
        {
            return ex.GetType().Name;
        }
    }

    private static async Task<string> CaptureCancelTokenMatchAsync(Func<Task> action, CancellationToken expected)
    {
        try
        {
            await action();
            return "ok";
        }
        catch (OperationCanceledException oce)
        {
            return $"canceled:{oce.CancellationToken == expected}";
        }
        catch (Exception ex)
        {
            return ex.GetType().Name;
        }
    }
}
