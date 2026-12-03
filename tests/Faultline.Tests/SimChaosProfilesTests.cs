using Faultline.Testing;

namespace Faultline.Tests;

[Collection("EnvVarTests")]
public sealed class SimChaosProfilesTests
{
    [Fact]
    public void RollingRestarts_CrashesAndRestartsHostsSequentially()
    {
        var schedule = SimChaosProfiles.RollingRestarts(
            ["n1", "n2", "n3"],
            startAt: TimeSpan.FromMilliseconds(10),
            downtime: TimeSpan.FromMilliseconds(20),
            intervalBetweenHosts: TimeSpan.FromMilliseconds(10));

        Assert.Equal(6, schedule.Count);

        var starts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["n1"] = 0,
            ["n2"] = 0,
            ["n3"] = 0,
        };

        new SimWorld(seed: 11).Run(async sim =>
        {
            foreach (var name in starts.Keys.ToArray())
            {
                sim.AddHost(name, async host =>
                {
                    starts[name]++;
                    await host.DelayAsync(TimeSpan.FromSeconds(5));
                });
            }

            await schedule.ExecuteAsync(sim);
            await sim.DelayAsync(TimeSpan.FromMilliseconds(5));

            Assert.True(sim.GetHost("n1").IsRunning);
            Assert.True(sim.GetHost("n2").IsRunning);
            Assert.True(sim.GetHost("n3").IsRunning);
        });

