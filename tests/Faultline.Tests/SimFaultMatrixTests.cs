using Faultline.Samples.LeaderElection;
using Faultline.Testing;

namespace Faultline.Tests;

[Collection("EnvVarTests")]
public sealed class SimFaultMatrixTests
{
    [Fact]
    public void BuildCases_GeneratesDeterministicMatrixAcrossAllCategoriesAndHostCounts()
    {
        var customCase = new SimFaultMatrixCase(
            "custom-heal",
            SimFaultCategories.NetworkPartition,
            new SimFaultSchedule([SimFaultAction.HealAll(TimeSpan.FromMilliseconds(25))]));

        var options = new SimFaultMatrixOptions
        {
            Hosts = ["n1", "n2", "n3"],
            Categories = SimFaultCategories.All,
            FaultStartAt = TimeSpan.FromMilliseconds(10),
            FaultDuration = TimeSpan.FromMilliseconds(40),
            CompoundCaseCount = 3,
            MaxFaultsPerCompoundCase = 3,
            Seed = 77,
            AdditionalCases = [customCase],
        };

        var casesA = SimFaultMatrix.BuildCases(options);
        var casesB = SimFaultMatrix.BuildCases(options);
        var casesDifferentSeed = SimFaultMatrix.BuildCases(options with { Seed = 78 });

        var names = casesA.Select(static c => c.Name).ToArray();
        Assert.Equal(names, casesB.Select(static c => c.Name).ToArray());

        // Expected deterministic case set for 3 hosts + All + 3 compound + 1 custom:
        // 1 baseline + 3 crash + 1 rolling-restarts + 3 isolate + 3 partition + 3 asymmetric-split
        // + 1 clock-skew-storm + 1 packet-loss-burst + 3 disk-full + 3 fsync-delay + 3 compound + 1 custom = 26
        Assert.Equal(26, casesA.Count);
        Assert.Contains("baseline", names);
        Assert.Contains("crash:n1", names);
        Assert.Contains("rolling-restarts", names);
        Assert.Contains("isolate:n2", names);
        Assert.Contains("partition:n1-n3", names);
        Assert.Contains("asymmetric-split:n3", names);
        Assert.Contains("clock-skew-storm", names);
        Assert.Contains("packet-loss-burst", names);
        Assert.Contains("disk-full:n1", names);
        Assert.Contains("fsync-delay:n2", names);
        Assert.Contains("compound#1", names);
        Assert.Contains("compound#3", names);
        Assert.Equal("custom-heal", names[^1]);

        // Compound schedules are bit-for-bit identical for the same seed and vary for a different seed.
        for (var i = 0; i < casesA.Count; i++)
        {
            Assert.Equal(casesA[i].Schedule.Count, casesB[i].Schedule.Count);
            for (var j = 0; j < casesA[i].Schedule.Count; j++)
            {
                Assert.Equal(casesA[i].Schedule.Actions[j].At, casesB[i].Schedule.Actions[j].At);
                Assert.Equal(casesA[i].Schedule.Actions[j].Description, casesB[i].Schedule.Actions[j].Description);
            }
        }

        var compoundA = string.Join(";", casesA.Where(static c => c.Category == SimFaultCategories.Compound)
            .SelectMany(static c => c.Schedule.Actions.Select(static a => $"{a.At.Ticks}:{a.Description}")));
        var compoundDiff = string.Join(";", casesDifferentSeed.Where(static c => c.Category == SimFaultCategories.Compound)
            .SelectMany(static c => c.Schedule.Actions.Select(static a => $"{a.At.Ticks}:{a.Description}")));
        Assert.NotEqual(compoundA, compoundDiff);

        // 1-host cluster gracefully skips multi-host network cases.
        var soloCases = SimFaultMatrix.BuildCases(new SimFaultMatrixOptions
        {
            Hosts = ["solo"],
            Categories = SimFaultCategories.All,
            CompoundCaseCount = 2,
        });
        Assert.DoesNotContain(soloCases, static c => c.Category is SimFaultCategories.NetworkPartition
            or SimFaultCategories.AsymmetricSplitBrain
            or SimFaultCategories.PacketLoss);
        Assert.Contains(soloCases, static c => c.Name == "crash:solo");
        Assert.Contains(soloCases, static c => c.Name == "compound#1");

        // 2-host cluster skips redundant pairwise partition (isolate already disconnects the pair).
        var pairCases = SimFaultMatrix.BuildCases(new SimFaultMatrixOptions
        {
            Hosts = ["a", "b"],
            Categories = SimFaultCategories.NetworkPartition,
        });
        Assert.Equal(["isolate:a", "isolate:b"], pairCases.Select(static c => c.Name).ToArray());

        // RestartCrashedHosts = false generates crash-only schedules and omits rolling-restarts.
        var crashOnly = SimFaultMatrix.BuildCases(new SimFaultMatrixOptions
        {
            Hosts = ["n1", "n2"],
            Categories = SimFaultCategories.HostCrash,
            RestartCrashedHosts = false,
        });
        Assert.Equal(["crash:n1", "crash:n2"], crashOnly.Select(static c => c.Name).ToArray());
        Assert.All(crashOnly, static c => Assert.Single(c.Schedule.Actions));

        // Compound-only mode draws from default distributed pool and never schedules duplicate crashes on one host.
        var compoundOnly = SimFaultMatrix.BuildCases(new SimFaultMatrixOptions
        {
            Hosts = ["n1", "n2", "n3"],
            Categories = SimFaultCategories.Compound,
            CompoundCaseCount = 5,
            MaxFaultsPerCompoundCase = 3,
            Seed = 99,
        });
        Assert.Equal(5, compoundOnly.Count);
        foreach (var c in compoundOnly)
        {
            var crashHosts = c.Schedule.Actions
                .Where(static a => a.Description.StartsWith("Crash(", StringComparison.Ordinal))
                .Select(static a => a.Description)
                .ToArray();
            Assert.Equal(crashHosts.Length, crashHosts.Distinct(StringComparer.Ordinal).Count());
        }
    }

