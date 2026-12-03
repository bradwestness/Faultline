using Faultline.Testing;

namespace Faultline.Tests;

public sealed class SimShrinkTests
{
    [Fact]
    public void ShrinkFaultSchedule_Minimizes12FaultScheduleToExact2RequiredFaults()
    {
        var schedule = new SimFaultSchedule([
            SimFaultAction.SetLatency(TimeSpan.FromMilliseconds(10), "a", "b", TimeSpan.FromMilliseconds(5), TimeSpan.FromMilliseconds(10)),
            SimFaultAction.PartitionOneWay(TimeSpan.FromMilliseconds(20), "b", "c"),
            SimFaultAction.Heal(TimeSpan.FromMilliseconds(30), "b", "c"),
            SimFaultAction.Partition(TimeSpan.FromMilliseconds(40), "a", "b"), // REQUIRED #1
            SimFaultAction.SetDropRate(TimeSpan.FromMilliseconds(50), "a", "c", 0.2),
            SimFaultAction.Isolate(TimeSpan.FromMilliseconds(60), "d"),
            SimFaultAction.Heal(TimeSpan.FromMilliseconds(70), "d", "a"),
            SimFaultAction.Crash(TimeSpan.FromMilliseconds(80), "c"), // REQUIRED #2
            SimFaultAction.SetDropRate(TimeSpan.FromMilliseconds(90), "b", "d", 0.1),
            SimFaultAction.Custom(TimeSpan.FromMilliseconds(100), "noop-marker", static _ => { }),
            SimFaultAction.PartitionOneWay(TimeSpan.FromMilliseconds(110), "d", "b"),
            SimFaultAction.HealAll(TimeSpan.FromMilliseconds(200)),
        ]);

        static async Task Scenario(SimWorld sim, SimFaultSchedule faults)
        {
            sim.AddHost("a", async h => await h.DelayAsync(TimeSpan.FromSeconds(1)));
            sim.AddHost("b", async h => await h.DelayAsync(TimeSpan.FromSeconds(1)));
            sim.AddHost("c", async h => await h.DelayAsync(TimeSpan.FromSeconds(1)));
            sim.AddHost("d", async h => await h.DelayAsync(TimeSpan.FromSeconds(1)));

            // Run the fault schedule while checking the cluster invariant at t=150ms.
            var faultTask = faults.ExecuteAsync(sim);
            await sim.DelayAsync(TimeSpan.FromMilliseconds(150));

            if (sim.Network.IsBlocked("a", "b") && !sim.GetHost("c").IsRunning)
            {
                throw new InvalidOperationException("Split-brain detected: a<->b partitioned while c is crashed.");
            }

            await faultTask;
        }

        var result = SimRunner.ShrinkFaultSchedule(seed: 42, schedule, Scenario);

        Assert.Equal(42UL, result.Seed);
        Assert.Equal(12, result.OriginalActions.Length);
        Assert.Equal(2, result.MinimalActions.Length);
        Assert.Contains(result.MinimalActions, a => a.Description == "Partition(a <-> b)");
        Assert.Contains(result.MinimalActions, a => a.Description == "Crash(c)");
        Assert.True(result.Attempts > 2);
        Assert.IsType<InvalidOperationException>(result.Failure);
        Assert.Contains("fault-schedule", result.MinimalTrace, StringComparison.Ordinal);

        var timeline = result.FormatTimeline();
        Assert.Contains("Faults: 12 -> 2", timeline, StringComparison.Ordinal);
        Assert.Contains("Partition(a <-> b)", timeline, StringComparison.Ordinal);
        Assert.Contains("Crash(c)", timeline, StringComparison.Ordinal);
        Assert.Contains("Split-brain detected", timeline, StringComparison.Ordinal);
        Assert.Contains("--- Trace Tail ---", timeline, StringComparison.Ordinal);

        // Shrinking must be deterministic.
        var replay = SimRunner.ShrinkFaultSchedule(seed: 42, schedule, Scenario);
        Assert.Equal(timeline, replay.FormatTimeline());
        Assert.Equal(result.Attempts, replay.Attempts);
    }

    [Fact]
    public void ShrinkFaultSchedule_BugRequiresNoFaults_ShrinksToEmptySchedule()
    {
        var schedule = new SimFaultSchedule([
            SimFaultAction.Partition(TimeSpan.FromMilliseconds(10), "a", "b"),
            SimFaultAction.Crash(TimeSpan.FromMilliseconds(20), "a"),
        ]);

        var result = SimRunner.ShrinkFaultSchedule(
            seed: 7,
            schedule,
            scenario: async (sim, faults) =>
            {
                sim.AddHost("a");
                sim.AddHost("b");
                await faults.ExecuteAsync(sim);
                throw new InvalidOperationException("Always fails regardless of faults.");
            });

        Assert.Empty(result.MinimalActions);
        Assert.Contains("(no faults required)", result.FormatTimeline(), StringComparison.Ordinal);
    }

