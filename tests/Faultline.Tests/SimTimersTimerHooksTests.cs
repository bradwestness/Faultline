using System.Timers;
using Faultline;
using Faultline.Interception;
using Faultline.Testing;

namespace Faultline.Tests;

public sealed class SimTimersTimerHooksTests
{
    [Fact]
    public void SystemTimersTimer_AutoResetAndIntervalAndStop_RunsDeterministicallyOnVirtualClock()
    {
        var result = SimRunner.AssertDeterministic(
            seed: 42,
            runs: 3,
            scenario: async sim =>
            {
                var host = sim.AddHost("timer-host");
                var firedAt = new List<long>();
                var signalTimes = new List<long>();

                await host.RunTaskAsync(async () =>
                {
                    using var timer = SimTimersTimerHooks.CreateTimer(TimeSpan.FromSeconds(1));
                    Assert.Equal(1000.0, SimTimersTimerHooks.GetInterval(timer));
                    Assert.True(SimTimersTimerHooks.GetAutoReset(timer));
                    Assert.False(SimTimersTimerHooks.GetEnabled(timer));

                    ElapsedEventHandler handler = (_, e) =>
                    {
                        firedAt.Add(sim.Elapsed.Ticks);
                        signalTimes.Add(e.SignalTime.Ticks);
                    };

                    SimTimersTimerHooks.AddElapsed(timer, handler);
                    SimTimersTimerHooks.Start(timer);
                    Assert.True(SimTimersTimerHooks.GetEnabled(timer));

                    await sim.DelayAsync(TimeSpan.FromMilliseconds(2500));
                    Assert.Equal(2, firedAt.Count);

                    // Reschedule with a new interval while running
                    SimTimersTimerHooks.SetInterval(timer, 500.0);
                    Assert.Equal(500.0, SimTimersTimerHooks.GetInterval(timer));

                    await sim.DelayAsync(TimeSpan.FromMilliseconds(1100));
                    Assert.Equal(4, firedAt.Count);

                    // Remove handler + stop + close
                    SimTimersTimerHooks.RemoveElapsed(timer, handler);
                    SimTimersTimerHooks.Stop(timer);
                    Assert.False(SimTimersTimerHooks.GetEnabled(timer));

                    SimTimersTimerHooks.Close(timer);
                    await sim.DelayAsync(TimeSpan.FromSeconds(5));
                    Assert.Equal(4, firedAt.Count);
                });

                return (firedAt.Count, firedAt[^1], signalTimes[^1]);
            });

        Assert.Equal(4, result.Count);
        Assert.Equal(TimeSpan.FromMilliseconds(3500).Ticks, result.Item2);
    }

    [Fact]
    public void SystemTimersTimer_AutoResetFalse_FiresOnceAndClearsEnabled()
    {
        var world = new SimWorld(new SimWorldOptions { Seed = 7 });
        var ticks = 0;

        world.Run(async sim =>
        {
            using var timer = SimTimersTimerHooks.CreateTimer();
            Assert.Equal(100.0, SimTimersTimerHooks.GetInterval(timer));
            SimTimersTimerHooks.SetAutoReset(timer, false);
            Assert.False(SimTimersTimerHooks.GetAutoReset(timer));

            SimTimersTimerHooks.AddElapsed(timer, (_, _) => ticks++);
            SimTimersTimerHooks.SetEnabled(timer, true);
            // Setting Enabled=true when already true is a no-op
            SimTimersTimerHooks.SetEnabled(timer, true);

            await sim.DelayAsync(TimeSpan.FromMilliseconds(500));
            Assert.Equal(1, ticks);
            Assert.False(SimTimersTimerHooks.GetEnabled(timer));
        });

        Assert.Equal(1, ticks);
    }

    [Fact]
    public void SystemTimersTimer_DisposeCancelsPendingCallbackAndRejectsReenable()
    {
        var world = new SimWorld(new SimWorldOptions { Seed = 11 });
        var ticks = 0;

        world.Run(async sim =>
        {
            var timer = SimTimersTimerHooks.CreateTimer(200.0);
            SimTimersTimerHooks.AddElapsed(timer, (_, _) => ticks++);
            SimTimersTimerHooks.Start(timer);

            await sim.DelayAsync(TimeSpan.FromMilliseconds(100));
            timer.Dispose();

            // Disabling after dispose is a safe no-op; re-enabling throws ObjectDisposedException
            SimTimersTimerHooks.SetEnabled(timer, false);
            Assert.Throws<ObjectDisposedException>(() => SimTimersTimerHooks.SetEnabled(timer, true));

            await sim.DelayAsync(TimeSpan.FromSeconds(1));
        });

        Assert.Equal(0, ticks);
    }

