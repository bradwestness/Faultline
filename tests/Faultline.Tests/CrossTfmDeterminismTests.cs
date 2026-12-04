using Faultline.Interception;
using Faultline.Testing;
using Faultline.TestSubject;

namespace Faultline.Tests;

/// <summary>
/// Pins cross-TFM determinism across net10.0 and net11.0 (with <c>runtime-async=on</c>):
/// 1. Regression for the v1.2.0 versioned-cache joined-read failure (fixed in v1.3.0 by SimTaskWaiter).
/// 2. HttpTokenManager-style callback refresh with cancellation and proactive loop under net11.0 runtime-async.
/// 3. Rewritten <see cref="TaskCompletionSource"/> / <see cref="TaskCompletionSource{TResult}"/> stripping
///    <see cref="TaskCreationOptions.RunContinuationsAsynchronously"/> so CoreCLR runtime-async never bounces
///    continuations through the OS ThreadPool.
/// </summary>
public sealed class CrossTfmDeterminismTests
{
    [Fact]
    public void VersionedCache_SuspendedLoaderJoinedReadWithTokenOnlyWaitAsync_Passes20SeedsAndReplaysDeterministically()
    {
        static async Task<string> RunScenarioAsync(SimWorld sim)
        {
            using var cache = new UnmodifiedVersionedCache();
            var loaderStarted = new TaskCompletionSource();
            var releaseLoader = new TaskCompletionSource<string>();
            string? joinedResult = null;

            var r1 = sim.AddHost("reader-1");
            var firstReader = r1.RunTaskAsync(async () =>
                await cache.GetOrLoadAsync(async () =>
                {
                    loaderStarted.TrySetResult();
                    return await releaseLoader.Task;
                }, r1.ShutdownToken));

            await sim.AssertProgressBeforeQuiescenceAsync(() => loaderStarted.Task.IsCompleted, "loader started");

            var r2 = sim.AddHost("reader-2");
            var joinedReader = r2.RunTaskAsync(async () =>
            {
                joinedResult = await cache.GetOrLoadAsync(() => Task.FromResult("unexpected"), r2.ShutdownToken);
            });

            // A newer version arrives while the initial loader is still suspended mid-flight.
            var writer = sim.AddHost("writer");
            await writer.RunTaskAsync(() => cache.PublishNewerVersionAsync("v2", writer.ShutdownToken));

            // Release the suspended loader; joined reader must complete before quiescence (pinned v1.2.0 regression).
            releaseLoader.TrySetResult("v1");
            await sim.AssertProgressBeforeQuiescenceAsync(() => joinedResult is not null, "joined read");
            await Task.WhenAll(firstReader, joinedReader);

            Assert.Equal("v2", joinedResult);
            return $"{joinedResult}@v{cache.Version}@step{sim.StepCount}";
        }

        SimRunner.Explore(seedCount: 20, async sim => _ = await RunScenarioAsync(sim));
        SimRunner.AssertDeterministic(seed: 1, RunScenarioAsync, runs: 5);
    }

    [Fact]
    public void HttpTokenManager_CallbackRefreshWithCancellationAndProactiveLoop_Passes20SeedsOnNet10AndNet11()
    {
        SimRunner.Explore(seedCount: 20, async sim =>
        {
            var callbackGate = new TaskCompletionSource<(string, TimeSpan)>();
            var callbackStarted = new TaskCompletionSource();
            var cachedTime = TimeProvider.System;

            await using var manager = new UnmodifiedTokenManager(
                async ct =>
                {
                    callbackStarted.TrySetResult();
                    return await SimTimeHooks.WaitAsync(callbackGate.Task, ct);
                },
                cachedTime);

            using var caller1Cts = new CancellationTokenSource();
            var h1 = sim.AddHost("caller-1");
            var caller1 = h1.RunTaskAsync(async () =>
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    manager.GetTokenAsync(TimeSpan.FromSeconds(5), caller1Cts.Token));
            });

            await sim.AssertProgressBeforeQuiescenceAsync(() => callbackStarted.Task.IsCompleted, "callback started");

            string? caller2Token = null;
            var h2 = sim.AddHost("caller-2");
            var caller2 = h2.RunTaskAsync(async () =>
            {
                caller2Token = await manager.GetTokenAsync(TimeSpan.FromSeconds(5), h2.ShutdownToken);
            });

            await sim.DelayAsync(TimeSpan.FromMilliseconds(5));
            await UnmodifiedPrimitives.CancelCtsAsync(caller1Cts);
            await sim.AssertProgressBeforeQuiescenceAsync(() => caller1.IsCompleted, "caller-1 cancelled");

            callbackGate.TrySetResult(("tok-1", TimeSpan.FromMinutes(5)));
            await sim.AssertProgressBeforeQuiescenceAsync(() => caller2Token == "tok-1", "caller-2 got token");
            await caller2;

            // Proactive background refresh loop + clean async disposal via CancelAsync().
            manager.StartProactiveRefresh(TimeSpan.FromMinutes(1));
            await sim.DelayAsync(TimeSpan.FromMinutes(2));
            Assert.Equal(1, manager.RefreshCount);
        });
    }

    [Fact]
    public void RewrittenTaskCompletionSourceRca_StaysSingleThreadedUnderNet11RuntimeAsync()
    {
        var simThreadId = Environment.CurrentManagedThreadId;

        SimRunner.Explore(seedCount: 20, async sim =>
        {
            var h = sim.AddHost("refresher");
            var (token, threadId) = await h.RunTaskAsync(() =>
                UnmodifiedTokenManager.RunCallbackRefreshWithRcaGateAsync(h.ShutdownToken));

            Assert.Equal("fresh-token", token);
            Assert.Equal(simThreadId, threadId);
        });

        // Pass-through outside simulation preserves RunContinuationsAsynchronously.
        var tcs1 = SimSchedulerHooks.CreateTaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tcs2 = SimSchedulerHooks.CreateTaskCompletionSource("state", TaskCreationOptions.RunContinuationsAsynchronously);
        var tcs3 = SimSchedulerHooks.CreateTaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tcs4 = SimSchedulerHooks.CreateTaskCompletionSource<int>("state", TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.Equal(TaskCreationOptions.RunContinuationsAsynchronously, tcs1.Task.CreationOptions & TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.Equal("state", tcs2.Task.AsyncState);
        Assert.Equal(TaskCreationOptions.RunContinuationsAsynchronously, tcs3.Task.CreationOptions & TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.Equal("state", tcs4.Task.AsyncState);
    }

    [Fact]
    public void RuntimeAsyncCompilationMode_MatchesConfiguredFeatureFlag()
    {
        const System.Reflection.MethodImplAttributes RuntimeAsyncBit = (System.Reflection.MethodImplAttributes)0x2000;

        var method = typeof(UnmodifiedTokenManager).GetMethod(
            nameof(UnmodifiedTokenManager.RunCallbackRefreshWithRcaGateAsync));
        Assert.NotNull(method);

        var isRuntimeAsync = (method.MethodImplementationFlags & RuntimeAsyncBit) != 0;
#if RUNTIME_ASYNC
        Assert.True(isRuntimeAsync, "Expected net11.0 runtime-async=on build to emit MethodImplAttributes.Async.");
#else
        Assert.False(isRuntimeAsync, "Expected state-machine build (net10.0 or net11.0 with FaultlineRuntimeAsync=false) not to emit MethodImplAttributes.Async.");
#endif
    }
}
