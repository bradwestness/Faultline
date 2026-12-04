using Faultline;
using Faultline.Interception;
using Faultline.Testing;
using Faultline.TestSubject;

namespace Faultline.Tests;

public sealed class HostLifecycleAndSafetyTests
{
    [Fact]
    public void Crash_DropsQueuedTasksAndTimersNotTiedToShutdownToken_AndPreventsPostCrashDiskWrites()
    {
        var postCrashSteps = 0;
        var world = new SimWorld(new SimWorldOptions { Seed = 42, EnableTracing = true });
        SimHost? crashedHost = null;

        world.Run(async sim =>
        {
            crashedHost = sim.AddHost("writer", async h =>
            {
                // Unlinked to h.ShutdownToken — simulates unmodified Task.Delay(50ms) inside a node.
                await SimTimeHooks.Delay(TimeSpan.FromMilliseconds(50));
                postCrashSteps++;
                await h.FileSystem.WriteAllTextAsync("after-crash.txt", "should-not-exist", flush: true);
            });

            await sim.DelayAsync(TimeSpan.FromMilliseconds(10));
            Assert.Equal(1, crashedHost.Generation);
            crashedHost.Crash();
            Assert.Equal(2, crashedHost.Generation);
            Assert.False(crashedHost.IsRunning);

            // Advance well past the 50ms timer; dead host must not wake up or write to disk.
            await sim.DelayAsync(TimeSpan.FromMilliseconds(100));
            Assert.False(crashedHost.FileSystem.Exists("after-crash.txt"));
        });

        Assert.Equal(0, postCrashSteps);
        Assert.NotNull(world.Trace);
        var trace = world.Trace.FormatTail();
        Assert.Contains("writer | host: crashed", trace, StringComparison.Ordinal);
        Assert.Contains("writer | host: dropped 1 tasks on crash", trace, StringComparison.Ordinal);
    }

    [Fact]
    public void Crash_DropsCrossHostTaskCompletionSourceContinuation_AndRejectsStaleHostOperations()
    {
        var resumedAfterCrash = false;
        var gate = new TaskCompletionSource();

        var world = new SimWorld(new SimWorldOptions { Seed = 77, EnableTracing = true });

        world.Run(async sim =>
        {
            var victim = sim.AddHost("victim", async h =>
            {
                await gate.Task;
                resumedAfterCrash = true;
                await h.FileSystem.WriteAllTextAsync("ghost.txt", "ghost", flush: true);
            });

            var peer = sim.AddHost("peer", async h =>
            {
                await h.DelayAsync(TimeSpan.FromMilliseconds(20));
                gate.TrySetResult();
            });

            await sim.DelayAsync(TimeSpan.FromMilliseconds(10));
            victim.Crash();

            // Crashed host cannot open sockets or send packets.
            Assert.Throws<InvalidOperationException>(() => victim.Listen(8080));
            Assert.Throws<InvalidOperationException>(() => victim.BindUdp(8081));
            await Assert.ThrowsAsync<InvalidOperationException>(() => victim.ConnectAsync("peer", 8080));

            await sim.DelayAsync(TimeSpan.FromMilliseconds(50));
            Assert.False(resumedAfterCrash);
            Assert.False(victim.FileSystem.Exists("ghost.txt"));
            _ = peer;
        });
    }

    [Fact]
    public void CrashAndRestart_StartsFreshGeneration_OnlyRestartedEntrypointRuns()
    {
        static (bool StaleExists, string FreshText, int FinalGen, string TraceTail) ExecuteOnce(ulong seed)
        {
            var localRuns = 0;
            var localStaleRan = false;
            var world = new SimWorld(new SimWorldOptions { Seed = seed, EnableTracing = true });
            SimHost? node = null;

            world.Run(async sim =>
            {
                node = sim.AddHost("node", async h =>
                {
                    var runNumber = ++localRuns;
                    if (runNumber == 1)
                    {
                        // Generation 1 sleeps 50ms without ShutdownToken, then tries to write stale data.
                        await SimTimeHooks.Delay(TimeSpan.FromMilliseconds(50));
                        localStaleRan = true;
                        await h.FileSystem.WriteAllTextAsync("stale.txt", "from-gen-1", flush: true);
                    }
                    else
                    {
                        // Generation 3 (after Crash + Restart) writes fresh data cleanly.
                        await SimTimeHooks.Delay(TimeSpan.FromMilliseconds(10));
                        await h.FileSystem.WriteAllTextAsync("fresh.txt", $"from-gen-{h.Generation}", flush: true);
                    }
                });

                await sim.DelayAsync(TimeSpan.FromMilliseconds(10));
                node.Crash();

                await sim.DelayAsync(TimeSpan.FromMilliseconds(5));
                node.Restart();

                await sim.DelayAsync(TimeSpan.FromMilliseconds(100));
            });

            Assert.False(localStaleRan);
            Assert.Equal(2, localRuns);
            Assert.NotNull(node);
            var freshText = new SimWorld(seed).Run(_ => Task.FromResult(node.FileSystem.Exists("fresh.txt")))
                ? world.Run(_ => node.FileSystem.ReadAllTextAsync("fresh.txt"))
                : string.Empty;
            return (node.FileSystem.Exists("stale.txt"), freshText, node.Generation, world.Trace!.FormatTail());
        }

        var first = ExecuteOnce(123);
        var replay = ExecuteOnce(123);

        Assert.False(first.StaleExists);
        Assert.Equal("from-gen-3", first.FreshText);
        Assert.Equal(3, first.FinalGen);
        Assert.Equal(first, replay);
    }

