using System.Net;
using System.Text;
using Faultline.Testing;
using Faultline.TestSubject;

namespace Faultline.Tests;

public sealed class SimPctAndDporTests
{
    [Fact]
    public void Pct_CatchesSplitVolatileAndVolatileKeywordWatchdogRaces_AndReplaysDeterministically()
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

        // Clean Interlocked implementation passes PCT trials cleanly.
        var clean = SimRunner.ExploreSchedules(
            sim => RunWatchdogScenario(sim, useSplitVolatile: false),
            new SimScheduleExplorationOptions
            {
                Strategy = SimScheduleSearchStrategy.ProbabilisticConcurrencyTesting,
                PriorityChangeDepth = 2,
                MaxSchedules = 40,
                Seed = 1,
            });

        Assert.Equal(SimScheduleSearchStrategy.ProbabilisticConcurrencyTesting, clean.Strategy);
        Assert.Equal(SimScheduleReductionMode.None, clean.Reduction);
        Assert.Equal(40, clean.SchedulesExplored);
        Assert.Equal(40, clean.PctTrialsExecuted);
        Assert.Equal(2, clean.PriorityChangeDepth);
        Assert.Equal(-1, clean.HighestCompletedPreemptionDepth);
        Assert.False(clean.BudgetExhausted);
        Assert.True(clean.MaxDecisionPointsObserved >= 1);