    [Fact]
    public void SystemTimersTimer_HostCrashSuppressesPendingTick()
    {
        var world = new SimWorld(new SimWorldOptions { Seed = 19 });
        var ticks = 0;

        world.Run(async sim =>
        {
            var host = sim.AddHost("worker");
            _ = host.RunTaskAsync(() =>
            {
                var timer = SimTimersTimerHooks.CreateTimer(200.0);
                SimTimersTimerHooks.AddElapsed(timer, (_, _) => ticks++);
                SimTimersTimerHooks.Start(timer);
                return Task.CompletedTask;
            });

            await sim.DelayAsync(TimeSpan.FromMilliseconds(100));
            host.Crash();
            await sim.DelayAsync(TimeSpan.FromSeconds(1));
        });

        Assert.Equal(0, ticks);
    }

    [Fact]
    public void SystemTimersTimer_InvalidIntervalsThrowArgumentException()
    {
        var world = new SimWorld(new SimWorldOptions { Seed = 23 });

        world.Run(async _ =>
        {
            Assert.Throws<ArgumentException>(() => SimTimersTimerHooks.CreateTimer(0));
            Assert.Throws<ArgumentException>(() => SimTimersTimerHooks.CreateTimer(-5));
            Assert.Throws<ArgumentException>(() => SimTimersTimerHooks.CreateTimer(double.NaN));
            Assert.Throws<ArgumentException>(() => SimTimersTimerHooks.CreateTimer(double.PositiveInfinity));
            Assert.Throws<ArgumentException>(() => SimTimersTimerHooks.CreateTimer((double)int.MaxValue + 1));

            using var timer = SimTimersTimerHooks.CreateTimer(100.0);
            Assert.Throws<ArgumentException>(() => SimTimersTimerHooks.SetInterval(timer, 0));
            Assert.Throws<ArgumentException>(() => SimTimersTimerHooks.SetInterval(timer, (double)int.MaxValue + 1));
            await Task.CompletedTask;
        });
    }

    [Fact]
    public void SystemTimersTimer_OutsideSimulation_PassesThroughToBcl()
    {
        using var timer = SimTimersTimerHooks.CreateTimer(500.0);
        Assert.Equal(500.0, SimTimersTimerHooks.GetInterval(timer));
        SimTimersTimerHooks.SetInterval(timer, 600.0);
        Assert.Equal(600.0, SimTimersTimerHooks.GetInterval(timer));

        SimTimersTimerHooks.SetAutoReset(timer, false);
        Assert.False(SimTimersTimerHooks.GetAutoReset(timer));

        ElapsedEventHandler handler = (_, _) => { };
        SimTimersTimerHooks.AddElapsed(timer, handler);
        SimTimersTimerHooks.SetEnabled(timer, false);
        Assert.False(SimTimersTimerHooks.GetEnabled(timer));
        SimTimersTimerHooks.Start(timer);
        SimTimersTimerHooks.Stop(timer);
        SimTimersTimerHooks.RemoveElapsed(timer, handler);
        SimTimersTimerHooks.Close(timer);
    }

    [Fact]
    public void SimClock_GetTimestamp_IsStrictlyPositiveAtTimeZeroForValueStopwatchParity()
    {
        var world = new SimWorld(new SimWorldOptions { Seed = 1 });
        long startTs = 0;
        TimeSpan elapsed = TimeSpan.Zero;

        world.Run(async sim =>
        {
            startTs = SimTimeHooks.GetTimestamp();
            await sim.DelayAsync(TimeSpan.FromMilliseconds(250));
            var endTs = SimTimeHooks.GetTimestamp();
            elapsed = SimTimeHooks.GetElapsedTime(startTs, endTs);
        });

        Assert.True(startTs > 0);
        Assert.Equal(TimeSpan.FromMilliseconds(250), elapsed);
    }

    [Fact]
    public void SystemTimersTimer_SubMillisecondInterval_CeilsToOneMillisecondWithoutSpinning()
    {
        var world = new SimWorld(new SimWorldOptions { Seed = 31 });
        var ticks = 0;

        world.Run(async sim =>
        {
            using var timer = SimTimersTimerHooks.CreateTimer(1e-5);
            SimTimersTimerHooks.AddElapsed(timer, (_, _) => ticks++);
            SimTimersTimerHooks.Start(timer);

            await sim.DelayAsync(TimeSpan.FromTicks((TimeSpan.TicksPerMillisecond * 3) + (TimeSpan.TicksPerMillisecond / 2)));
            SimTimersTimerHooks.Stop(timer);
        });

        Assert.Equal(3, ticks);
    }