        Assert.Equal(2, starts["n1"]);
        Assert.Equal(2, starts["n2"]);
        Assert.Equal(2, starts["n3"]);
    }

    [Fact]
    public void AsymmetricSplitBrain_BlocksOneWayAndHealsAfterDuration()
    {
        var schedule = SimChaosProfiles.AsymmetricSplitBrain(
            minorityHosts: ["n1"],
            majorityHosts: ["n2", "n3"],
            startAt: TimeSpan.FromMilliseconds(10),
            duration: TimeSpan.FromMilliseconds(50));

        Assert.Equal(4, schedule.Count);

        new SimWorld(seed: 22).Run(async sim =>
        {
            sim.AddHost("n1");
            sim.AddHost("n2");
            sim.AddHost("n3");

            var execTask = schedule.ExecuteAsync(sim);

            await sim.DelayAsync(TimeSpan.FromMilliseconds(20));
            Assert.True(sim.Network.IsBlocked("n1", "n2"));
            Assert.True(sim.Network.IsBlocked("n1", "n3"));
            Assert.False(sim.Network.IsBlocked("n2", "n1"));
            Assert.False(sim.Network.IsBlocked("n3", "n1"));

            await execTask;
            Assert.False(sim.Network.IsBlocked("n1", "n2"));
            Assert.False(sim.Network.IsBlocked("n1", "n3"));
        });
    }

    [Fact]
    public void ClockSkewStorm_InjectsAlternatingSkewAndRestoresClocks()
    {
        var schedule = SimChaosProfiles.ClockSkewStorm(
            ["n1", "n2"],
            startAt: TimeSpan.FromMilliseconds(10),
            duration: TimeSpan.FromMilliseconds(100),
            maxOffset: TimeSpan.FromSeconds(2),
            maxDriftPpm: 1000.0);

        Assert.Equal(4, schedule.Count);

        new SimWorld(seed: 33).Run(async sim =>
        {
            var n1 = sim.AddHost("n1");
            var n2 = sim.AddHost("n2");

            var execTask = schedule.ExecuteAsync(sim);

            await sim.DelayAsync(TimeSpan.FromMilliseconds(20));
            Assert.True(n1.Clock.Offset > TimeSpan.Zero);
            Assert.True(n2.Clock.Offset < TimeSpan.Zero);
            Assert.True(n1.Clock.DriftPpm > 0);
            Assert.True(n2.Clock.DriftPpm < 0);

            await execTask;
            Assert.Equal(TimeSpan.Zero, n1.Clock.Offset);
            Assert.Equal(TimeSpan.Zero, n2.Clock.Offset);
            Assert.Equal(0.0, n1.Clock.DriftPpm);
            Assert.Equal(0.0, n2.Clock.DriftPpm);
        });
    }

    [Fact]
    public void DiskFullAndFsyncDelayBursts_TriggerIoErrorsAndStallsThenRecover()
    {
        var diskFull = SimChaosProfiles.DiskFullBurst(
            "db",
            startAt: TimeSpan.FromMilliseconds(10),
            duration: TimeSpan.FromMilliseconds(40));

        var fsyncBurst = SimChaosProfiles.FsyncDelayBurst(
            "db",
            startAt: TimeSpan.FromMilliseconds(60),
            duration: TimeSpan.FromMilliseconds(200),
            fsyncDelay: TimeSpan.FromMilliseconds(100),
            normalMinLatency: TimeSpan.FromMilliseconds(1),
            normalMaxLatency: TimeSpan.FromMilliseconds(1));

        var combined = SimFaultSchedule.Combine(diskFull, fsyncBurst);

        new SimWorld(seed: 44).Run(async sim =>
        {
            var db = sim.AddHost("db");
            var execTask = combined.ExecuteAsync(sim);

            // During disk-full burst (t=20ms): writes and flushes fail with IOException.
            await sim.DelayAsync(TimeSpan.FromMilliseconds(20));
            await Assert.ThrowsAsync<IOException>(() => db.FileSystem.WriteAllBytesAsync("/a.bin", new byte[] { 1 }, flush: true));
            await Assert.ThrowsAsync<IOException>(() => db.FileSystem.AppendAllBytesAsync("/a.bin", new byte[] { 1 }, flush: false));
            await Assert.ThrowsAsync<IOException>(() => db.FileSystem.FlushAsync("/a.bin"));
            await Assert.ThrowsAsync<IOException>(() => db.FileSystem.FlushAllAsync());

            Assert.Throws<IOException>(() => db.FileSystem.OpenFileStream("/s.bin", FileMode.Create));

            // After disk-full burst ends and fsync-delay burst is active (t=70ms):
            await sim.DelayAsync(TimeSpan.FromMilliseconds(50));
            var beforeFsync = sim.Elapsed;
            await db.FileSystem.WriteAllBytesAsync("/ok.bin", new byte[] { 1, 2 }, flush: true);
            var fsyncElapsed = sim.Elapsed - beforeFsync;
            Assert.True(fsyncElapsed >= TimeSpan.FromMilliseconds(100), $"Expected fsync stall >= 100ms, got {fsyncElapsed}");

            await execTask;

            // After fsync-delay burst ends: normal fast latency returns.
            var beforeFast = sim.Elapsed;
            await db.FileSystem.WriteAllBytesAsync("/fast.bin", new byte[] { 3 }, flush: true);
            var fastElapsed = sim.Elapsed - beforeFast;
            Assert.True(fastElapsed < TimeSpan.FromMilliseconds(20), $"Expected fast fsync < 20ms, got {fastElapsed}");
        });
    }

    [Fact]
    public void ComposedChaosProfiles_WorkWithShiftByExploreAndShrink()
    {
        var split = SimChaosProfiles.AsymmetricSplitBrain(["n1"], ["n2"], TimeSpan.Zero, TimeSpan.FromMilliseconds(40))
            .ShiftBy(TimeSpan.FromMilliseconds(10));
        var diskFull = SimChaosProfiles.DiskFullBurst("n2", TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(40));
        var combined = SimFaultSchedule.Combine(split, diskFull);

        // ShiftBy(TimeSpan.Zero) returns the same schedule.
        Assert.Same(combined, combined.ShiftBy(TimeSpan.Zero));

        // ExploreWithSchedule passes when scenario handles faults gracefully.
        SimRunner.ExploreWithSchedule(
            seedCount: 5,
            combined,
            scenario: async (sim, faults) =>
            {
                sim.AddHost("n1");
                sim.AddHost("n2");
                await faults.ExecuteAsync(sim);
            });

        // Composed chaos schedule shrinks cleanly to the single fault causing a failure.
        var shrunk = SimRunner.ShrinkFaultSchedule(
            seed: 1,
            combined,
            scenario: async (sim, faults) =>
            {
                sim.AddHost("n1");
                var n2 = sim.AddHost("n2");
                var task = faults.ExecuteAsync(sim);
                await sim.DelayAsync(TimeSpan.FromMilliseconds(30));
                await n2.FileSystem.WriteAllBytesAsync("/wal.log", new byte[] { 9 }, flush: true);
                await task;
            });

        Assert.Single(shrunk.MinimalActions);
        Assert.Equal("SetDiskFull(n2, True)", shrunk.MinimalActions[0].Description);
    }
}
