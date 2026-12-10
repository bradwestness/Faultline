using System.Diagnostics;
using Faultline;
using Faultline.Interception;

namespace Faultline.Tests;

public sealed class SimWorldDeterminismTests
{
    [Fact]
    public void VirtualTime_FastForwardsWithoutRealWait()
    {
        var sw = Stopwatch.StartNew();
        var world = new SimWorld(new SimWorldOptions
        {
            Seed = 7,
            StartTime = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero),
        });

        world.Run(async sim =>
        {
            await sim.DelayAsync(TimeSpan.FromMinutes(30));
        });

        sw.Stop();
        Assert.Equal(TimeSpan.FromMinutes(30), world.Elapsed);
        Assert.Equal(new DateTimeOffset(2026, 6, 1, 12, 30, 0, TimeSpan.Zero), world.CurrentTime);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"Expected instant virtual time, took {sw.Elapsed}");
    }

    [Fact]
    public void MultiHostScenario_ReplaysIdenticallyWithSameSeed()
    {
        static List<string> Execute(ulong seed)
        {
            var trace = new List<string>();
            var world = new SimWorld(seed);

            world.Run(async sim =>
            {
                for (var i = 0; i < 4; i++)
                {
                    var name = $"node-{i}";
                    sim.AddHost(name, async host =>
                    {
                        for (var step = 0; step < 5; step++)
                        {
                            var delay = host.Random.NextTimeSpan(TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(100));
                            await host.DelayAsync(delay);
                            await host.YieldAsync();
                            var id = SimRandomHooks.NewGuid();
                            trace.Add($"{SimTimeHooks.GetUtcNow():O}|{host.Name}|{step}|{id}");
                        }
                    });
                }

                await sim.DelayAsync(TimeSpan.FromSeconds(5));
            });

            return trace;
        }

        var baseline = Execute(seed: 20260417);
        Assert.Equal(20, baseline.Count);

        for (var run = 0; run < 10; run++)
        {
            var replay = Execute(seed: 20260417);
            Assert.Equal(baseline, replay);
        }
    }

    [Fact]
    public void DifferentSeeds_ExploreDifferentInterleavings()
    {
        static string RunOrder(ulong seed)
        {
            var order = new List<string>();
            var world = new SimWorld(seed);

            world.Run(async sim =>
            {
                sim.AddHost("A", async host =>
                {
                    for (var i = 0; i < 4; i++)
                    {
                        await host.YieldAsync();
                        order.Add($"A{i}");
                    }
                });

                sim.AddHost("B", async host =>
                {
                    for (var i = 0; i < 4; i++)
                    {
                        await host.YieldAsync();
                        order.Add($"B{i}");
                    }
                });

                await sim.DelayAsync(TimeSpan.FromSeconds(1));
            });

            return string.Join(",", order);
        }

        var observed = new HashSet<string>();
        for (ulong seed = 1; seed <= 25; seed++)
        {
            observed.Add(RunOrder(seed));
        }

        Assert.True(observed.Count > 1, "Expected random interleaving policy to explore multiple task orderings across seeds.");
    }

    [Fact]
    public void HostClockOffset_AndAsyncLocalAffinity_ArePreservedAcrossAwaits()
    {
        var world = new SimWorld(new SimWorldOptions
        {
            Seed = 42,
            StartTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
        });

        DateTime? observedA = null;
        DateTime? observedB = null;

        world.Run(async sim =>
        {
            sim.AddHost("skewed-ahead", async host =>
            {
                await SimTimeHooks.Delay(TimeSpan.FromSeconds(10));
                observedA = SimTimeHooks.GetUtcNow();
            }, clockOffset: TimeSpan.FromSeconds(5));

            sim.AddHost("skewed-behind", async host =>
            {
                await SimTimeHooks.Delay(TimeSpan.FromSeconds(10));
                observedB = SimTimeHooks.GetUtcNow();
            }, clockOffset: TimeSpan.FromSeconds(-3));

            await sim.DelayAsync(TimeSpan.FromSeconds(20));
        });

        Assert.Equal(new DateTime(2026, 1, 1, 0, 0, 15, DateTimeKind.Utc), observedA);
        Assert.Equal(new DateTime(2026, 1, 1, 0, 0, 7, DateTimeKind.Utc), observedB);
    }

    [Fact]
    public void HostCrashAndRestart_CancelsPreviousRunAndStartsFresh()
    {
        var starts = 0;
        var ticks = 0;
        var world = new SimWorld(seed: 100);

        world.Run(async sim =>
        {
            var host = sim.AddHost("worker", async h =>
            {
                starts++;
                while (!h.ShutdownToken.IsCancellationRequested)
                {
                    await h.DelayAsync(TimeSpan.FromSeconds(1));
                    ticks++;
                }
            });

            await sim.DelayAsync(TimeSpan.FromSeconds(3.5));
            Assert.True(host.IsRunning);
            var ticksBeforeCrash = ticks;
            Assert.Equal(3, ticksBeforeCrash);

            host.Crash();
            await sim.DelayAsync(TimeSpan.FromSeconds(5));
            Assert.False(host.IsRunning);
            Assert.Equal(ticksBeforeCrash, ticks);

            host.Restart();
            await sim.DelayAsync(TimeSpan.FromSeconds(2.5));
            Assert.True(host.IsRunning);
            Assert.Equal(2, starts);
            Assert.Equal(ticksBeforeCrash + 2, ticks);

            host.Crash();
        });
    }

    [Fact]
    public void Deadlock_ThrowsSimDeadlockExceptionWithSeed()
    {
        var world = new SimWorld(seed: 777);

        var ex = Assert.Throws<SimDeadlockException>(() =>
        {
            world.Run(async _ =>
            {
                var neverCompletes = new TaskCompletionSource();
                await neverCompletes.Task;
            });
        });

        Assert.Equal(777UL, ex.Seed);
    }

    [Fact]
    public void ExceedingMaxSimDuration_ThrowsSimTimeoutExceptionWithSeed()
    {
        var world = new SimWorld(new SimWorldOptions
        {
            Seed = 888,
            MaxSimDuration = TimeSpan.FromSeconds(10),
        });

        var ex = Assert.Throws<SimTimeoutException>(() =>
        {
            world.Run(async sim =>
            {
                await sim.DelayAsync(TimeSpan.FromSeconds(30));
            });
        });

        Assert.Equal(888UL, ex.Seed);
    }

    [Fact]
    public void TimeProviderTimer_FiresDeterministicallyInVirtualTime()
    {
        var firedAt = new List<TimeSpan>();
        var world = new SimWorld(seed: 11);

        world.Run(async sim =>
        {
            using var timer = sim.Clock.CreateTimer(
                _ => firedAt.Add(sim.Elapsed),
                state: null,
                dueTime: TimeSpan.FromSeconds(2),
                period: TimeSpan.FromSeconds(3));

            await sim.DelayAsync(TimeSpan.FromSeconds(10));
        });

        Assert.Equal(
            [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(8)],
            firedAt);
    }

    [Fact]
    public void InterceptionHooks_FallbackCleanlyOutsideSimulation()
    {
        Assert.False(SimContext.IsSimulating);
        var now = SimTimeHooks.GetUtcNow();
        var guid = SimRandomHooks.NewGuid();

        Assert.True((DateTime.UtcNow - now).Duration() < TimeSpan.FromSeconds(5));
        Assert.NotEqual(Guid.Empty, guid);
    }

    [Fact]
    public void HostClockDriftPpm_AccumulatesDeterministicallyOverVirtualTime()
    {
        var world = new SimWorld(new SimWorldOptions
        {
            Seed = 500,
            StartTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            MaxSimDuration = TimeSpan.FromHours(2),
        });

        DateTimeOffset fastNow = default;
        DateTimeOffset slowNow = default;
        long fastStartTimestamp = 0;
        long fastTimestamp = 0;

        world.Run(async sim =>
        {
            var fast = sim.AddHost("fast-clock", clockDriftPpm: +1000.0);
            var slow = sim.AddHost("slow-clock", clockDriftPpm: -500.0);
            fastStartTimestamp = fast.Clock.GetTimestamp();

            await sim.DelayAsync(TimeSpan.FromHours(1));

            fastNow = fast.Clock.GetUtcNow();
            slowNow = slow.Clock.GetUtcNow();
            fastTimestamp = fast.Clock.GetTimestamp();
        });

        // +1000 ppm over 1h = +3.6s; -500 ppm over 1h = -1.8s
        Assert.True(fastStartTimestamp > 0);
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 1, 0, 3, 600, TimeSpan.Zero), fastNow);
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 0, 59, 58, 200, TimeSpan.Zero), slowNow);
        Assert.Equal(TimeSpan.FromSeconds(3603.6).Ticks, fastTimestamp - fastStartTimestamp);
    }
}