    [Fact]
    public void SystemTimersTimer_ElapsedException_IsSuppressedLikeBclAndContinuesFiring()
    {
        var world = new SimWorld(new SimWorldOptions { Seed = 37, EnableTracing = true });
        var ticks = 0;

        world.Run(async sim =>
        {
            using var timer = SimTimersTimerHooks.CreateTimer(TimeSpan.FromMilliseconds(100));
            SimTimersTimerHooks.AddElapsed(timer, (_, _) =>
            {
                ticks++;
                if (ticks == 1)
                {
                    throw new InvalidOperationException("transient callback fault");
                }
            });
            SimTimersTimerHooks.Start(timer);
            await sim.DelayAsync(TimeSpan.FromMilliseconds(250));
            SimTimersTimerHooks.Stop(timer);
        });

        Assert.Equal(2, ticks);
        Assert.Contains(world.Trace!.Entries, e => e.Detail.Contains("transient callback fault", StringComparison.Ordinal));
    }

    [Fact]
    public void SystemTimersTimer_TimeSpanCtorValidationAndAutoResetReschedule_MatchBcl()
    {
        Assert.Throws<ArgumentException>(() => SimTimersTimerHooks.CreateTimer(TimeSpan.Zero));
        using var outside = SimTimersTimerHooks.CreateTimer(TimeSpan.FromMilliseconds(50));
        Assert.Equal(50.0, outside.Interval);

        var world = new SimWorld(new SimWorldOptions { Seed = 41 });
        TimeSpan? firedAt = null;

        world.Run(async sim =>
        {
            Assert.Throws<ArgumentException>(() => SimTimersTimerHooks.CreateTimer(TimeSpan.Zero));
            Assert.Throws<ArgumentException>(() => SimTimersTimerHooks.CreateTimer(TimeSpan.FromDays(30)));

            using var subMs = SimTimersTimerHooks.CreateTimer(TimeSpan.FromTicks(1));
            Assert.Equal(1.0, SimTimersTimerHooks.GetInterval(subMs));

            using var timer = SimTimersTimerHooks.CreateTimer(TimeSpan.FromMilliseconds(1000));
            SimTimersTimerHooks.AddElapsed(timer, (_, _) => firedAt = sim.Elapsed);
            SimTimersTimerHooks.Start(timer);

            await sim.DelayAsync(TimeSpan.FromMilliseconds(600));
            SimTimersTimerHooks.SetAutoReset(timer, false); // reschedules to 600 + 1000 = 1600ms
            await sim.DelayAsync(TimeSpan.FromMilliseconds(1200));
        });

        Assert.Equal(TimeSpan.FromMilliseconds(1600), firedAt);
    }

    [Fact]
    public void SimClock_GetTimestamp_StaysPositiveAndMonotonicUnderNegativeOffsetAndClockSkew()
    {
        var world = new SimWorld(new SimWorldOptions { Seed = 43 });
        long ts0 = 0;
        long ts1 = 0;
        long ts2 = 0;

        world.Run(async sim =>
        {
            var host = sim.AddHost("neg-offset", clockOffset: TimeSpan.FromDays(-2));
            ts0 = host.Clock.GetTimestamp();
            await sim.DelayAsync(TimeSpan.FromSeconds(1));
            ts1 = host.Clock.GetTimestamp();

            // Mid-run backward wall-clock skew must not move monotonic GetTimestamp() backward.
            host.Clock.Offset = TimeSpan.FromDays(-5);
            await sim.DelayAsync(TimeSpan.FromSeconds(1));
            ts2 = host.Clock.GetTimestamp();
        });

        Assert.True(ts0 > 0);
        Assert.True(ts1 > ts0);
        Assert.True(ts2 > ts1);
        Assert.Equal(TimeSpan.FromSeconds(1).Ticks, ts1 - ts0);
        Assert.Equal(TimeSpan.FromSeconds(1).Ticks, ts2 - ts1);
    }

    [Fact]
    public void SystemTimersTimer_BeginInitAndEndInit_DefersEnableUntilEndInitAndPassesThroughOutsideSim()
    {
        using var real = SimTimersTimerHooks.CreateTimer(500.0);
        SimTimersTimerHooks.BeginInit(real);
        SimTimersTimerHooks.EndInit(real);

        var world = new SimWorld(new SimWorldOptions { Seed = 47 });
        var ticks = 0;

        world.Run(async sim =>
        {
            using var timer = SimTimersTimerHooks.CreateTimer(100.0);
            SimTimersTimerHooks.AddElapsed(timer, (_, _) => ticks++);
            SimTimersTimerHooks.BeginInit(timer);
            SimTimersTimerHooks.SetEnabled(timer, true);
            Assert.False(SimTimersTimerHooks.GetEnabled(timer));

            await sim.DelayAsync(TimeSpan.FromMilliseconds(250));
            Assert.Equal(0, ticks);

            SimTimersTimerHooks.EndInit(timer);
            Assert.True(SimTimersTimerHooks.GetEnabled(timer));
            await sim.DelayAsync(TimeSpan.FromMilliseconds(250));
            SimTimersTimerHooks.Stop(timer);
        });

        Assert.Equal(2, ticks);
    }
}
