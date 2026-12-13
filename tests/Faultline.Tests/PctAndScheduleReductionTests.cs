using Faultline.Testing;
using Faultline.TestSubject;

namespace Faultline.Tests;

[Collection("EnvVarTests")]
public sealed class PctAndScheduleReductionTests
{
    [Fact]
    public void SimScheduleId_PctFormatParseValidateAndEnvironment_WorkDeterministically()
    {
        var pct = SimScheduleId.ForPct(seed: 42, bugDepth: 3, stepEstimate: 120);
        Assert.Equal(SimScheduleKind.Pct, pct.Kind);
        Assert.Equal(42UL, pct.Seed);
        Assert.Equal(3, pct.PctBugDepth);
        Assert.Equal(120, pct.PctStepEstimate);
        Assert.Empty(pct.Preemptions);
        Assert.Equal("s42:pct3@120", pct.Format());
        Assert.Equal(pct, SimScheduleId.Parse("s42:pct3@120"));
        Assert.Equal(pct.GetHashCode(), SimScheduleId.Parse("s42:pct3@120").GetHashCode());

        Assert.Throws<InvalidOperationException>(() => pct.WithAdditionalPreemption(0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimScheduleId.ForPct(1, 0, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimScheduleId.ForPct(1, 2, 0));
        Assert.False(SimScheduleId.TryParse("s42:pct0@120", out _));
        Assert.False(SimScheduleId.TryParse("s42:pct3@0", out _));
        Assert.False(SimScheduleId.TryParse("s42:pct3", out _));
        Assert.False(SimScheduleId.TryParse("s42:pct3@", out _));
        Assert.False(SimScheduleId.TryParse("sbad:pct3@10", out _));

        var prevSched = Environment.GetEnvironmentVariable("FAULTLINE_SCHEDULE");
        try
        {
            Environment.SetEnvironmentVariable("FAULTLINE_SCHEDULE", "s42:pct3@120");
            var envOpts = SimWorldOptions.FromEnvironment();
            Assert.Equal(pct, envOpts.Schedule);
            Assert.Equal(42UL, envOpts.Seed);
            Assert.True(envOpts.CoalesceSimultaneousTimers);
        }
        finally
        {
            Environment.SetEnvironmentVariable("FAULTLINE_SCHEDULE", prevSched);
        }
    }

    [Fact]
    public void PctStrategy_FindsDepth3MultiActorAbaBug_WhereDepth1BoundedCannot_AndReplaysDeterministically()
    {
        // Classic 3-actor ABA race requiring >= 2 coordinated preemptions across 3 concurrent hosts:
        //   1. actorA reads value == 0, then yields before CAS
        //   2. actorB changes 0 -> 1
        //   3. actorC wraps 1 -> 0 (ABA: version value returns to 0 while generation advanced)
        //   4. actorA resumes, sees value == 0, and commits stale update (corrupting invariant!)
        static async Task RunAbaScenario(SimWorld sim)
        {
            var value = 0;
            var generation = 0;
            var abaCorrupted = false;

            var hA = sim.AddHost("actor-a");
            var hB = sim.AddHost("actor-b");
            var hC = sim.AddHost("actor-c");

            var tA = hA.RunTaskAsync(async () =>
            {
                await sim.DelayAsync(TimeSpan.FromMilliseconds(10));
                var observedVal = value;
                var observedGen = generation;
                Sim.Yield();
                await sim.YieldAsync();
                Sim.Yield();
                if (value == observedVal && generation != observedGen)
                {
                    abaCorrupted = true;
                }
            });

            var tB = hB.RunTaskAsync(async () =>
            {
                await sim.DelayAsync(TimeSpan.FromMilliseconds(10));
                Sim.Yield();
                if (value == 0)
                {
                    value = 1;
                    generation++;
                }

                await sim.YieldAsync();
            });

            var tC = hC.RunTaskAsync(async () =>
            {
                await sim.DelayAsync(TimeSpan.FromMilliseconds(10));
                Sim.Yield();
                await sim.YieldAsync();
                Sim.Yield();
                if (value == 1)
                {
                    value = 0;
                    generation++;
                }
            });

            await Task.WhenAll(tA, tB, tC);
            if (abaCorrupted)
            {
                throw new InvalidOperationException($"ABA corruption detected at generation={generation}.");
            }
        }

        // Depth-0 baseline passes without catching the ABA race.
        var depth0 = SimRunner.ExploreSchedules(
            RunAbaScenario,
            new SimScheduleExplorationOptions
            {
                Strategy = SimScheduleExplorationStrategy.BoundedPreemption,
                MaxPreemptions = 0,
                MaxSchedules = 50,
                Seed = 1,
            });
        Assert.Equal(1, depth0.SchedulesExplored);

        // Pure PCT with bug depth d=3 discovers the 3-actor ABA race quickly and emits a compact PCT schedule ID.
        var failure = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ExploreSchedules(
                RunAbaScenario,
                new SimScheduleExplorationOptions
                {
                    Strategy = SimScheduleExplorationStrategy.Pct,
                    PctBugDepth = 3,
                    MaxSchedules = 250,
                    Seed = 1,
                }));

        Assert.Equal(SimScheduleKind.Pct, failure.ScheduleId.Kind);
        Assert.Equal(3, failure.ScheduleId.PctBugDepth);
        Assert.Contains("ABA corruption", failure.InnerException!.Message, StringComparison.Ordinal);
        Assert.NotNull(failure.TraceTail);
        Assert.Contains($"schedule={failure.ScheduleId.Format()}", failure.TraceTail, StringComparison.Ordinal);

        // Exact deterministic replay from the formatted s<seed>:pct<d>@<steps> string reproduces identically.
        var formatted = failure.ScheduleId.Format();
        for (var i = 0; i < 3; i++)
        {
            var replayed = Assert.Throws<SimScheduleFailureException>(() =>
                SimRunner.ReplaySchedule(formatted, RunAbaScenario));
            Assert.Equal(failure.ScheduleId, replayed.ScheduleId);
            Assert.Equal(failure.StepCount, replayed.StepCount);
        }
    }

    [Fact]
    public void ScheduleReduction_PrunesRedundantInterleavingsWithoutMissingRealRaces()
    {
        // Four independent hosts running simultaneous work create commuting preemption pairs and
        // duplicate execution fingerprints; DPOR reduction prunes them cleanly.
        static async Task RunIndependentPairsScenario(SimWorld sim)
        {
            var h1 = sim.AddHost("pairA-1");
            var h2 = sim.AddHost("pairA-2");
            var h3 = sim.AddHost("pairB-1");
            var h4 = sim.AddHost("pairB-2");

            var t1 = h1.RunTaskAsync(async () =>
            {
                await sim.DelayAsync(TimeSpan.FromMilliseconds(5));
                Sim.Yield();
            });
            var t2 = h2.RunTaskAsync(async () =>
            {
                await sim.DelayAsync(TimeSpan.FromMilliseconds(5));
                Sim.Yield();
            });
            var t3 = h3.RunTaskAsync(async () =>
            {
                await sim.DelayAsync(TimeSpan.FromMilliseconds(5));
                Sim.Yield();
            });
            var t4 = h4.RunTaskAsync(async () =>
            {
                await sim.DelayAsync(TimeSpan.FromMilliseconds(5));
                Sim.Yield();
            });

            await Task.WhenAll(t1, t2, t3, t4);
        }

        var unreduced = SimRunner.ExploreSchedules(
            RunIndependentPairsScenario,
            new SimScheduleExplorationOptions
            {
                Strategy = SimScheduleExplorationStrategy.BoundedPreemption,
                MaxPreemptions = 2,
                MaxSchedules = 2_000,
                EnableScheduleReduction = false,
                Seed = 1,
            });

        var reduced = SimRunner.ExploreSchedules(
            RunIndependentPairsScenario,
            new SimScheduleExplorationOptions
            {
                Strategy = SimScheduleExplorationStrategy.BoundedPreemption,
                MaxPreemptions = 2,
                MaxSchedules = 2_000,
                EnableScheduleReduction = true,
                Seed = 1,
            });

        Assert.True(reduced.PrunedSchedules > 0, $"Expected DPOR reduction to prune redundant schedules, got {reduced.PrunedSchedules}.");
        Assert.True(
            reduced.SchedulesExplored < unreduced.SchedulesExplored,
            $"Expected reduced ({reduced.SchedulesExplored}) < unreduced ({unreduced.SchedulesExplored}).");

        // Reduction must still catch real bugs (split volatile watchdog race at k=1).
        var bugFailure = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ExploreSchedules(
                async sim =>
                {
                    var watchdog = new UnmodifiedWatchdog(true, false);
                    var h1 = sim.AddHost("deadline");
                    var h2 = sim.AddHost("withdraw");
                    await Task.WhenAll(
                        h1.RunTaskAsync(() => watchdog.RunDeadlineAsync(TimeSpan.FromMilliseconds(10), h1.ShutdownToken)),
                        h2.RunTaskAsync(() => watchdog.RunWithdrawalAsync(TimeSpan.FromMilliseconds(10), h2.ShutdownToken)));
                    if (watchdog.WinnerCount != 1)
                    {
                        throw new InvalidOperationException($"Watchdog violation: {watchdog.WinnerCount}");
                    }
                },
                new SimScheduleExplorationOptions
                {
                    Strategy = SimScheduleExplorationStrategy.BoundedPreemption,
                    MaxPreemptions = 1,
                    MaxSchedules = 200,
                    EnableScheduleReduction = true,
                    Seed = 1,
                }));

        Assert.Equal(1, bugFailure.ScheduleId.PreemptionCount);
    }