    [Fact]
    public void ExploreFaultMatrix_FindsCompoundFaultAndInterleavingBug_ShrinksUnderScheduleId_AndReplaysDeterministically()
    {
        // Bug requires BOTH: (1) disk-full active on n2 at t=25ms, AND (2) t2 winning race over t1 after yield.
        static async Task FaultPlusInterleavingBug(SimWorld sim, SimFaultSchedule faults)
        {
            var n1 = sim.AddHost("n1");
            var n2 = sim.AddHost("n2");
            var faultTask = faults.ExecuteAsync(sim);

            var winner = string.Empty;
            var t1 = n1.RunTaskAsync(async () =>
            {
                await n1.DelayAsync(TimeSpan.FromMilliseconds(25));
                Sim.Yield();
                if (string.IsNullOrEmpty(winner))
                {
                    winner = "n1";
                }
            });

            var t2 = n2.RunTaskAsync(async () =>
            {
                await n2.DelayAsync(TimeSpan.FromMilliseconds(25));
                Sim.Yield();
                if (string.IsNullOrEmpty(winner))
                {
                    winner = "n2";
                }

                if (winner == "n2" && n2.FileSystem.Config.IsDiskFull)
                {
                    throw new InvalidOperationException("Split-order write hit ENOSPC on n2!");
                }
            });

            await Task.WhenAll(t1, t2, faultTask);
        }

        // Custom noisy fault schedule containing irrelevant faults + the triggering SetDiskFull(n2, true).
        var noisySchedule = SimFaultSchedule.Combine(
            SimChaosProfiles.AsymmetricSplitBrain(["n1"], ["n2"], TimeSpan.FromMilliseconds(5), TimeSpan.FromMilliseconds(40)),
            SimChaosProfiles.ClockSkewStorm(["n1", "n2"], TimeSpan.FromMilliseconds(5), TimeSpan.FromMilliseconds(40), TimeSpan.FromMilliseconds(100)),
            SimChaosProfiles.DiskFullBurst("n2", TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(40)));

        var noisyCase = new SimFaultMatrixCase("noisy-disk-race", SimFaultCategories.Compound, noisySchedule);

        var options = new SimFaultMatrixOptions
        {
            Hosts = ["n1", "n2"],
            Categories = SimFaultCategories.Baseline,
            AdditionalCases = [noisyCase],
            Strategy = SimScheduleExplorationStrategy.Hybrid,
            MaxPreemptions = 2,
            PctBugDepth = 3,
            MaxSchedulesPerCase = 20,
            ShrinkOnFailure = true,
            Seed = 1,
        };

        var failure = Assert.Throws<SimFaultMatrixFailureException>(() =>
            SimRunner.ExploreFaultMatrix(FaultPlusInterleavingBug, options));

        Assert.Equal("noisy-disk-race", failure.CaseName);
        Assert.Equal(1, failure.CaseIndex);
        Assert.Equal(SimFaultCategories.Compound, failure.Category);
        Assert.Equal(2, failure.CasesExecuted);
        Assert.True(failure.TotalSchedulesExplored >= 2);
        Assert.Contains("Split-order write hit ENOSPC on n2", failure.InnerException!.Message, StringComparison.Ordinal);
        Assert.Contains("SimRunner.ReplayFaultMatrixCase", failure.Message, StringComparison.Ordinal);
        Assert.Contains("FAULTLINE_FAULT_CASE=\"noisy-disk-race\"", failure.Message, StringComparison.Ordinal);
        Assert.Contains($"FAULTLINE_SCHEDULE=\"{failure.ScheduleId.Format()}\"", failure.Message, StringComparison.Ordinal);
        Assert.NotNull(failure.TraceTail);

        // Schedule-pinned delta debugging shrinks the 10-action noisy schedule down to the 1 causal fault!
        Assert.NotNull(failure.MinimalFaultSchedule);
        Assert.Single(failure.MinimalFaultSchedule.Actions);
        Assert.Equal("SetDiskFull(n2, True)", failure.MinimalFaultSchedule.Actions[0].Description);
        Assert.True(failure.ShrinkAttempts >= 2);

        // Exact deterministic replay via options + caseName + schedule string AND via direct case overload.
        var scheduleText = failure.ScheduleId.Format();
        for (var i = 0; i < 3; i++)
        {
            var replayByName = Assert.Throws<SimFaultMatrixFailureException>(() =>
                SimRunner.ReplayFaultMatrixCase(options, failure.CaseName, scheduleText, FaultPlusInterleavingBug));
            Assert.Equal(failure.ScheduleId, replayByName.ScheduleId);
            Assert.Equal(failure.StepCount, replayByName.StepCount);
            Assert.Equal(failure.CaseName, replayByName.CaseName);
        }

        var replayMinimal = Assert.Throws<SimFaultMatrixFailureException>(() =>
            SimRunner.ReplayFaultMatrixCase(
                new SimFaultMatrixCase("minimal", SimFaultCategories.DiskFull, failure.MinimalFaultSchedule),
                failure.ScheduleId,
                FaultPlusInterleavingBug));
        Assert.Equal(failure.ScheduleId, replayMinimal.ScheduleId);
        Assert.Contains("Split-order write hit ENOSPC on n2", replayMinimal.InnerException!.Message, StringComparison.Ordinal);

        // ShrinkOnFailure = false leaves MinimalFaultSchedule null and ShrinkAttempts 0.
        var unshrunkFailure = Assert.Throws<SimFaultMatrixFailureException>(() =>
            SimRunner.ExploreFaultMatrix(FaultPlusInterleavingBug, options with { ShrinkOnFailure = false }));
        Assert.Null(unshrunkFailure.MinimalFaultSchedule);
        Assert.Equal(0, unshrunkFailure.ShrinkAttempts);
        Assert.Contains("Fault Schedule (", unshrunkFailure.Message, StringComparison.Ordinal);

        // Baseline failure (0 faults) reports empty MinimalFaultSchedule cleanly without running ddmin.
        var baselineFailure = Assert.Throws<SimFaultMatrixFailureException>(() =>
            SimRunner.ExploreFaultMatrix(
                static (sim, faults) => throw new InvalidOperationException("baseline boom"),
                new SimFaultMatrixOptions
                {
                    Categories = SimFaultCategories.Baseline,
                    MaxSchedulesPerCase = 4,
                    ShrinkOnFailure = true,
                }));
        Assert.Equal("baseline", baselineFailure.CaseName);
        Assert.NotNull(baselineFailure.MinimalFaultSchedule);
        Assert.Equal(0, baselineFailure.MinimalFaultSchedule.Count);
        Assert.Equal(0, baselineFailure.ShrinkAttempts);
        Assert.Contains("(none - fails without injected faults)", baselineFailure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExploreFaultMatrix_LeaderElectionCluster_SurvivesHybridMultiHostFaultMatrix()
    {
        string[] names = ["node-a", "node-b", "node-c"];

        var options = new SimFaultMatrixOptions
        {
            Hosts = names,
            Categories = SimFaultCategories.DistributedProtocol,
            FaultStartAt = TimeSpan.FromSeconds(1),
            FaultDuration = TimeSpan.FromMilliseconds(500),
            MaxClockOffset = TimeSpan.FromMilliseconds(150),
            MaxClockDriftPpm = 250.0,
            CompoundCaseCount = 2,
            MaxFaultsPerCompoundCase = 2,
            Strategy = SimScheduleExplorationStrategy.Hybrid,
            MaxPreemptions = 1,
            PctBugDepth = 3,
            MaxSchedulesPerCase = 4,
            Seed = 500,
        };

        var result = SimRunner.ExploreFaultMatrix(
            scenario: async (sim, faults) =>
            {
                var nodes = names.ToDictionary(
                    n => n,
                    n => new ElectionNode(n, names.Where(p => p != n).ToArray()));

                var hosts = names.ToDictionary(
                    n => n,
                    n => sim.AddHost(n, h => nodes[n].RunAsync(h)));

                await sim.AssertProgressAsync(
                    () => nodes.Values.Count(n => n.Role == ElectionRole.Leader) == 1,
                    TimeSpan.FromSeconds(3),
                    "initial leader elected");

                await faults.ExecuteAsync(sim);

                await sim.AssertProgressAsync(
                    () => nodes.Values.Count(n => n.Role == ElectionRole.Leader) == 1,
                    TimeSpan.FromSeconds(5),
                    "single leader recovered after fault matrix case");

                foreach (var h in hosts.Values)
                {
                    h.Crash();
                }
            },
            options);

        Assert.Equal(SimScheduleExplorationStrategy.Hybrid, result.Strategy);
        Assert.Equal(500UL, result.Seed);
        Assert.False(result.BudgetExhausted);
        Assert.Equal(result.TotalCasesConfigured, result.CasesExecuted);
        Assert.Equal(result.CasesExecuted, result.CaseResults.Length);
        Assert.True(result.CasesExecuted >= 15);
        Assert.True(result.TotalSchedulesExplored >= result.CasesExecuted);
        Assert.Contains(result.CaseResults, static r => r.Category == SimFaultCategories.AsymmetricSplitBrain);
        Assert.Contains(result.CaseResults, static r => r.Category == SimFaultCategories.HostCrash);
        Assert.Contains(result.CaseResults, static r => r.Category == SimFaultCategories.ClockSkew);
        Assert.Contains(result.CaseResults, static r => r.Category == SimFaultCategories.Compound);
    }

    [Fact]
    public void ExploreFaultMatrix_RespectsMaxTotalSchedulesBudgetAndAllStrategies()
    {
        static async Task CleanClusterScenario(SimWorld sim, SimFaultSchedule faults)
        {
            var h1 = sim.AddHost("h1", async host => await host.DelayAsync(TimeSpan.FromSeconds(2)));
            var h2 = sim.AddHost("h2", async host => await host.DelayAsync(TimeSpan.FromSeconds(2)));
            await faults.ExecuteAsync(sim);
            await sim.DelayAsync(TimeSpan.FromMilliseconds(5));
            h1.Crash();
            h2.Crash();
        }

        // MaxTotalSchedules caps campaign mid-matrix and reports BudgetExhausted = true.
        var cappedOptions = new SimFaultMatrixOptions
        {
            Hosts = ["h1", "h2"],
            Categories = SimFaultCategories.DistributedProtocol,
            CompoundCaseCount = 2,
            Strategy = SimScheduleExplorationStrategy.Hybrid,
            MaxSchedulesPerCase = 4,
            MaxTotalSchedules = 6,
            ThrowOnBudgetExhausted = false,
            Seed = 1,
        };

        var capped = SimRunner.ExploreFaultMatrix(CleanClusterScenario, cappedOptions);
        Assert.True(capped.BudgetExhausted);
        Assert.True(capped.TotalSchedulesExplored <= 6);
        Assert.True(capped.CasesExecuted < capped.TotalCasesConfigured);

        // ThrowOnBudgetExhausted = true throws when MaxTotalSchedules stops early.
        Assert.Throws<InvalidOperationException>(() =>
            SimRunner.ExploreFaultMatrix(CleanClusterScenario, cappedOptions with { ThrowOnBudgetExhausted = true }));

        // BoundedPreemption and Pct strategies both run cleanly across the matrix.
        foreach (var strategy in new[] { SimScheduleExplorationStrategy.BoundedPreemption, SimScheduleExplorationStrategy.Pct })
        {
            var res = SimRunner.ExploreFaultMatrix(
                CleanClusterScenario,
                new SimFaultMatrixOptions
                {
                    Hosts = ["h1", "h2"],
                    Categories = SimFaultCategories.Baseline | SimFaultCategories.PacketLoss | SimFaultCategories.DiskFull | SimFaultCategories.FsyncDelay,
                    Strategy = strategy,
                    MaxPreemptions = 1,
                    MaxSchedulesPerCase = 3,
                    Seed = 10,
                });

            Assert.Equal(strategy, res.Strategy);
            Assert.False(res.BudgetExhausted);
            Assert.Equal(res.TotalCasesConfigured, res.CasesExecuted);
        }

        // ReplayFaultMatrixCase succeeds cleanly on a passing case and enables tracing.
        var replayed = SimRunner.ReplayFaultMatrixCase(cappedOptions, "baseline", "s1:p0", CleanClusterScenario);
        Assert.NotNull(replayed.Trace);
        Assert.Contains("schedule=s1:p0", replayed.Trace.FormatTail(), StringComparison.Ordinal);

        var directCase = SimFaultMatrix.BuildCases(cappedOptions)[0];
        var directReplayed = SimRunner.ReplayFaultMatrixCase(directCase, "s1:p0", CleanClusterScenario);
        Assert.NotNull(directReplayed.Trace);
    }

    [Fact]
    public void ExploreFaultMatrix_HonorsFaultCaseAndScheduleEnvironmentVariables()
    {
        static async Task SimpleScenario(SimWorld sim, SimFaultSchedule faults)
        {
            sim.AddHost("n1");
            sim.AddHost("n2");
            await faults.ExecuteAsync(sim);
        }

        var options = new SimFaultMatrixOptions
        {
            Hosts = ["n1", "n2"],
            Categories = SimFaultCategories.Baseline | SimFaultCategories.NetworkPartition,
            MaxSchedulesPerCase = 4,
            Seed = 5,
        };

        var prevCase = Environment.GetEnvironmentVariable("FAULTLINE_FAULT_CASE");
        var prevSched = Environment.GetEnvironmentVariable("FAULTLINE_SCHEDULE");
        try
        {
            // 1. FAULTLINE_FAULT_CASE alone explores only the named case.
            Environment.SetEnvironmentVariable("FAULTLINE_FAULT_CASE", "isolate:n2");
            Environment.SetEnvironmentVariable("FAULTLINE_SCHEDULE", null);

            var single = SimRunner.ExploreFaultMatrix(SimpleScenario, options);
            Assert.Equal(1, single.CasesExecuted);
            Assert.Equal("isolate:n2", single.CaseResults[0].CaseName);

            // 2. FAULTLINE_FAULT_CASE + FAULTLINE_SCHEDULE replays that exact cell in 1 schedule.
            Environment.SetEnvironmentVariable("FAULTLINE_SCHEDULE", "s5:p0");
            var exact = SimRunner.ExploreFaultMatrix(SimpleScenario, options);
            Assert.Equal(1, exact.CasesExecuted);
            Assert.Equal(1, exact.TotalSchedulesExplored);
            Assert.Equal("isolate:n2", exact.CaseResults[0].CaseName);

            // 3. FAULTLINE_SCHEDULE alone (without FAULTLINE_FAULT_CASE) replays every case under that schedule (1 schedule/case).
            Environment.SetEnvironmentVariable("FAULTLINE_FAULT_CASE", null);
            Environment.SetEnvironmentVariable("FAULTLINE_SCHEDULE", "s5:p0");
            var allUnderSchedule = SimRunner.ExploreFaultMatrix(SimpleScenario, options);
            Assert.Equal(allUnderSchedule.TotalCasesConfigured, allUnderSchedule.CasesExecuted);
            Assert.Equal(allUnderSchedule.CasesExecuted, allUnderSchedule.TotalSchedulesExplored);
            Assert.All(allUnderSchedule.CaseResults, static r => Assert.Equal(1, r.ScheduleResult.SchedulesExplored));

            // 3b. FAULTLINE_SCHEDULE alone reproduces a failing case with tracing enabled and respects MaxTotalSchedules.
            var failingUnderSchedule = Assert.Throws<SimFaultMatrixFailureException>(() =>
                SimRunner.ExploreFaultMatrix(
                    async (sim, faults) =>
                    {
                        sim.AddHost("n1");
                        sim.AddHost("n2");
                        await faults.ExecuteAsync(sim);
                        if (sim.Network.IsBlocked("n1", "n2"))
                        {
                            throw new InvalidOperationException("blocked under schedule replay");
                        }
                    },
                    new SimFaultMatrixOptions
                    {
                        Hosts = ["n1", "n2"],
                        Categories = SimFaultCategories.Baseline,
                        AdditionalCases = [
                            new SimFaultMatrixCase(
                                "partition-only",
                                SimFaultCategories.NetworkPartition,
                                new SimFaultSchedule([SimFaultAction.Partition(TimeSpan.FromMilliseconds(5), "n1", "n2")])),
                        ],
                        MaxSchedulesPerCase = 8,
                    }));
            Assert.Equal("partition-only", failingUnderSchedule.CaseName);
            Assert.Equal("s5:p0", failingUnderSchedule.ScheduleId.Format());
            Assert.Equal(2, failingUnderSchedule.CasesExecuted);
            Assert.Equal(2, failingUnderSchedule.TotalSchedulesExplored);
            Assert.NotNull(failingUnderSchedule.TraceTail);

            var cappedUnderSchedule = SimRunner.ExploreFaultMatrix(
                SimpleScenario,
                options with { MaxTotalSchedules = 1, ThrowOnBudgetExhausted = false });
            Assert.True(cappedUnderSchedule.BudgetExhausted);
            Assert.Equal(1, cappedUnderSchedule.CasesExecuted);
            Assert.Throws<InvalidOperationException>(() =>
                SimRunner.ExploreFaultMatrix(
                    SimpleScenario,
                    options with { MaxTotalSchedules = 1, ThrowOnBudgetExhausted = true }));

            // 4. Malformed FAULTLINE_SCHEDULE fails fast with FormatException both with and without FAULTLINE_FAULT_CASE.
            Environment.SetEnvironmentVariable("FAULTLINE_FAULT_CASE", null);
            Environment.SetEnvironmentVariable("FAULTLINE_SCHEDULE", "s42:pct3@bad");
            Assert.Throws<FormatException>(() => SimRunner.ExploreFaultMatrix(SimpleScenario, options));

            Environment.SetEnvironmentVariable("FAULTLINE_FAULT_CASE", "isolate:n2");
            Assert.Throws<FormatException>(() => SimRunner.ExploreFaultMatrix(SimpleScenario, options));

            // 5. Unknown FAULTLINE_FAULT_CASE throws descriptive InvalidOperationException.
            Environment.SetEnvironmentVariable("FAULTLINE_FAULT_CASE", "does-not-exist");
            Environment.SetEnvironmentVariable("FAULTLINE_SCHEDULE", null);
            var ex = Assert.Throws<InvalidOperationException>(() =>
                SimRunner.ExploreFaultMatrix(SimpleScenario, options));
            Assert.Contains("does-not-exist", ex.Message, StringComparison.Ordinal);
            Assert.Contains("isolate:n2", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable("FAULTLINE_FAULT_CASE", prevCase);
            Environment.SetEnvironmentVariable("FAULTLINE_SCHEDULE", prevSched);
        }
    }

    [Fact]
    public void ValidationAndEdgeCases_GuardInvalidOptionsAndCaseLookup()
    {
        static Task NoOp(SimWorld sim, SimFaultSchedule faults) => Task.CompletedTask;

        Assert.Throws<ArgumentNullException>(() => SimFaultMatrix.BuildCases(null!));
        Assert.Throws<ArgumentNullException>(() => SimRunner.ExploreFaultMatrix(null!, new SimFaultMatrixOptions { Categories = SimFaultCategories.Baseline }));
        Assert.Throws<ArgumentNullException>(() => SimRunner.ExploreFaultMatrix(NoOp, null!));

        // Zero generated cases.
        Assert.Throws<ArgumentException>(() => SimFaultMatrix.BuildCases(new SimFaultMatrixOptions
        {
            Hosts = [],
            Categories = SimFaultCategories.HostCrash,
        }));

        // Invalid host names / duplicate hosts.
        Assert.Throws<ArgumentException>(() => SimFaultMatrix.BuildCases(new SimFaultMatrixOptions { Hosts = [" "] }));
        Assert.Throws<ArgumentException>(() => SimFaultMatrix.BuildCases(new SimFaultMatrixOptions { Hosts = ["n1", "n1"] }));

        // Invalid numeric / duration / enum options.
        Assert.Throws<ArgumentOutOfRangeException>(() => SimFaultMatrix.BuildCases(new SimFaultMatrixOptions { FaultStartAt = TimeSpan.FromMilliseconds(-1) }));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimFaultMatrix.BuildCases(new SimFaultMatrixOptions { FaultDuration = TimeSpan.Zero }));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimFaultMatrix.BuildCases(new SimFaultMatrixOptions { MaxClockOffset = TimeSpan.FromMilliseconds(-1) }));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimFaultMatrix.BuildCases(new SimFaultMatrixOptions { MaxClockDriftPpm = double.NaN }));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimFaultMatrix.BuildCases(new SimFaultMatrixOptions { MaxClockDriftPpm = double.PositiveInfinity }));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimFaultMatrix.BuildCases(new SimFaultMatrixOptions { PacketDropProbability = 0.0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimFaultMatrix.BuildCases(new SimFaultMatrixOptions { PacketDropProbability = 1.5 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimFaultMatrix.BuildCases(new SimFaultMatrixOptions { FsyncDelay = TimeSpan.Zero }));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimFaultMatrix.BuildCases(new SimFaultMatrixOptions { CompoundCaseCount = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimFaultMatrix.BuildCases(new SimFaultMatrixOptions { MaxFaultsPerCompoundCase = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimFaultMatrix.BuildCases(new SimFaultMatrixOptions { MaxPreemptions = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimFaultMatrix.BuildCases(new SimFaultMatrixOptions { PctBugDepth = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimFaultMatrix.BuildCases(new SimFaultMatrixOptions { MaxSchedulesPerCase = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimFaultMatrix.BuildCases(new SimFaultMatrixOptions { MaxTotalSchedules = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimFaultMatrix.BuildCases(new SimFaultMatrixOptions { Strategy = (SimScheduleExplorationStrategy)99 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimFaultMatrix.BuildCases(new SimFaultMatrixOptions { FaultDuration = TimeSpan.MaxValue }));

        // Duplicate AdditionalCases names & SimFaultMatrixCase guards.
        Assert.Throws<ArgumentException>(() => new SimFaultMatrixCase(" ", SimFaultCategories.Baseline, SimFaultSchedule.Empty));
        Assert.Throws<ArgumentNullException>(() => new SimFaultMatrixCase("ok", SimFaultCategories.Baseline, null!));
        var dupCase = new SimFaultMatrixCase("baseline", SimFaultCategories.Baseline, SimFaultSchedule.Empty);
        Assert.Contains("baseline", dupCase.ToString(), StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => SimFaultMatrix.BuildCases(new SimFaultMatrixOptions
        {
            Categories = SimFaultCategories.Baseline,
            AdditionalCases = [dupCase],
        }));

        // ReplayFaultMatrixCase throws KeyNotFoundException for missing case names.
        Assert.Throws<KeyNotFoundException>(() => SimRunner.ReplayFaultMatrixCase(
            new SimFaultMatrixOptions { Categories = SimFaultCategories.Baseline },
            "missing-case",
            "s1:p0",
            NoOp));
    }

    [Fact]
    public void ExploreFaultMatrix_ShrinkingPreservesCrashRestartPairingAndRejectsMismatchedOrHarnessErrors()
    {
        // Regression 1: Scenario throws InvalidOperationException only after n1 crashes and restarts.
        // ddmin must NOT accept orphaned [Restart(n1)] throwing SimHost.Restart()'s InvalidOperationException.
        static async Task RestartInvariantBug(SimWorld sim, SimFaultSchedule faults)
        {
            var n1Starts = 0;
            var n1 = sim.AddHost("n1", async host =>
            {
                n1Starts++;
                await host.DelayAsync(TimeSpan.FromSeconds(5));
            });
            var n2 = sim.AddHost("n2", async host => await host.DelayAsync(TimeSpan.FromSeconds(5)));

            await faults.ExecuteAsync(sim);
            await sim.DelayAsync(TimeSpan.FromMilliseconds(5));
            if (n1Starts >= 2)
            {
                throw new InvalidOperationException("WAL checksum mismatch after restart");
            }

            n1.Crash();
            n2.Crash();
        }

        var noisyCrashCase = new SimFaultMatrixCase(
            "noisy-restart",
            SimFaultCategories.Compound,
            SimFaultSchedule.Combine(
                new SimFaultSchedule([
                    SimFaultAction.Isolate(TimeSpan.FromMilliseconds(5), "n2"),
                    SimFaultAction.HealAll(TimeSpan.FromMilliseconds(45)),
                ]),
                new SimFaultSchedule([
                    SimFaultAction.Crash(TimeSpan.FromMilliseconds(10), "n1"),
                    SimFaultAction.Restart(TimeSpan.FromMilliseconds(30), "n1"),
                ])));

        var options = new SimFaultMatrixOptions
        {
            Hosts = ["n1", "n2"],
            Categories = SimFaultCategories.Baseline,
            AdditionalCases = [noisyCrashCase],
            MaxSchedulesPerCase = 4,
            ShrinkOnFailure = true,
            Seed = 1,
        };

        var failure = Assert.Throws<SimFaultMatrixFailureException>(() =>
            SimRunner.ExploreFaultMatrix(RestartInvariantBug, options));

        Assert.NotNull(failure.MinimalFaultSchedule);
        Assert.Equal(2, failure.MinimalFaultSchedule.Count);
        Assert.Equal("Crash(n1)", failure.MinimalFaultSchedule.Actions[0].Description);
        Assert.Equal("Restart(n1)", failure.MinimalFaultSchedule.Actions[1].Description);

        // Replaying the shrunk schedule must reproduce the scenario's bug, NOT SimHost.Restart()'s precondition error.
        var minimalReplay = Assert.Throws<SimFaultMatrixFailureException>(() =>
            SimRunner.ReplayFaultMatrixCase(
                new SimFaultMatrixCase("minimal-restart", SimFaultCategories.HostCrash, failure.MinimalFaultSchedule),
                failure.ScheduleId,
                RestartInvariantBug));
        Assert.IsType<InvalidOperationException>(minimalReplay.InnerException);
        Assert.Equal("WAL checksum mismatch after restart", minimalReplay.InnerException!.Message);

        // Regression 2: Host-task failure (SimHostFaultException) must preserve inner exception matching
        // and not collapse onto an unrelated SimHostFaultException inner type when faults are dropped.
        // Here n1 (registered first) faults with KeyNotFoundException after Crash+Restart, while n2
        // faults with IOException under SetDiskFull. Testing [SetDiskFull(n2)] alone throws
        // SimHostFaultException(IOException), which MUST be rejected so shrinking keeps [Crash(n1), Restart(n1)].
        static async Task HostFaultRestartBug(SimWorld sim, SimFaultSchedule faults)
        {
            var n1Starts = 0;
            var n1 = sim.AddHost("n1", async host =>
            {
                n1Starts++;
                if (n1Starts >= 2)
                {
                    throw new KeyNotFoundException("missing checkpoint after restart");
                }

                await host.DelayAsync(TimeSpan.FromSeconds(5));
            });
            var n2 = sim.AddHost("n2", async host =>
            {
                await host.DelayAsync(TimeSpan.FromMilliseconds(20));
                if (host.FileSystem.Config.IsDiskFull)
                {
                    throw new IOException("unrelated disk full on n2");
                }

                await host.DelayAsync(TimeSpan.FromSeconds(5));
            });

            await faults.ExecuteAsync(sim);
            await sim.DelayAsync(TimeSpan.FromMilliseconds(50));
            n1.Crash();
            n2.Crash();
        }

        var hostFaultCase = new SimFaultMatrixCase(
            "host-fault-restart",
            SimFaultCategories.Compound,
            new SimFaultSchedule([
                SimFaultAction.SetDiskFull(TimeSpan.FromMilliseconds(5), "n2", true),
                SimFaultAction.Crash(TimeSpan.FromMilliseconds(10), "n1"),
                SimFaultAction.Restart(TimeSpan.FromMilliseconds(30), "n1"),
            ]));

        var hostFailure = Assert.Throws<SimFaultMatrixFailureException>(() =>
            SimRunner.ExploreFaultMatrix(
                HostFaultRestartBug,
                options with { AdditionalCases = [hostFaultCase] }));

        var originalHostFault = Assert.IsType<SimHostFaultException>(hostFailure.InnerException);
        Assert.IsType<KeyNotFoundException>(originalHostFault.InnerException);
        Assert.NotNull(hostFailure.MinimalFaultSchedule);
        Assert.Equal(2, hostFailure.MinimalFaultSchedule.Count);
        Assert.Equal("Crash(n1)", hostFailure.MinimalFaultSchedule.Actions[0].Description);
        Assert.Equal("Restart(n1)", hostFailure.MinimalFaultSchedule.Actions[1].Description);

        // Conversely, when n2 is registered first so SimHostFaultException wraps IOException,
        // shrinking drops [Crash(n1), Restart(n1)] and keeps only [SetDiskFull(n2, True)].
        static async Task HostFaultDiskFullFirst(SimWorld sim, SimFaultSchedule faults)
        {
            var n2 = sim.AddHost("n2", async host =>
            {
                await host.DelayAsync(TimeSpan.FromMilliseconds(20));
                if (host.FileSystem.Config.IsDiskFull)
                {
                    throw new IOException("disk full on n2");
                }

                await host.DelayAsync(TimeSpan.FromSeconds(5));
            });
            var n1Starts = 0;
            var n1 = sim.AddHost("n1", async host =>
            {
                n1Starts++;
                if (n1Starts >= 2)
                {
                    throw new KeyNotFoundException("unrelated restart fault on n1");
                }

                await host.DelayAsync(TimeSpan.FromSeconds(5));
            });

            await faults.ExecuteAsync(sim);
            await sim.DelayAsync(TimeSpan.FromMilliseconds(50));
            n1.Crash();
            n2.Crash();
        }

        var diskFailure = Assert.Throws<SimFaultMatrixFailureException>(() =>
            SimRunner.ExploreFaultMatrix(
                HostFaultDiskFullFirst,
                options with { AdditionalCases = [hostFaultCase] }));

        var diskHostFault = Assert.IsType<SimHostFaultException>(diskFailure.InnerException);
        Assert.IsType<IOException>(diskHostFault.InnerException);
        Assert.NotNull(diskFailure.MinimalFaultSchedule);
        Assert.Single(diskFailure.MinimalFaultSchedule.Actions);
        Assert.Equal("SetDiskFull(n2, True)", diskFailure.MinimalFaultSchedule.Actions[0].Description);

        // Regression 3: Even a Custom action invoking SimHost.Restart() directly (without SimFaultAction.Restart metadata)
        // must not hijack shrinking onto SimHost.Restart()'s InvalidOperationException.
        var customRestartCase = new SimFaultMatrixCase(
            "custom-restart",
            SimFaultCategories.Compound,
            new SimFaultSchedule([
                SimFaultAction.Custom(TimeSpan.FromMilliseconds(10), "custom-crash-n1", static sim => sim.GetHost("n1").Crash()),
                SimFaultAction.Custom(TimeSpan.FromMilliseconds(30), "custom-restart-n1", static sim => sim.GetHost("n1").Restart()),
            ]));

        var customFailure = Assert.Throws<SimFaultMatrixFailureException>(() =>
            SimRunner.ExploreFaultMatrix(
                RestartInvariantBug,
                options with { AdditionalCases = [customRestartCase] }));

        Assert.NotNull(customFailure.MinimalFaultSchedule);
        Assert.Equal(2, customFailure.MinimalFaultSchedule.Count);
        Assert.Equal("custom-crash-n1", customFailure.MinimalFaultSchedule.Actions[0].Description);
        Assert.Equal("custom-restart-n1", customFailure.MinimalFaultSchedule.Actions[1].Description);
    }
}