    [Fact]
    public void StaleGenerationContext_RejectsFileSystemAndNetworkOperations()
    {
        var world = new SimWorld(new SimWorldOptions { Seed = 19 });
        world.Run(async sim =>
        {
            var peer = sim.AddHost("h2");
            using var listener = peer.Listen(9900);

            var checkedStale = false;
            var host = sim.AddHost("h1", async h =>
            {
                var stream = await h.ConnectAsync("h2", 9900);
                var udp = h.BindUdp(9901);
                var hostListener = h.Listen(9902);

                // Crash while still executing inside h's gen-1 SimContext — every subsequent
                // filesystem and network call under this stale generation must be rejected.
                h.Crash();

                Assert.Throws<InvalidOperationException>(() => h.FileSystem.Exists("x"));
                Assert.Throws<InvalidOperationException>(() => h.FileSystem.ListFiles());
                Assert.Throws<InvalidOperationException>(() => h.FileSystem.OpenFileStream("x", FileMode.Create));
                await Assert.ThrowsAsync<InvalidOperationException>(() => h.FileSystem.WriteAllTextAsync("x", "bad", flush: true));
                await Assert.ThrowsAsync<InvalidOperationException>(() => h.FileSystem.AppendAllBytesAsync("x", new byte[1], flush: true));
                await Assert.ThrowsAsync<InvalidOperationException>(() => h.FileSystem.ReadAllBytesAsync("x"));
                await Assert.ThrowsAsync<InvalidOperationException>(() => h.FileSystem.FlushAsync("x"));
                await Assert.ThrowsAsync<InvalidOperationException>(() => h.FileSystem.FlushAllAsync());
                await Assert.ThrowsAsync<InvalidOperationException>(() => h.FileSystem.DeleteAsync("x", flush: true));

                Assert.Throws<InvalidOperationException>(() => h.Listen(9910));
                Assert.Throws<InvalidOperationException>(() => h.BindUdp(9911));
                await Assert.ThrowsAsync<InvalidOperationException>(() => h.ConnectAsync("h2", 9900));
                await Assert.ThrowsAsync<InvalidOperationException>(() => stream.ReadAsync(new byte[4]).AsTask());
                await Assert.ThrowsAsync<InvalidOperationException>(() => stream.WriteAsync(new byte[4]).AsTask());
                await Assert.ThrowsAsync<InvalidOperationException>(() => udp.SendToAsync("h2", 9900, new byte[1]).AsTask());
                await Assert.ThrowsAsync<InvalidOperationException>(() => udp.ReceiveFromAsync());
                await Assert.ThrowsAsync<InvalidOperationException>(() => hostListener.AcceptAsync());
                checkedStale = true;
            });

            await sim.DelayAsync(TimeSpan.FromMilliseconds(50));
            Assert.True(checkedStale);
            _ = host;
        });
    }

    [Fact]
    public void HostEntrypointException_FailsSimWorldRunAndSimRunnerExploreByDefault()
    {
        var world = new SimWorld(new SimWorldOptions { Seed = 55, EnableTracing = true });

        var ex = Assert.Throws<SimHostFaultException>(() =>
        {
            world.Run(async sim =>
            {
                sim.AddHost("bad-node", async h =>
                {
                    await h.DelayAsync(TimeSpan.FromMilliseconds(5));
                    throw new InvalidOperationException("invariant broken in node");
                });

                await sim.DelayAsync(TimeSpan.FromMilliseconds(50));
            });
        });

        Assert.Equal("bad-node", ex.HostName);
        Assert.Equal(55UL, ex.Seed);
        Assert.NotNull(ex.TraceTail);
        Assert.IsType<InvalidOperationException>(ex.InnerException);
        Assert.Contains("bad-node", ex.Message, StringComparison.Ordinal);
        Assert.Contains("invariant broken in node", ex.Message, StringComparison.Ordinal);

        // SimRunner.Explore replays with tracing enabled and wraps in SimRunFailureException.
        var exploreEx = Assert.Throws<SimRunFailureException>(() =>
        {
            SimRunner.Explore(seedCount: 5, async sim =>
            {
                sim.AddHost("failing-peer", async h =>
                {
                    await h.YieldAsync();
                    throw new InvalidOperationException("assertion failed in host");
                });

                await sim.DelayAsync(TimeSpan.FromMilliseconds(20));
            });
        });

        Assert.Equal(1UL, exploreEx.Seed);
        Assert.IsType<SimHostFaultException>(exploreEx.InnerException);
        Assert.Contains("failing-peer", exploreEx.Message, StringComparison.Ordinal);
        Assert.NotNull(exploreEx.TraceTail);
    }