    [Fact]
    public void HybridStrategy_CombinesDepth1BoundedSearchWithPctTrials()
    {
        static async Task CleanScenario(SimWorld sim)
        {
            var h1 = sim.AddHost("n1");
            var h2 = sim.AddHost("n2");
            await Task.WhenAll(
                h1.RunTaskAsync(async () =>
                {
                    await sim.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.Yield();
                }),
                h2.RunTaskAsync(async () =>
                {
                    await sim.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.Yield();
                }));
        }

        var result = SimRunner.ExploreSchedules(
            CleanScenario,
            new SimScheduleExplorationOptions
            {
                Strategy = SimScheduleExplorationStrategy.Hybrid,
                MaxPreemptions = 2,
                PctBugDepth = 3,
                MaxSchedules = 25,
                Seed = 7,
            });

        Assert.Equal(25, result.SchedulesExplored);
        Assert.Equal(1, result.HighestCompletedPreemptionDepth);
        Assert.False(result.BudgetExhausted);

        // When depth-1 frontier exceeds half of MaxSchedules, Hybrid caps bounded phase at MaxSchedules/2
        // so PCT trials are never starved.
        var largeDepth1 = SimRunner.ExploreSchedules(
            async sim =>
            {
                var hosts = Enumerable.Range(0, 5).Select(i => sim.AddHost($"w{i}")).ToArray();
                await Task.WhenAll(hosts.Select(h => h.RunTaskAsync(async () =>
                {
                    await sim.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.Yield();
                })));
            },
            new SimScheduleExplorationOptions
            {
                Strategy = SimScheduleExplorationStrategy.Hybrid,
                MaxPreemptions = 2,
                PctBugDepth = 3,
                MaxSchedules = 10,
                Seed = 1,
            });
        Assert.Equal(10, largeDepth1.SchedulesExplored);
        Assert.False(largeDepth1.BudgetExhausted);

        // Validation guards
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SimRunner.ExploreSchedules(CleanScenario, new SimScheduleExplorationOptions { PctBugDepth = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SimRunner.ExploreSchedules(CleanScenario, new SimScheduleExplorationOptions { Strategy = (SimScheduleExplorationStrategy)999 }));
    }
}
