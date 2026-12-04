using Faultline.Testing;
using Faultline.TestSubject;

namespace Faultline.Tests;

public sealed class SimScheduleExplorationTests
{
    [Fact]
    public void SimScheduleId_FormatsParsesAndValidates()
    {
        var zero = new SimScheduleId(seed: 7);
        Assert.Equal("s7:p0", zero.Format());
        Assert.Equal(zero, SimScheduleId.Parse("s7:p0"));

        var two = zero.WithAdditionalPreemption(3, 1).WithAdditionalPreemption(9, 2);
        Assert.Equal("s7:p2@3=1,9=2", two.Format());
        Assert.Equal(2, two.PreemptionCount);
        Assert.Equal(two, SimScheduleId.Parse("s7:p2@3=1,9=2"));
        Assert.Equal(two.GetHashCode(), SimScheduleId.Parse("s7:p2@3=1,9=2").GetHashCode());

        Assert.False(SimScheduleId.TryParse(null, out _));
        Assert.False(SimScheduleId.TryParse("", out _));
        Assert.False(SimScheduleId.TryParse("x1:p0", out _));
        Assert.False(SimScheduleId.TryParse("s1:p1", out _));
        Assert.False(SimScheduleId.TryParse("s1:p1@", out _));
        Assert.False(SimScheduleId.TryParse("s1:p2@3=1", out _));
        Assert.False(SimScheduleId.TryParse("s1:p1@3=0", out _));
        Assert.False(SimScheduleId.TryParse("s1:p2@5=1,3=1", out _));
        Assert.Throws<FormatException>(() => SimScheduleId.Parse("not-a-schedule"));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SimScheduleId(1, [new SimScheduleDecision(-1, 1)]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SimScheduleId(1, [new SimScheduleDecision(0, 0)]));
        Assert.Throws<ArgumentException>(() => new SimScheduleId(1, [new SimScheduleDecision(2, 1), new SimScheduleDecision(2, 1)]));
    }

    [Fact]
    public void ExploreSchedules_FindsSplitVolatileWatchdogRaceWithoutHandArrangingTiming_AndReplaysDeterministically()
    {
        static async Task RunWatchdogScenario(SimWorld sim, bool useSplitVolatile, bool useVolatileKeyword = false)
        {
            var watchdog = new UnmodifiedWatchdog(useSplitVolatile, useVolatileKeyword);
            var h1 = sim.AddHost("deadline");
            var h2 = sim.AddHost("withdraw");
            var t1 = h1.RunTaskAsync(() => watchdog.RunDeadlineAsync(TimeSpan.FromMilliseconds(10), h1.ShutdownToken));
            var t2 = h2.RunTaskAsync(() => watchdog.RunWithdrawalAsync(TimeSpan.FromMilliseconds(10), h2.ShutdownToken));
            await Task.WhenAll(t1, t2);
            if (watchdog.WinnerCount != 1)
            {
                throw new InvalidOperationException($"Watchdog arbitration violated: {watchdog.WinnerCount} winners.");
            }
        }

        // Fixed Interlocked.CompareExchange implementation passes exhaustive k=2 bounded-preemption search.
        var cleanResult = SimRunner.ExploreSchedules(
            sim => RunWatchdogScenario(sim, useSplitVolatile: false),
            new SimScheduleExplorationOptions { MaxPreemptions = 2, MaxSchedules = 500, Seed = 1 });

        Assert.False(cleanResult.BudgetExhausted);
        Assert.Equal(2, cleanResult.HighestCompletedPreemptionDepth);
        Assert.True(cleanResult.SchedulesExplored >= 2);
        Assert.True(cleanResult.MaxDecisionPointsObserved >= 1);

        // Buggy split Volatile.Read / Volatile.Write mutation is guaranteed to be caught at k=1!
        var failure = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ExploreSchedules(
                sim => RunWatchdogScenario(sim, useSplitVolatile: true),
                new SimScheduleExplorationOptions { MaxPreemptions = 1, MaxSchedules = 500, Seed = 1 }));

        Assert.Equal(1, failure.ScheduleId.PreemptionCount);
        Assert.Equal(1UL, failure.Seed);
        Assert.Contains("SimRunner.ReplaySchedule", failure.Message, StringComparison.Ordinal);
        Assert.NotNull(failure.TraceTail);
        Assert.Contains($"schedule={failure.ScheduleId.Format()}", failure.TraceTail, StringComparison.Ordinal);
        Assert.Contains("preempt", failure.TraceTail, StringComparison.Ordinal);
        Assert.Contains("2 winners", failure.InnerException!.Message, StringComparison.Ordinal);

        // ReplaySchedule reproduces the exact failure deterministically from the string schedule id.
        var scheduleText = failure.ScheduleId.Format();
        for (var i = 0; i < 3; i++)
        {
            var replayEx = Assert.Throws<SimScheduleFailureException>(() =>
                SimRunner.ReplaySchedule(scheduleText, sim => RunWatchdogScenario(sim, useSplitVolatile: true)));
            Assert.Equal(failure.ScheduleId, replayEx.ScheduleId);
            Assert.Equal(failure.StepCount, replayEx.StepCount);
        }

        // Buggy C# `volatile` keyword field split read/write mutation is also caught automatically!
        var keywordFailure = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ExploreSchedules(
                sim => RunWatchdogScenario(sim, useSplitVolatile: false, useVolatileKeyword: true),
                new SimScheduleExplorationOptions { MaxPreemptions = 1, MaxSchedules = 500, Seed = 1 }));

        Assert.Equal(1, keywordFailure.ScheduleId.PreemptionCount);
        Assert.Contains("2 winners", keywordFailure.InnerException!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExploreSchedules_RespectsMaxSchedulesBudgetCapAndReportsHighestCompletedDepth()
    {
        static async Task BranchingScenario(SimWorld sim)
        {
            var tasks = Enumerable.Range(0, 4).Select(i =>
            {
                var h = sim.AddHost($"h{i}");
                return h.RunTaskAsync(async () =>
                {
                    await h.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.Yield();
                    await h.DelayAsync(TimeSpan.FromMilliseconds(5));
                });
            }).ToArray();
            await Task.WhenAll(tasks);
        }

        var capped = SimRunner.ExploreSchedules(
            BranchingScenario,
            new SimScheduleExplorationOptions
            {
                MaxPreemptions = 3,
                MaxSchedules = 5,
                Seed = 1,
                ThrowOnBudgetExhausted = false,
            });

        Assert.True(capped.BudgetExhausted);
        Assert.Equal(5, capped.SchedulesExplored);
        Assert.True(capped.HighestCompletedPreemptionDepth < 3);

        Assert.Throws<InvalidOperationException>(() =>
            SimRunner.ExploreSchedules(
                BranchingScenario,
                new SimScheduleExplorationOptions
                {
                    MaxPreemptions = 3,
                    MaxSchedules = 5,
                    Seed = 1,
                    ThrowOnBudgetExhausted = true,
                }));

        // ReplaySchedule succeeds cleanly on a passing schedule.
        var replayed = SimRunner.ReplaySchedule("s1:p0", BranchingScenario);
        Assert.Equal(new SimScheduleId(1), replayed.ActiveSchedule);
        Assert.NotNull(replayed.Trace);
        Assert.Contains("schedule=s1:p0", replayed.Trace.FormatTail(), StringComparison.Ordinal);
    }
}