        // Split Volatile.Read / Volatile.Write bug is caught by PCT and replays deterministically via ScheduleId.
        var splitFailure = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ExploreSchedules(
                sim => RunWatchdogScenario(sim, useSplitVolatile: true),
                new SimScheduleExplorationOptions
                {
                    Strategy = SimScheduleSearchStrategy.ProbabilisticConcurrencyTesting,
                    PriorityChangeDepth = 2,
                    MaxSchedules = 100,
                    Seed = 1,
                }));

        Assert.Contains("2 winners", splitFailure.InnerException!.Message, StringComparison.Ordinal);
        Assert.NotNull(splitFailure.TraceTail);
        Assert.Contains($"schedule={splitFailure.ScheduleId.Format()}", splitFailure.TraceTail, StringComparison.Ordinal);

        var scheduleText = splitFailure.ScheduleId.Format();
        for (var i = 0; i < 3; i++)
        {
            var replayed = Assert.Throws<SimScheduleFailureException>(() =>
                SimRunner.ReplaySchedule(scheduleText, sim => RunWatchdogScenario(sim, useSplitVolatile: true)));
            Assert.Equal(splitFailure.ScheduleId, replayed.ScheduleId);
            Assert.Equal(splitFailure.StepCount, replayed.StepCount);
        }

        // C# `volatile` keyword split read/write race is also caught by PCT.
        var keywordFailure = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ExploreSchedules(
                sim => RunWatchdogScenario(sim, useSplitVolatile: false, useVolatileKeyword: true),
                new SimScheduleExplorationOptions
                {
                    Strategy = SimScheduleSearchStrategy.ProbabilisticConcurrencyTesting,
                    PriorityChangeDepth = 2,
                    MaxSchedules = 100,
                    Seed = 1,
                }));

        Assert.Contains("2 winners", keywordFailure.InnerException!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PctAndHybrid_FindDeepBugInLargeStateSpaceWhereBoundedSearchHitsMaxSchedules()
    {
        // 3 noise hosts + 3 racing actors requiring a depth-3 nested preemption
        // (all 3 actors simultaneously inside their critical section: inFlight == 3).
        // Impossible at k=1; exhaustive k=2 with budget 40 hits MaxSchedules; PCT(d=3) and Hybrid catch it!
        static async Task DeepThreeWayBugScenario(SimWorld sim)
        {
            var inFlight = 0;
            var maxInFlight = 0;
            var tasks = new List<Task>();

            for (var n = 0; n < 2; n++)
            {
                var noiseHost = sim.AddHost($"noise-{n}");
                tasks.Add(noiseHost.RunTaskAsync(async () =>
                {
                    await noiseHost.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.Yield();
                    await noiseHost.DelayAsync(TimeSpan.FromMilliseconds(5));
                }));
            }

            for (var a = 0; a < 3; a++)
            {
                var actorHost = sim.AddHost($"actor-{a}");
                tasks.Add(actorHost.RunTaskAsync(async () =>
                {
                    await actorHost.DelayAsync(TimeSpan.FromMilliseconds(5));
                    inFlight++;
                    if (inFlight > maxInFlight)
                    {
                        maxInFlight = inFlight;
                    }

                    Sim.Yield();
                    inFlight--;
                }));
            }

            await Task.WhenAll(tasks);

            if (maxInFlight >= 3)
            {
                throw new InvalidOperationException($"Deep 3-way concurrent overlap detected: maxInFlight={maxInFlight}");
            }
        }

        // Exhaustive k=2 with budget 40 hits MaxSchedules before reaching the 3-way nested preemption.
        var bounded = SimRunner.ExploreSchedules(
            DeepThreeWayBugScenario,
            new SimScheduleExplorationOptions
            {
                Strategy = SimScheduleSearchStrategy.PreemptionBounded,
                MaxPreemptions = 2,
                MaxSchedules = 40,
                Seed = 1,
            });

        Assert.True(bounded.BudgetExhausted);
        Assert.Equal(40, bounded.SchedulesExplored);

        // PCT(d=3) explores deep priority inversions and catches the bug with a replayable ScheduleId.
        var pctFailure = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ExploreSchedules(
                DeepThreeWayBugScenario,
                new SimScheduleExplorationOptions
                {
                    Strategy = SimScheduleSearchStrategy.ProbabilisticConcurrencyTesting,
                    PriorityChangeDepth = 3,
                    MaxSchedules = 400,
                    Seed = 1,
                }));

        Assert.Contains("maxInFlight=3", pctFailure.InnerException!.Message, StringComparison.Ordinal);

        // ReplaySchedule reproduces the exact failing schedule from PCT.
        var replayed = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ReplaySchedule(pctFailure.ScheduleId, DeepThreeWayBugScenario));
        Assert.Equal(pctFailure.ScheduleId, replayed.ScheduleId);
        Assert.Equal(pctFailure.StepCount, replayed.StepCount);

        // Hybrid switches to PCT after hitting its bounded share and catches the same bug.
        var hybridFailure = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ExploreSchedules(
                DeepThreeWayBugScenario,
                new SimScheduleExplorationOptions
                {
                    Strategy = SimScheduleSearchStrategy.Hybrid,
                    MaxPreemptions = 2,
                    MaxSchedules = 800,
                    HybridBoundedShare = 0.05,
                    PriorityChangeDepth = 3,
                    Seed = 1,
                }));

        Assert.Contains("maxInFlight=3", hybridFailure.InnerException!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Pct_DirectSimWorldExecution_IsDeterministic_SupportsDepthOneAndHighDepth()
    {
        static async Task<string> MultiHostOrderScenario(SimWorld sim)
        {
            var order = new List<string>();
            var hosts = Enumerable.Range(0, 4).Select(i => sim.AddHost($"h{i}")).ToArray();
            var tasks = hosts.Select(h => h.RunTaskAsync(async () =>
            {
                await h.DelayAsync(TimeSpan.FromMilliseconds(5));
                order.Add($"{h.Name}:1");
                Sim.Yield();
                order.Add($"{h.Name}:2");
            })).ToArray();
            await Task.WhenAll(tasks);
            return string.Join("|", order);
        }

        // Depth 1 (0 priority-change points) and high depth (PriorityChangeDepth > EstimatedDecisionPoints)
        // both execute deterministically and produce replayable ExecutedSchedule IDs.
        foreach (var (depth, est) in new[] { (1, 16), (10, 4) })
        {
            var pct = new SimPctOptions
            {
                PriorityChangeDepth = depth,
                EstimatedDecisionPoints = est,
                ScheduleSeed = 42,
            };

            var world1 = new SimWorld(new SimWorldOptions
            {
                Seed = 7,
                Pct = pct,
                CoalesceSimultaneousTimers = true,
                EnableTracing = true,
            });
            var result1 = world1.Run(MultiHostOrderScenario);

            var world2 = new SimWorld(new SimWorldOptions
            {
                Seed = 7,
                Pct = pct,
                CoalesceSimultaneousTimers = true,
                EnableTracing = true,
            });
            var result2 = world2.Run(MultiHostOrderScenario);

            Assert.Null(world1.ActiveSchedule);
            Assert.NotNull(world1.ExecutedSchedule);
            Assert.Equal(result1, result2);
            Assert.Equal(world1.ExecutedSchedule, world2.ExecutedSchedule);
            Assert.Contains($"pct depth={depth}", world1.Trace!.FormatTail(), StringComparison.Ordinal);

            // Replaying ExecutedSchedule via standard SimScheduleController yields identical result and step count.
            var replayWorld = new SimWorld(new SimWorldOptions
            {
                Seed = 7,
                Schedule = world1.ExecutedSchedule,
                CoalesceSimultaneousTimers = true,
            });
            var replayResult = replayWorld.Run(MultiHostOrderScenario);
            Assert.Equal(result1, replayResult);
            Assert.Equal(world1.StepCount, replayWorld.StepCount);
        }
    }

    [Fact]
    public void Dpor_CollapsesIndependentMultiHostStateSpace_AndStillCatchesWatchdogRace()
    {
        // 5 completely independent hosts: DPOR reduces exhaustive k=2 from dozens of schedules to 1.
        static async Task IndependentHostsScenario(SimWorld sim)
        {
            var tasks = Enumerable.Range(0, 5).Select(i =>
            {
                var h = sim.AddHost($"ind-{i}");
                return h.RunTaskAsync(async () =>
                {
                    await h.DelayAsync(TimeSpan.FromMilliseconds(5));
                    await h.DelayAsync(TimeSpan.FromMilliseconds(5));
                });
            }).ToArray();
            await Task.WhenAll(tasks);
        }

        var exhaustive = SimRunner.ExploreSchedules(
            IndependentHostsScenario,
            new SimScheduleExplorationOptions
            {
                MaxPreemptions = 2,
                MaxSchedules = 500,
                Reduction = SimScheduleReductionMode.None,
            });

        var dpor = SimRunner.ExploreSchedules(
            IndependentHostsScenario,
            new SimScheduleExplorationOptions
            {
                MaxPreemptions = 2,
                MaxSchedules = 500,
                Reduction = SimScheduleReductionMode.DynamicPartialOrder,
            });

        Assert.True(exhaustive.SchedulesExplored > 20, $"Expected >20 exhaustive schedules, got {exhaustive.SchedulesExplored}");
        Assert.Equal(1, dpor.SchedulesExplored);
        Assert.True(dpor.PrunedBranches > 0);
        Assert.False(dpor.BudgetExhausted);
        Assert.Equal(2, dpor.HighestCompletedPreemptionDepth);
        Assert.Equal(SimScheduleReductionMode.DynamicPartialOrder, dpor.Reduction);

        // 4 independent noise hosts + 2 hosts racing on UnmodifiedWatchdog (split volatile):
        // Naive search hits MaxSchedules=60 (exploring ~93 schedules), while DPOR prunes all T=0ms noise
        // interleavings and catches the race well within 60 schedules!
        static async Task NoisyWatchdogScenario(SimWorld sim)
        {
            var tasks = new List<Task>();
            for (var i = 0; i < 4; i++)
            {
                var noise = sim.AddHost($"bg-{i}");
                tasks.Add(noise.RunTaskAsync(async () =>
                {
                    await noise.DelayAsync(TimeSpan.FromMilliseconds(10));
                    await noise.DelayAsync(TimeSpan.FromMilliseconds(10));
                }));
            }

            var watchdog = new UnmodifiedWatchdog(true);
            var h1 = sim.AddHost("deadline");
            var h2 = sim.AddHost("withdraw");
            tasks.Add(h1.RunTaskAsync(() => watchdog.RunDeadlineAsync(TimeSpan.FromMilliseconds(10), h1.ShutdownToken)));
            tasks.Add(h2.RunTaskAsync(() => watchdog.RunWithdrawalAsync(TimeSpan.FromMilliseconds(10), h2.ShutdownToken)));

            await Task.WhenAll(tasks);
            if (watchdog.WinnerCount != 1)
            {
                throw new InvalidOperationException($"Watchdog violated: {watchdog.WinnerCount} winners.");
            }
        }

        var naiveExhausted = SimRunner.ExploreSchedules(
            NoisyWatchdogScenario,
            new SimScheduleExplorationOptions
            {
                MaxPreemptions = 1,
                MaxSchedules = 60,
                Reduction = SimScheduleReductionMode.None,
            });
        Assert.True(naiveExhausted.BudgetExhausted);

        var dporFailure = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ExploreSchedules(
                NoisyWatchdogScenario,
                new SimScheduleExplorationOptions
                {
                    MaxPreemptions = 1,
                    MaxSchedules = 60,
                    Reduction = SimScheduleReductionMode.DynamicPartialOrder,
                }));

        Assert.Contains("2 winners", dporFailure.InnerException!.Message, StringComparison.Ordinal);
        Assert.True(dporFailure.SchedulesExplored <= 60);
    }

    [Fact]
    public void DporWithSleepSets_ExploresExactMazurkiewiczEquivalenceClasses_AndCommutesReadRead()
    {
        // 3 hosts A, B, C: A conflicts with B (resource "ab") and C (resource "ac"), while B and C are independent.
        // Out of 3! = 6 permutations, there are exactly 4 Mazurkiewicz equivalence classes:
        // [A,B,C] (~[A,C,B]), [B,A,C], [C,A,B], and [B,C,A] (~[C,B,A]).
        var observedOrders = new List<string>();

        Task ThreeHostDiamondScenario(SimWorld sim)
        {
            return RunAsync(sim);

            async Task RunAsync(SimWorld world)
            {
                var order = new List<string>();
                var hA = world.AddHost("A");
                var hB = world.AddHost("B");
                var hC = world.AddHost("C");

                var tA = hA.RunTaskAsync(async () =>
                {
                    await hA.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.RecordSharedAccess("ab", isWrite: true);
                    Sim.RecordSharedAccess("ac", isWrite: true);
                    order.Add("A");
                });
                var tB = hB.RunTaskAsync(async () =>
                {
                    await hB.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.RecordSharedAccess("ab", isWrite: true);
                    order.Add("B");
                });
                var tC = hC.RunTaskAsync(async () =>
                {
                    await hC.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.RecordSharedAccess("ac", isWrite: true);
                    order.Add("C");
                });

                await Task.WhenAll(tA, tB, tC);
                observedOrders.Add(string.Join(",", order));
            }
        }

        var dporResult = SimRunner.ExploreSchedules(
            ThreeHostDiamondScenario,
            new SimScheduleExplorationOptions
            {
                MaxPreemptions = 2,
                MaxSchedules = 100,
                Reduction = SimScheduleReductionMode.DynamicPartialOrder,
            });

        Assert.False(dporResult.BudgetExhausted);
        Assert.Equal(4, dporResult.SchedulesExplored);
        Assert.Equal(4, observedOrders.Count);
        Assert.Contains("A,B,C", observedOrders);
        Assert.Contains("B,A,C", observedOrders);
        Assert.Contains("C,A,B", observedOrders);
        Assert.Contains("B,C,A", observedOrders);
        Assert.DoesNotContain("A,C,B", observedOrders);
        Assert.DoesNotContain("C,B,A", observedOrders);
        Assert.True(dporResult.PrunedBranches >= 2);

        // Read-Read accesses on the same named resource commute and are pruned to 1 schedule.
        static async Task ReadReadScenario(SimWorld sim)
        {
            var h1 = sim.AddHost("r1");
            var h2 = sim.AddHost("r2");
            var t1 = h1.RunTaskAsync(async () =>
            {
                await h1.DelayAsync(TimeSpan.FromMilliseconds(5));
                Sim.RecordSharedAccess("readonly-config", isWrite: false);
            });
            var t2 = h2.RunTaskAsync(async () =>
            {
                await h2.DelayAsync(TimeSpan.FromMilliseconds(5));
                Sim.RecordSharedAccess("readonly-config", isWrite: false);
            });
            await Task.WhenAll(t1, t2);
        }

        var readReadResult = SimRunner.ExploreSchedules(
            ReadReadScenario,
            new SimScheduleExplorationOptions
            {
                MaxPreemptions = 1,
                MaxSchedules = 50,
                Reduction = SimScheduleReductionMode.DynamicPartialOrder,
            });

        Assert.Equal(1, readReadResult.SchedulesExplored);
        Assert.True(readReadResult.PrunedBranches >= 1);
    }

    [Fact]
    public void Dpor_TracksNetworkStorageSemaphoreAndHostCrashDependencies()
    {
        // 1. TCP Listener/Stream race across distinct hosts: DPOR explores both arrival orders.
        var tcpFirstArrivals = new HashSet<string>(StringComparer.Ordinal);
        SimRunner.ExploreSchedules(
            async sim =>
            {
                sim.Network.DefaultLink.MinLatency = TimeSpan.FromMilliseconds(1);
                sim.Network.DefaultLink.MaxLatency = TimeSpan.FromMilliseconds(1);
                var server = sim.AddHost("server");
                using var listener = server.Listen(8080);
                var serverTask = server.RunTaskAsync(async () =>
                {
                    using var s1 = await listener.AcceptAsync();
                    using var s2 = await listener.AcceptAsync();
                    tcpFirstArrivals.Add(s1.RemoteHostName);
                });

                var c1 = sim.AddHost("c1");
                var c2 = sim.AddHost("c2");
                var t1 = c1.RunTaskAsync(async () =>
                {
                    await c1.DelayAsync(TimeSpan.FromMilliseconds(5));
                    using var stream = await c1.ConnectAsync("server", 8080);
                    await stream.WriteAsync(Encoding.UTF8.GetBytes("hi"));
                });
                var t2 = c2.RunTaskAsync(async () =>
                {
                    await c2.DelayAsync(TimeSpan.FromMilliseconds(5));
                    using var stream = await c2.ConnectAsync("server", 8080);
                    await stream.WriteAsync(Encoding.UTF8.GetBytes("hi"));
                });

                await Task.WhenAll(serverTask, t1, t2);
            },
            new SimScheduleExplorationOptions
            {
                MaxPreemptions = 2,
                MaxSchedules = 100,
                Reduction = SimScheduleReductionMode.DynamicPartialOrder,
            });

        Assert.Contains("c1", tcpFirstArrivals);
        Assert.Contains("c2", tcpFirstArrivals);

        // 2. UDP datagram race across distinct hosts: DPOR explores both arrival orders.
        var udpFirstSenders = new HashSet<string>(StringComparer.Ordinal);
        SimRunner.ExploreSchedules(
            async sim =>
            {
                sim.Network.DefaultLink.MinLatency = TimeSpan.FromMilliseconds(1);
                sim.Network.DefaultLink.MaxLatency = TimeSpan.FromMilliseconds(1);
                var receiver = sim.AddHost("recv");
                using var rx = receiver.BindUdp(9000);
                rx.JoinMulticastGroup(IPAddress.Parse("239.0.0.1"));
                var rxTask = receiver.RunTaskAsync(async () =>
                {
                    var d1 = await rx.ReceiveFromAsync();
                    var d2 = await rx.ReceiveFromAsync();
                    udpFirstSenders.Add(d1.FromHost);
                });

                var s1 = sim.AddHost("s1");
                var s2 = sim.AddHost("s2");
                using var u1 = s1.BindUdp(9001);
                using var u2 = s2.BindUdp(9002);
                var t1 = s1.RunTaskAsync(async () =>
                {
                    await s1.DelayAsync(TimeSpan.FromMilliseconds(5));
                    await u1.SendToAsync("recv", 9000, new byte[] { 1 });
                });
                var t2 = s2.RunTaskAsync(async () =>
                {
                    await s2.DelayAsync(TimeSpan.FromMilliseconds(5));
                    await u2.SendToAsync("239.0.0.1", 9000, new byte[] { 2 });
                });

                await Task.WhenAll(rxTask, t1, t2);
            },
            new SimScheduleExplorationOptions
            {
                MaxPreemptions = 2,
                MaxSchedules = 100,
                Reduction = SimScheduleReductionMode.DynamicPartialOrder,
            });

        Assert.Contains("s1", udpFirstSenders);
        Assert.Contains("s2", udpFirstSenders);

        // 3. SimFileSystem same-file vs distinct-file under Aggressive mode.
        var sameFileWinners = new HashSet<string>(StringComparer.Ordinal);
        SimRunner.ExploreSchedules(
            async sim =>
            {
                var h = sim.AddHost("fs-host");
                h.FileSystem.Config.MinLatency = TimeSpan.FromMilliseconds(1);
                h.FileSystem.Config.MaxLatency = TimeSpan.FromMilliseconds(1);
                var t1 = h.RunTaskAsync(async () =>
                {
                    await h.DelayAsync(TimeSpan.FromMilliseconds(5));
                    await h.FileSystem.WriteAllTextAsync("shared.txt", "first", flush: true);
                });
                var t2 = h.RunTaskAsync(async () =>
                {
                    await h.DelayAsync(TimeSpan.FromMilliseconds(5));
                    await h.FileSystem.WriteAllTextAsync("shared.txt", "second", flush: true);
                });
                await Task.WhenAll(t1, t2);
                sameFileWinners.Add(await h.FileSystem.ReadAllTextAsync("shared.txt"));
            },
            new SimScheduleExplorationOptions
            {
                MaxPreemptions = 2,
                MaxSchedules = 100,
                Reduction = SimScheduleReductionMode.Aggressive,
            });

        Assert.Contains("first", sameFileWinners);
        Assert.Contains("second", sameFileWinners);

        // Distinct files on same host under Aggressive mode commute and are pruned!
        var distinctFiles = SimRunner.ExploreSchedules(
            async sim =>
            {
                var h = sim.AddHost("fs-host");
                h.FileSystem.Config.MinLatency = TimeSpan.FromMilliseconds(1);
                h.FileSystem.Config.MaxLatency = TimeSpan.FromMilliseconds(1);
                var t1 = h.RunTaskAsync(async () =>
                {
                    await h.DelayAsync(TimeSpan.FromMilliseconds(5));
                    await h.FileSystem.WriteAllTextAsync("a.txt", "1", flush: true);
                });
                var t2 = h.RunTaskAsync(async () =>
                {
                    await h.DelayAsync(TimeSpan.FromMilliseconds(5));
                    await h.FileSystem.WriteAllTextAsync("b.txt", "2", flush: true);
                });
                await Task.WhenAll(t1, t2);
            },
            new SimScheduleExplorationOptions
            {
                MaxPreemptions = 2,
                MaxSchedules = 100,
                Reduction = SimScheduleReductionMode.Aggressive,
            });

        Assert.True(distinctFiles.PrunedBranches > 0);

        // 4. Same-host uninstrumented shared state is protected by DynamicPartialOrder (conservative)
        //    and also protected under Aggressive when SemaphoreSlim or RecordSharedAccess is used.
        static async Task SameHostUninstrumentedRace(SimWorld sim)
        {
            var shared = 0;
            var h = sim.AddHost("single");
            var t1 = h.RunTaskAsync(async () =>
            {
                await h.DelayAsync(TimeSpan.FromMilliseconds(5));
                shared = 1;
            });
            var t2 = h.RunTaskAsync(async () =>
            {
                await h.DelayAsync(TimeSpan.FromMilliseconds(5));
                shared = 2;
            });
            await Task.WhenAll(t1, t2);
            if (shared == 1)
            {
                throw new InvalidOperationException("Observed t2-then-t1 overwrite!");
            }
        }

        var sameHostFailure = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ExploreSchedules(
                SameHostUninstrumentedRace,
                new SimScheduleExplorationOptions
                {
                    MaxPreemptions = 1,
                    MaxSchedules = 50,
                    Reduction = SimScheduleReductionMode.DynamicPartialOrder,
                }));

        Assert.Contains("t2-then-t1", sameHostFailure.InnerException!.Message, StringComparison.Ordinal);

        // 5. SemaphoreSlim contention under Aggressive mode explores both acquisition orders.
        var semFirstAcquire = new HashSet<string>(StringComparer.Ordinal);
        SimRunner.ExploreSchedules(
            async sim =>
            {
                string? first = null;
                using var sem = new SemaphoreSlim(1, 1);
                var h = sim.AddHost("sem-host");
                var t1 = h.RunTaskAsync(async () =>
                {
                    await h.DelayAsync(TimeSpan.FromMilliseconds(5));
                    await Faultline.Interception.SimTimeHooks.WaitAsync(sem, CancellationToken.None);
                    first ??= "t1";
                    Faultline.Interception.SimTimeHooks.Release(sem);
                });
                var t2 = h.RunTaskAsync(async () =>
                {
                    await h.DelayAsync(TimeSpan.FromMilliseconds(5));
                    await Faultline.Interception.SimTimeHooks.WaitAsync(sem, CancellationToken.None);
                    first ??= "t2";
                    Faultline.Interception.SimTimeHooks.Release(sem);
                });
                await Task.WhenAll(t1, t2);
                semFirstAcquire.Add(first!);
            },
            new SimScheduleExplorationOptions
            {
                MaxPreemptions = 1,
                MaxSchedules = 50,
                Reduction = SimScheduleReductionMode.Aggressive,
            });

        Assert.Contains("t1", semFirstAcquire);
        Assert.Contains("t2", semFirstAcquire);

        // 6. Host crash dependency: crashing a host conflicts with tasks running on that host.
        var crashedBeforeWork = false;
        var workedBeforeCrash = false;
        SimRunner.ExploreSchedules(
            async sim =>
            {
                var worked = false;
                var worker = sim.AddHost("worker");
                var killer = sim.AddHost("killer");

                var wTask = worker.RunTaskAsync(async () =>
                {
                    await worker.DelayAsync(TimeSpan.FromMilliseconds(5));
                    worked = true;
                });
                var kTask = killer.RunTaskAsync(async () =>
                {
                    await killer.DelayAsync(TimeSpan.FromMilliseconds(5));
                    worker.Crash();
                });

                await kTask;
                await sim.DelayAsync(TimeSpan.FromMilliseconds(1));

                if (worked)
                {
                    workedBeforeCrash = true;
                }
                else
                {
                    crashedBeforeWork = true;
                }
            },
            new SimScheduleExplorationOptions
            {
                MaxPreemptions = 1,
                MaxSchedules = 50,
                Reduction = SimScheduleReductionMode.DynamicPartialOrder,
                BaseOptions = new SimWorldOptions { FailOnHostFault = false },
            });

        Assert.True(workedBeforeCrash);
        Assert.True(crashedBeforeWork);
    }

    [Fact]
    public void Hybrid_CompletesExhaustivelyOnSmallScenarios_AndFallsBackToPctOnLargeScenarios()
    {
        // Small reducible scenario: completes exhaustively with 0 PCT trials.
        static async Task SmallScenario(SimWorld sim)
        {
            var h1 = sim.AddHost("h1");
            var h2 = sim.AddHost("h2");
            await Task.WhenAll(
                h1.RunTaskAsync(() => h1.DelayAsync(TimeSpan.FromMilliseconds(5))),
                h2.RunTaskAsync(() => h2.DelayAsync(TimeSpan.FromMilliseconds(5))));
        }

        var small = SimRunner.ExploreSchedules(
            SmallScenario,
            new SimScheduleExplorationOptions
            {
                Strategy = SimScheduleSearchStrategy.Hybrid,
                Reduction = SimScheduleReductionMode.DynamicPartialOrder,
                MaxPreemptions = 2,
                MaxSchedules = 50,
            });

        Assert.Equal(SimScheduleSearchStrategy.Hybrid, small.Strategy);
        Assert.False(small.BudgetExhausted);
        Assert.Equal(0, small.PctTrialsExecuted);
        Assert.Equal(0, small.PriorityChangeDepth);
        Assert.Equal(2, small.HighestCompletedPreemptionDepth);

        // Large branching scenario with Reduction=None: bounded phase hits share, PCT completes remaining budget.
        static async Task LargeScenario(SimWorld sim)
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

        var large = SimRunner.ExploreSchedules(
            LargeScenario,
            new SimScheduleExplorationOptions
            {
                Strategy = SimScheduleSearchStrategy.Hybrid,
                MaxPreemptions = 3,
                MaxSchedules = 10,
                HybridBoundedShare = 0.4,
                PriorityChangeDepth = 3,
                ThrowOnBudgetExhausted = false,
            });

        Assert.Equal(SimScheduleSearchStrategy.Hybrid, large.Strategy);
        Assert.True(large.BudgetExhausted);
        Assert.Equal(10, large.SchedulesExplored);
        Assert.Equal(6, large.PctTrialsExecuted);
        Assert.Equal(3, large.PriorityChangeDepth);

        // Hybrid with ThrowOnBudgetExhausted=true throws after running fallback if bounded didn't finish.
        Assert.Throws<InvalidOperationException>(() =>
            SimRunner.ExploreSchedules(
                LargeScenario,
                new SimScheduleExplorationOptions
                {
                    Strategy = SimScheduleSearchStrategy.Hybrid,
                    MaxPreemptions = 3,
                    MaxSchedules = 10,
                    HybridBoundedShare = 0.4,
                    ThrowOnBudgetExhausted = true,
                }));

        // Hybrid with MaxSchedules=1 gracefully allocates 1 to bounded phase and 0 to PCT.
        var singleBudget = SimRunner.ExploreSchedules(
            LargeScenario,
            new SimScheduleExplorationOptions
            {
                Strategy = SimScheduleSearchStrategy.Hybrid,
                MaxPreemptions = 2,
                MaxSchedules = 1,
            });

        Assert.Equal(1, singleBudget.SchedulesExplored);
        Assert.Equal(0, singleBudget.PctTrialsExecuted);
    }

    [Fact]
    public void ValidationAndEdgeCases_GuardInvalidOptionsAndReportBounds()
    {
        static Task NoOpScenario(SimWorld sim) => Task.CompletedTask;

        // Mutually exclusive Schedule and Pct on SimWorldOptions.
        Assert.Throws<ArgumentException>(() => new SimWorld(new SimWorldOptions
        {
            Schedule = new SimScheduleId(1),
            Pct = new SimPctOptions(),
        }));

        // Invalid SimPctOptions values.
        Assert.Throws<ArgumentOutOfRangeException>(() => new SimWorld(new SimWorldOptions
        {
            Pct = new SimPctOptions { PriorityChangeDepth = 0 },
        }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SimWorld(new SimWorldOptions
        {
            Pct = new SimPctOptions { EstimatedDecisionPoints = 0 },
        }));

        // Invalid SimScheduleExplorationOptions values.
        Assert.Throws<ArgumentOutOfRangeException>(() => SimRunner.ExploreSchedules(
            NoOpScenario,
            new SimScheduleExplorationOptions { PriorityChangeDepth = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimRunner.ExploreSchedules(
            NoOpScenario,
            new SimScheduleExplorationOptions { PctEstimatedDecisionPoints = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimRunner.ExploreSchedules(
            NoOpScenario,
            new SimScheduleExplorationOptions { Strategy = (SimScheduleSearchStrategy)99 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimRunner.ExploreSchedules(
            NoOpScenario,
            new SimScheduleExplorationOptions { Reduction = (SimScheduleReductionMode)99 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimRunner.ExploreSchedules(
            NoOpScenario,
            new SimScheduleExplorationOptions { Strategy = SimScheduleSearchStrategy.Hybrid, HybridBoundedShare = 0.0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimRunner.ExploreSchedules(
            NoOpScenario,
            new SimScheduleExplorationOptions { Strategy = SimScheduleSearchStrategy.Hybrid, HybridBoundedShare = 1.0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimRunner.ExploreSchedules(
            NoOpScenario,
            new SimScheduleExplorationOptions { Strategy = SimScheduleSearchStrategy.Hybrid, HybridBoundedShare = double.NaN }));

        // Sim.RecordSharedAccess outside simulation is a no-op; null/whitespace throws.
        Sim.RecordSharedAccess("outside-sim", isWrite: true);
        Assert.Throws<ArgumentNullException>(() => Sim.RecordSharedAccess(null!));
        Assert.Throws<ArgumentException>(() => Sim.RecordSharedAccess("   "));

        // Dependency report bounds checks and SimScheduleStepSummary null guard.
        var world = new SimWorld(new SimWorldOptions
        {
            Schedule = new SimScheduleId(1),
            TrackScheduleDependencies = true,
            CoalesceSimultaneousTimers = true,
        });
        world.Run(async sim =>
        {
            var h1 = sim.AddHost("h1");
            var h2 = sim.AddHost("h2");
            await Task.WhenAll(
                h1.RunTaskAsync(() => h1.DelayAsync(TimeSpan.FromMilliseconds(5))),
                h2.RunTaskAsync(() => h2.DelayAsync(TimeSpan.FromMilliseconds(5))));
        });

        var report = world.ScheduleDependencies;
        Assert.NotNull(report);
        Assert.True(report.StepCount > 0);
        Assert.True(report.DecisionCount > 0);
        Assert.Equal(0, report.GetCandidateLaneId(-1, 0));
        Assert.Equal(0, report.GetCandidateLaneId(0, 999));
        Assert.True(report.GetCandidateLaneId(0, 0) > 0);
        Assert.Null(report.GetExecutedStepSummary(-1));
        Assert.False(report.IsSyncPreemptionDecision(-1));
        Assert.True(report.ShouldExploreBranch(-1, 1, treatSameHostAsDependent: true));
        Assert.False(report.ShouldExploreBranch(0, 0, treatSameHostAsDependent: true));
        Assert.Null(report.AdvanceSleepSet(0, 1, activeSleep: null, treatSameHostAsDependent: true));

        var summary = report.GetExecutedStepSummary(0);
        Assert.NotNull(summary);
        Assert.Throws<ArgumentNullException>(() => summary.ConflictsWith(null!, treatSameHostAsDependent: true));
    }

    [Fact]
    public void Dpor_SoundnessRegressions_TransitiveChain_UncoalescedTimers_RootHostPinning_AndSleepAdvance()
    {
        // 1. Transitive dependency chain A <-> B <-> C (with A independent of C):
        //    Forward-only BFS DPOR must still reach C,B,A in addition to A,B,C, A,C,B, and B,A,C!
        var chainOrders = new HashSet<string>(StringComparer.Ordinal);
        SimRunner.ExploreSchedules(
            async sim =>
            {
                var order = new List<string>();
                var hA = sim.AddHost("A");
                var hB = sim.AddHost("B");
                var hC = sim.AddHost("C");

                var tA = hA.RunTaskAsync(async () =>
                {
                    await hA.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.RecordSharedAccess("ab", isWrite: true);
                    order.Add("A");
                });
                var tB = hB.RunTaskAsync(async () =>
                {
                    await hB.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.RecordSharedAccess("ab", isWrite: true);
                    Sim.RecordSharedAccess("bc", isWrite: true);
                    order.Add("B");
                });
                var tC = hC.RunTaskAsync(async () =>
                {
                    await hC.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.RecordSharedAccess("bc", isWrite: true);
                    order.Add("C");
                });

                await Task.WhenAll(tA, tB, tC);
                chainOrders.Add(string.Join(",", order));
            },
            new SimScheduleExplorationOptions
            {
                MaxPreemptions = 2,
                MaxSchedules = 100,
                Reduction = SimScheduleReductionMode.DynamicPartialOrder,
            });

        Assert.Contains("A,B,C", chainOrders);
        Assert.Contains("C,B,A", chainOrders);

        // 2. CoalesceSimultaneousTimers = false: two hosts scheduling co-timed timers at t=5ms
        //    must still explore both orderings under DPOR because timer FIFO order determines execution at t=5ms.
        var uncoalescedFirst = new HashSet<string>(StringComparer.Ordinal);
        SimRunner.ExploreSchedules(
            async sim =>
            {
                string? first = null;
                var h1 = sim.AddHost("t1");
                var h2 = sim.AddHost("t2");
                var task1 = h1.RunTaskAsync(async () =>
                {
                    await h1.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.RecordSharedAccess("slot", isWrite: true);
                    first ??= "t1";
                });
                var task2 = h2.RunTaskAsync(async () =>
                {
                    await h2.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.RecordSharedAccess("slot", isWrite: true);
                    first ??= "t2";
                });
                await Task.WhenAll(task1, task2);
                uncoalescedFirst.Add(first!);
            },
            new SimScheduleExplorationOptions
            {
                MaxPreemptions = 2,
                MaxSchedules = 100,
                CoalesceSimultaneousTimers = false,
                Reduction = SimScheduleReductionMode.DynamicPartialOrder,
            });

        Assert.Contains("t1", uncoalescedFirst);
        Assert.Contains("t2", uncoalescedFirst);

        // 3. Root scenario awaiting a worker host task that immediately crashes after completion
        //    must remain pinned to host=null and NEVER be dropped by the worker host's Crash().
        var world = new SimWorld(new SimWorldOptions { Seed = 1, FailOnHostFault = false });
        var rootResumed = false;
        world.Run(async sim =>
        {
            var worker = sim.AddHost("worker");
            var tcs = new TaskCompletionSource();
            _ = worker.RunTaskAsync(async () =>
            {
                await worker.DelayAsync(TimeSpan.FromMilliseconds(5));
                tcs.SetResult();
                worker.Crash();
            });

            await tcs.Task;
            Assert.Null(SimContext.CurrentHost);
            rootResumed = true;
        });
        Assert.True(rootResumed);

        // 4. AdvanceSleepSet when fromDecisionIndex == toDecisionIndex (equal step bounds) still wakes conflicting lanes.
        var depWorld = new SimWorld(new SimWorldOptions
        {
            Schedule = new SimScheduleId(1),
            TrackScheduleDependencies = true,
            CoalesceSimultaneousTimers = true,
        });
        depWorld.Run(async sim =>
        {
            var h1 = sim.AddHost("h1");
            var h2 = sim.AddHost("h2");
            await Task.WhenAll(
                h1.RunTaskAsync(async () =>
                {
                    await h1.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.RecordSharedAccess("res", isWrite: true);
                    Sim.Yield();
                    Sim.Yield();
                }),
                h2.RunTaskAsync(async () =>
                {
                    await h2.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.RecordSharedAccess("res", isWrite: true);
                }));
        });

        var depReport = depWorld.ScheduleDependencies!;
        var step0 = depReport.GetExecutedStepSummary(0)!;
        var sleep = new Dictionary<int, SimScheduleStepSummary> { [step0.LaneId] = step0 };
        var advanced = depReport.AdvanceSleepSet(0, 0, sleep, treatSameHostAsDependent: true);
        Assert.Null(advanced);
    }
}