    [Fact]
    public void ShrinkFaultSchedule_RespectsFailurePredicateAndValidatesInitialFailure()
    {
        var schedule = new SimFaultSchedule([
            SimFaultAction.Partition(TimeSpan.FromMilliseconds(10), "a", "b"),
            SimFaultAction.Crash(TimeSpan.FromMilliseconds(20), "a"),
        ]);

        // Passing scenario cannot be shrunk.
        Assert.Throws<InvalidOperationException>(() =>
            SimRunner.ShrinkFaultSchedule(
                seed: 1,
                schedule,
                scenario: async (sim, faults) =>
                {
                    sim.AddHost("a");
                    sim.AddHost("b");
                    await faults.ExecuteAsync(sim);
                }));

        // Initial failure not matching failurePredicate throws.
        Assert.Throws<InvalidOperationException>(() =>
            SimRunner.ShrinkFaultSchedule(
                seed: 1,
                schedule,
                scenario: (_, _) => throw new InvalidOperationException("wrong error"),
                failurePredicate: ex => ex.Message.Contains("target", StringComparison.Ordinal)));

        // Custom predicate preserves the specific failure message.
        var result = SimRunner.ShrinkFaultSchedule(
            seed: 1,
            schedule,
            scenario: async (sim, faults) =>
            {
                sim.AddHost("a", async h => await h.DelayAsync(TimeSpan.FromSeconds(1)));
                sim.AddHost("b");
                await faults.ExecuteAsync(sim);
                if (!sim.GetHost("a").IsRunning)
                {
                    throw new InvalidOperationException("target crash failure");
                }
            },
            failurePredicate: ex => ex.Message.Contains("target crash", StringComparison.Ordinal));

        Assert.Single(result.MinimalActions);
        Assert.Equal("Crash(a)", result.MinimalActions[0].Description);
    }

    [Fact]
    public void SimFaultSchedule_SortsActionsByTimestampPreservingRelativeOrder()
    {
        var log = new List<string>();
        var schedule = new SimFaultSchedule([
            SimFaultAction.Custom(TimeSpan.FromMilliseconds(20), "later", _ => log.Add("later")),
            SimFaultAction.Custom(TimeSpan.FromMilliseconds(5), "first", _ => log.Add("first")),
            SimFaultAction.Custom(TimeSpan.FromMilliseconds(5), "second", _ => log.Add("second")),
        ]);

        Assert.Equal(3, schedule.Count);
        new SimWorld(1).Run(sim => schedule.ExecuteAsync(sim));
        Assert.Equal(["first", "second", "later"], log);
    }

    [Fact]
    public void FindShortestFailure_ReturnsFewestStepFailingSeedWithTimeline()
    {
        var repro = SimRunner.FindShortestFailure(
            seedCount: 10,
            startSeed: 1,
            scenario: async sim =>
            {
                sim.AddHost("node");
                // Seeds 3, 5, 8 fail after different step counts; seed 5 fails fastest.
                var ticks = sim.Seed switch
                {
                    3 => 10,
                    5 => 2,
                    8 => 6,
                    _ => 0,
                };

                if (ticks > 0)
                {
                    for (var i = 0; i < ticks; i++)
                    {
                        await sim.DelayAsync(TimeSpan.FromMilliseconds(10));
                    }

                    throw new InvalidOperationException($"Failed on seed {sim.Seed}");
                }
            });

        Assert.NotNull(repro);
        Assert.Equal(5UL, repro.Seed);
        Assert.Equal(10, repro.TestedSeeds);
        Assert.Equal(3, repro.FailingSeeds);
        Assert.Contains("Failed on seed 5", repro.Failure.Message, StringComparison.Ordinal);

        var timeline = repro.FormatTimeline();
        Assert.Contains("Seed=5", timeline, StringComparison.Ordinal);
        Assert.Contains("SimRunner.Replay(5UL", timeline, StringComparison.Ordinal);
        Assert.Contains("--- Trace Tail ---", timeline, StringComparison.Ordinal);

        // Returns null when all seeds pass.
        var none = SimRunner.FindShortestFailure(
            seedCount: 5,
            scenario: async sim => await sim.DelayAsync(TimeSpan.FromMilliseconds(1)));
        Assert.Null(none);
    }
}