    [Fact]
    public void UnobservedRunTaskAsyncException_FailsRunUnlessFailOnHostFaultIsFalse()
    {
        // Default FailOnHostFault = true catches fire-and-forget RunTaskAsync exceptions.
        var ex = Assert.Throws<SimHostFaultException>(() =>
        {
            new SimWorld(9).Run(async sim =>
            {
                var host = sim.AddHost("bg-worker");
                _ = host.RunTaskAsync(async () =>
                {
                    await host.DelayAsync(TimeSpan.FromMilliseconds(5));
                    throw new InvalidOperationException("background task crashed");
                });

                await sim.DelayAsync(TimeSpan.FromMilliseconds(25));
            });
        });

        Assert.Equal("bg-worker", ex.HostName);
        Assert.IsType<InvalidOperationException>(ex.InnerException);

        // FailOnHostFault = false suppresses the exception while preserving HasFaultedTask / FaultException.
        SimHost? faultedHost = null;
        new SimWorld(new SimWorldOptions { Seed = 9, FailOnHostFault = false }).Run(async sim =>
        {
            faultedHost = sim.AddHost("expected-fault", async h =>
            {
                await h.DelayAsync(TimeSpan.FromMilliseconds(5));
                throw new InvalidOperationException("expected failure");
            });

            await sim.DelayAsync(TimeSpan.FromMilliseconds(25));
        });

        Assert.NotNull(faultedHost);
        Assert.True(faultedHost.HasFaultedTask);
        Assert.IsType<InvalidOperationException>(faultedHost.FaultException!.GetBaseException());
    }

    [Fact]
    public void HostCancellationFromCrash_DoesNotFailRunAsHostFault()
    {
        SimRunner.Explore(seedCount: 10, async sim =>
        {
            var host = sim.AddHost("crashable", async h =>
            {
                await h.DelayAsync(TimeSpan.FromSeconds(5));
            });

            await sim.DelayAsync(TimeSpan.FromMilliseconds(10));
            host.Crash();
            await sim.DelayAsync(TimeSpan.FromMilliseconds(50));
            Assert.False(host.HasFaultedTask);
        });
    }

    [Fact]
    public void RewrittenAssemblyChecks_DetectRewrittenVsUnrewrittenAssemblies()
    {
        // Faultline.TestSubject is rewritten by Faultline.Rewriter during test build.
        Assert.True(SimWorld.IsAssemblyRewritten<UnmodifiedTokenManager>());
        SimWorld.AssertAssemblyRewritten<UnmodifiedTokenManager>();

        // Faultline.Tests itself is not rewritten.
        Assert.False(SimWorld.IsAssemblyRewritten<HostLifecycleAndSafetyTests>());
        var assertEx = Assert.Throws<InvalidOperationException>(
            () => SimWorld.AssertAssemblyRewritten<HostLifecycleAndSafetyTests>());
        Assert.Contains("Faultline.Rewriter", assertEx.Message, StringComparison.Ordinal);
        Assert.Contains("<FaultlineRewriteAssemblies>", assertEx.Message, StringComparison.Ordinal);

        // SimWorldOptions.RequiredRewrittenAssemblies enforces at SimWorld.Run entry.
        var simEx = Assert.Throws<SimException>(() =>
        {
            new SimWorld(new SimWorldOptions
            {
                Seed = 1,
                RequiredRewrittenAssemblies = [typeof(HostLifecycleAndSafetyTests).Assembly],
            }).Run(_ => Task.CompletedTask);
        });
        Assert.Contains("Faultline.Rewriter", simEx.Message, StringComparison.Ordinal);

        // Passes when all listed assemblies are rewritten.
        new SimWorld(new SimWorldOptions
        {
            Seed = 1,
            RequiredRewrittenAssemblies = [typeof(UnmodifiedTokenManager).Assembly],
        }).Run(_ => Task.CompletedTask);
    }
}
