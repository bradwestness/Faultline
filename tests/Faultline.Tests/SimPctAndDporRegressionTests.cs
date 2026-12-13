using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Faultline.Interception;
using Faultline.Testing;

namespace Faultline.Tests;

public sealed class SimPctAndDporRegressionTests
{
    [Fact]
    public void Legacy1xScheduleId_SingleShotPreemptSync_DoesNotShiftDecisionIndices()
    {
        static async Task<string> ThreeHostYieldScenario(SimWorld sim)
        {
            var events = new List<string>();
            var h1 = sim.AddHost("h1");
            var h2 = sim.AddHost("h2");
            var h3 = sim.AddHost("h3");

            var t1 = h1.RunTaskAsync(async () =>
            {
                await h1.DelayAsync(TimeSpan.FromMilliseconds(5));
                events.Add("h1:before");
                Sim.Yield();
                events.Add("h1:after");
            });
            var t2 = h2.RunTaskAsync(async () =>
            {
                await h2.DelayAsync(TimeSpan.FromMilliseconds(5));
                events.Add("h2");
            });
            var t3 = h3.RunTaskAsync(async () =>
            {
                await h3.DelayAsync(TimeSpan.FromMilliseconds(5));
                events.Add("h3");
            });

            await Task.WhenAll(t1, t2, t3);
            return string.Join(",", events);
        }

        // First find the decision index of h1's Sim.Yield() on the default schedule (p0).
        var baseline = new SimWorld(new SimWorldOptions
        {
            Seed = 1,
            Schedule = new SimScheduleId(1),
            CoalesceSimultaneousTimers = true,
        });
        var baseOrder = baseline.Run(ThreeHostYieldScenario);
        Assert.Equal("h1:before,h1:after,h2,h3", baseOrder);

        var yieldDecision = baseline.ObservedDecisionPoints.Single(dp => dp.IsSyncPreemption);
        Assert.Equal(3, yieldDecision.ChoiceCount);

        // 1.x schedule format (no :r flag): preempting choice 1 at Sim.Yield() runs ONLY h2,
        // then immediately returns to h1 without consuming an extra decision point for h3.
        var legacyId = SimScheduleId.Parse($"s1:p1@{yieldDecision.DecisionIndex}=1");
        Assert.False(legacyId.AllowRepeatedSyncPreemptions);
        Assert.Equal($"s1:p1@{yieldDecision.DecisionIndex}=1", legacyId.Format());

        var legacyWorld = new SimWorld(new SimWorldOptions
        {
            Seed = 1,
            Schedule = legacyId,
            CoalesceSimultaneousTimers = true,
        });
        var legacyOrder = legacyWorld.Run(ThreeHostYieldScenario);
        Assert.Equal("h1:before,h2,h1:after,h3", legacyOrder);
        Assert.Equal(1, legacyWorld.ObservedDecisionPoints.Count(dp => dp.IsSyncPreemption));

        // PCT-compatible repeated-sync format (:r flag): overriding both consecutive choices
        // at Sim.Yield() preempts to both h2 and h3 before h1 resumes.
        var repeatedId = SimScheduleId.Parse($"s1:p2:r@{yieldDecision.DecisionIndex}=1,{yieldDecision.DecisionIndex + 1}=1");
        Assert.True(repeatedId.AllowRepeatedSyncPreemptions);
        Assert.Equal($"s1:p2:r@{yieldDecision.DecisionIndex}=1,{yieldDecision.DecisionIndex + 1}=1", repeatedId.Format());
        Assert.NotEqual(new SimScheduleId(1), SimScheduleId.Parse("s1:p0:r"));
        Assert.False(SimScheduleId.TryParse("s1:p1:r", out _));
        Assert.False(SimScheduleId.TryParse("s1:p0:r@0=1", out _));

        var repeatedWorld = new SimWorld(new SimWorldOptions
        {
            Seed = 1,
            Schedule = repeatedId,
            CoalesceSimultaneousTimers = true,
        });
        var repeatedOrder = repeatedWorld.Run(ThreeHostYieldScenario);
        Assert.Equal("h1:before,h2,h3,h1:after", repeatedOrder);
        Assert.Equal(2, repeatedWorld.ObservedDecisionPoints.Count(dp => dp.IsSyncPreemption));
    }

    [Fact]
    public void Dpor_CollectCausalFutureSteps_TracksTransitiveResourceHappensBefore()
    {
        // H1 writes "x"; H2 writes "y"; H3 writes "y" then "x".
        // H2 ->_hb H3 (on "y") and H1 <-> H3 (on "x"), so [H2, H3, H1] is a distinct equivalence class.
        var observedOrders = new HashSet<string>(StringComparer.Ordinal);

        var result = SimRunner.ExploreSchedules(
            async sim =>
            {
                var order = new List<string>();
                var h1 = sim.AddHost("H1");
                var h2 = sim.AddHost("H2");
                var h3 = sim.AddHost("H3");

                var t1 = h1.RunTaskAsync(async () =>
                {
                    await h1.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.RecordSharedAccess("x", isWrite: true);
                    order.Add("H1");
                });
                var t2 = h2.RunTaskAsync(async () =>
                {
                    await h2.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.RecordSharedAccess("y", isWrite: true);
                    order.Add("H2");
                });
                var t3 = h3.RunTaskAsync(async () =>
                {
                    await h3.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.RecordSharedAccess("y", isWrite: true);
                    Sim.RecordSharedAccess("x", isWrite: true);
                    order.Add("H3");
                });

                await Task.WhenAll(t1, t2, t3);
                observedOrders.Add(string.Join(",", order));
            },
            new SimScheduleExplorationOptions
            {
                MaxPreemptions = 2,
                MaxSchedules = 100,
                Reduction = SimScheduleReductionMode.DynamicPartialOrder,
            });

        Assert.False(result.BudgetExhausted);
        Assert.Contains("H1,H2,H3", observedOrders);
        Assert.Contains("H1,H3,H2", observedOrders);
        Assert.Contains("H2,H3,H1", observedOrders);
        Assert.Contains("H3,H1,H2", observedOrders);
    }

    [Fact]
    public void Dpor_OneSidedSyncYieldRace_IsNeverPrunedInDynamicPartialOrderOrAggressive()
    {
        static async Task OneSidedCrossHostScenario(SimWorld sim)
        {
            var inFlight = 0;
            var h1 = sim.AddHost("writer");
            var h2 = sim.AddHost("reader");

            var t1 = h1.RunTaskAsync(async () =>
            {
                await h1.DelayAsync(TimeSpan.FromMilliseconds(5));
                inFlight++;
                Sim.Yield();
                inFlight--;
            });
            var t2 = h2.RunTaskAsync(async () =>
            {
                await h2.DelayAsync(TimeSpan.FromMilliseconds(5));
                if (inFlight > 0)
                {
                    throw new InvalidOperationException("torn state observed");
                }
            });

            await Task.WhenAll(t1, t2);
        }

        foreach (var mode in new[] { SimScheduleReductionMode.DynamicPartialOrder, SimScheduleReductionMode.Aggressive })
        {
            var failure = Assert.Throws<SimScheduleFailureException>(() =>
                SimRunner.ExploreSchedules(
                    OneSidedCrossHostScenario,
                    new SimScheduleExplorationOptions
                    {
                        MaxPreemptions = 1,
                        MaxSchedules = 50,
                        Reduction = mode,
                    }));

            Assert.Contains("torn state observed", failure.InnerException!.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Dpor_SleepSet_DoesNotPruneDistinctContinuationsSharingALane()
    {
        // hC launches W1 and W2 via Task.WhenAll (both inherit hC's LaneId).
        // A writes "a1" & "x"; W1 writes "a1"; B writes "x"; W2 writes "x".
        // Order B < W2 < A < W1 is reachable only if sleeping W1's lane does NOT prune W2.
        var observedOrders = new HashSet<string>(StringComparer.Ordinal);

        var result = SimRunner.ExploreSchedules(
            async sim =>
            {
                var order = new List<string>();
                var hA = sim.AddHost("A");
                var hB = sim.AddHost("B");
                var hC = sim.AddHost("C");

                var tA = hA.RunTaskAsync(async () =>
                {
                    await hA.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.RecordSharedAccess("a1", isWrite: true);
                    Sim.RecordSharedAccess("x", isWrite: true);
                    order.Add("A");
                });
                var tC = hC.RunTaskAsync(() =>
                {
                    async Task W1()
                    {
                        await hC.DelayAsync(TimeSpan.FromMilliseconds(5));
                        Sim.RecordSharedAccess("a1", isWrite: true);
                        order.Add("W1");
                    }

                    async Task W2()
                    {
                        await hC.DelayAsync(TimeSpan.FromMilliseconds(5));
                        Sim.RecordSharedAccess("x", isWrite: true);
                        order.Add("W2");
                    }

                    var w1 = W1();
                    var w2 = W2();
                    return Task.WhenAll(w1, w2);
                });
                var tB = hB.RunTaskAsync(async () =>
                {
                    await hB.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.RecordSharedAccess("x", isWrite: true);
                    order.Add("B");
                });

                await Task.WhenAll(tA, tC, tB);
                observedOrders.Add(string.Join(",", order));
            },
            new SimScheduleExplorationOptions
            {
                MaxPreemptions = 3,
                MaxSchedules = 400,
                Reduction = SimScheduleReductionMode.DynamicPartialOrder,
            });

        Assert.False(result.BudgetExhausted);
        Assert.Contains("B,W2,A,W1", observedOrders);
    }

    [Fact]
    public void AdvanceSleepSet_ScansEnclosingStepBeforeAndAfterSyncYield()
    {
        // Pre-yield write in H1 before Sim.Yield() must wake sleeping lane S at D_sync.
        var preYieldWorld = new SimWorld(new SimWorldOptions
        {
            Seed = 1,
            Schedule = new SimScheduleId(1),
            TrackScheduleDependencies = true,
            CoalesceSimultaneousTimers = true,
        });
        preYieldWorld.Run(async sim =>
        {
            var hC = sim.AddHost("C");
            var h1 = sim.AddHost("H1");
            var hS = sim.AddHost("S");

            await Task.WhenAll(
                hC.RunTaskAsync(async () =>
                {
                    await hC.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.RecordSharedAccess("c-only", isWrite: true);
                }),
                h1.RunTaskAsync(async () =>
                {
                    await h1.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.RecordSharedAccess("z", isWrite: true);
                    Sim.Yield();
                }),
                hS.RunTaskAsync(async () =>
                {
                    await hS.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.RecordSharedAccess("z", isWrite: true);
                }));
        });

        var preReport = preYieldWorld.ScheduleDependencies!;
        var preYieldDecision = preYieldWorld.ObservedDecisionPoints.Single(dp => dp.IsSyncPreemption).DecisionIndex;
        var priorDecision = preYieldDecision - 1;
        var sLane = preReport.GetCandidateLaneId(preYieldDecision, 1);
        var sStep = preReport.GetExecutedStepSummary(preYieldDecision)!;
        var preSleep = new Dictionary<int, SimScheduleStepSummary> { [sLane] = sStep };
        Assert.Null(preReport.AdvanceSleepSet(priorDecision, preYieldDecision, preSleep, treatSameHostAsDependent: true));

        // Post-yield write in H1 after nested preemption to H2 must wake sleeping lane S at D_next.
        static async Task PostYieldScenario(SimWorld sim)
        {
            var h1 = sim.AddHost("H1");
            var h2 = sim.AddHost("H2");
            var hX = sim.AddHost("X");
            var hS = sim.AddHost("S");

            await Task.WhenAll(
                h1.RunTaskAsync(async () =>
                {
                    await h1.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.Yield();
                    Sim.RecordSharedAccess("z", isWrite: true);
                }),
                h2.RunTaskAsync(async () =>
                {
                    await h2.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.RecordSharedAccess("h2-only", isWrite: true);
                }),
                hX.RunTaskAsync(async () =>
                {
                    await hX.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.RecordSharedAccess("x-only", isWrite: true);
                }),
                hS.RunTaskAsync(async () =>
                {
                    await hS.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.RecordSharedAccess("z", isWrite: true);
                }));
        }

        var probe = new SimWorld(new SimWorldOptions
        {
            Seed = 1,
            Schedule = new SimScheduleId(1),
            CoalesceSimultaneousTimers = true,
        });
        probe.Run(PostYieldScenario);
        var syncDecision = probe.ObservedDecisionPoints.Single(dp => dp.IsSyncPreemption).DecisionIndex;

        var postYieldWorld = new SimWorld(new SimWorldOptions
        {
            Seed = 1,
            Schedule = new SimScheduleId(1, [new SimScheduleDecision(syncDecision, 1)]),
            TrackScheduleDependencies = true,
            CoalesceSimultaneousTimers = true,
        });
        postYieldWorld.Run(PostYieldScenario);

        var postReport = postYieldWorld.ScheduleDependencies!;
        var afterSyncDecision = syncDecision + 1;
        var zSummary = postReport.GetExecutedStepSummary(syncDecision - 1);
        Assert.NotNull(zSummary);
        // Find S's executed step summary (the step writing "z" on a lane different from H1).
        var h1Lane = postReport.GetCandidateLaneId(syncDecision, 0);
        var sCandidateLane = postReport.GetCandidateLaneId(afterSyncDecision, 1);
        Assert.NotEqual(h1Lane, sCandidateLane);

        // Build a synthetic sleep entry for S using the step summary of H1 (which writes "z")
        // to confirm AdvanceSleepSet scans the enclosing H1 step between syncDecision and afterSyncDecision.
        var sSleepEntry = postReport.GetExecutedStepSummary(syncDecision - 1)!;
        var postSleep = new Dictionary<int, SimScheduleStepSummary> { [sCandidateLane] = sSleepEntry };
        Assert.Null(postReport.AdvanceSleepSet(syncDecision, afterSyncDecision, postSleep, treatSameHostAsDependent: true));
    }

    [Fact]
    public void Dpor_TracksNetworkPartitionListenStreamCloseAndFileSystemDependencies()
    {
        // 1. Partition vs UDP Send race: DPOR explores both delivered and dropped outcomes.
        var udpOutcomes = new HashSet<bool>();
        SimRunner.ExploreSchedules(
            async sim =>
            {
                sim.Network.DefaultLink.MinLatency = TimeSpan.Zero;
                sim.Network.DefaultLink.MaxLatency = TimeSpan.Zero;
                var sender = sim.AddHost("sender");
                var receiver = sim.AddHost("receiver");
                var nemesis = sim.AddHost("nemesis");
                using var tx = sender.BindUdp(9100);
                using var rx = receiver.BindUdp(9101);
                var received = false;

                var rxTask = receiver.RunTaskAsync(async () =>
                {
                    using var cts = new CancellationTokenSource();
                    var recvTask = rx.ReceiveFromAsync(cts.Token);
                    var timeoutTask = receiver.DelayAsync(TimeSpan.FromMilliseconds(20));
                    if (await Task.WhenAny(recvTask, timeoutTask) == recvTask)
                    {
                        received = true;
                    }
                    else
                    {
                        cts.Cancel();
                    }
                });
                var txTask = sender.RunTaskAsync(async () =>
                {
                    await sender.DelayAsync(TimeSpan.FromMilliseconds(5));
                    await tx.SendToAsync("receiver", 9101, new byte[] { 42 });
                });
                var nemesisTask = nemesis.RunTaskAsync(async () =>
                {
                    await nemesis.DelayAsync(TimeSpan.FromMilliseconds(5));
                    sim.Network.Partition("sender", "receiver");
                });

                await Task.WhenAll(rxTask, txTask, nemesisTask);
                udpOutcomes.Add(received);
            },
            new SimScheduleExplorationOptions
            {
                MaxPreemptions = 1,
                MaxSchedules = 50,
                Reduction = SimScheduleReductionMode.DynamicPartialOrder,
            });

        Assert.Contains(true, udpOutcomes);
        Assert.Contains(false, udpOutcomes);

        // 2. Listen vs Connect race at t=5ms (0ms latency): DPOR explores both connected and ConnectionRefused.
        var connectOutcomes = new HashSet<bool>();
        SimRunner.ExploreSchedules(
            async sim =>
            {
                sim.Network.DefaultLink.MinLatency = TimeSpan.Zero;
                sim.Network.DefaultLink.MaxLatency = TimeSpan.Zero;
                var server = sim.AddHost("server");
                var client = sim.AddHost("client");
                var connected = false;

                var serverTask = server.RunTaskAsync(async () =>
                {
                    await server.DelayAsync(TimeSpan.FromMilliseconds(5));
                    using var listener = server.Listen(8080);
                    await server.DelayAsync(TimeSpan.FromMilliseconds(5));
                });
                var clientTask = client.RunTaskAsync(async () =>
                {
                    await client.DelayAsync(TimeSpan.FromMilliseconds(5));
                    try
                    {
                        using var stream = await client.ConnectAsync("server", 8080);
                        connected = true;
                    }
                    catch (SocketException)
                    {
                        connected = false;
                    }
                });

                await Task.WhenAll(serverTask, clientTask);
                connectOutcomes.Add(connected);
            },
            new SimScheduleExplorationOptions
            {
                MaxPreemptions = 3,
                MaxSchedules = 100,
                Reduction = SimScheduleReductionMode.DynamicPartialOrder,
            });

        Assert.Contains(true, connectOutcomes);
        Assert.Contains(false, connectOutcomes);

        // 3. SimStream.Dispose vs WriteAsync race: DPOR explores both write-succeeded and IOException.
        var streamWriteOutcomes = new HashSet<bool>();
        SimRunner.ExploreSchedules(
            async sim =>
            {
                sim.Network.DefaultLink.MinLatency = TimeSpan.Zero;
                sim.Network.DefaultLink.MaxLatency = TimeSpan.Zero;
                var server = sim.AddHost("server");
                var client = sim.AddHost("client");
                using var listener = server.Listen(8081);
                var acceptTask = listener.AcceptAsync();
                using var clientStream = await client.ConnectAsync("server", 8081);
                using var serverStream = await acceptTask;
                var writeSucceeded = false;

                var closeTask = server.RunTaskAsync(async () =>
                {
                    await server.DelayAsync(TimeSpan.FromMilliseconds(5));
                    serverStream.Dispose();
                });
                var writeTask = client.RunTaskAsync(async () =>
                {
                    await client.DelayAsync(TimeSpan.FromMilliseconds(5));
                    try
                    {
                        await clientStream.WriteAsync(new byte[] { 1, 2, 3 });
                        writeSucceeded = true;
                    }
                    catch (IOException)
                    {
                        writeSucceeded = false;
                    }
                });

                await Task.WhenAll(closeTask, writeTask);
                streamWriteOutcomes.Add(writeSucceeded);
            },
            new SimScheduleExplorationOptions
            {
                MaxPreemptions = 1,
                MaxSchedules = 50,
                Reduction = SimScheduleReductionMode.DynamicPartialOrder,
            });

        Assert.Contains(true, streamWriteOutcomes);
        Assert.Contains(false, streamWriteOutcomes);

        // 4. SimFileSystem ListFiles vs WriteAllTextAsync under Aggressive mode explores both empty and 1 file.
        var listedCounts = new HashSet<int>();
        SimRunner.ExploreSchedules(
            async sim =>
            {
                var h = sim.AddHost("fs");
                h.FileSystem.Config.MinLatency = TimeSpan.Zero;
                h.FileSystem.Config.MaxLatency = TimeSpan.Zero;
                var count = -1;

                var writer = h.RunTaskAsync(async () =>
                {
                    await h.DelayAsync(TimeSpan.FromMilliseconds(5));
                    await h.FileSystem.WriteAllTextAsync("entry.log", "data", flush: true);
                });
                var lister = h.RunTaskAsync(async () =>
                {
                    await h.DelayAsync(TimeSpan.FromMilliseconds(5));
                    count = h.FileSystem.ListFiles().Count;
                });

                await Task.WhenAll(writer, lister);
                listedCounts.Add(count);
            },
            new SimScheduleExplorationOptions
            {
                MaxPreemptions = 3,
                MaxSchedules = 100,
                Reduction = SimScheduleReductionMode.Aggressive,
            });

        Assert.Contains(0, listedCounts);
        Assert.Contains(1, listedCounts);

        // 4b. SimFileSystem FlushAllAsync vs buffered WriteAllTextAsync + Crash under Aggressive mode.
        var durableAfterCrash = new HashSet<bool>();
        SimRunner.ExploreSchedules(
            async sim =>
            {
                var h = sim.AddHost("fs-flush");
                h.FileSystem.Config.MinLatency = TimeSpan.Zero;
                h.FileSystem.Config.MaxLatency = TimeSpan.Zero;

                var writer = h.RunTaskAsync(async () =>
                {
                    await h.DelayAsync(TimeSpan.FromMilliseconds(5));
                    await h.FileSystem.WriteAllTextAsync("wal.log", "committed", flush: false);
                });
                var flusher = h.RunTaskAsync(async () =>
                {
                    await h.DelayAsync(TimeSpan.FromMilliseconds(5));
                    await h.FileSystem.FlushAllAsync();
                });

                await Task.WhenAll(writer, flusher);
                h.Crash();
                durableAfterCrash.Add(h.FileSystem.Exists("wal.log"));
            },
            new SimScheduleExplorationOptions
            {
                MaxPreemptions = 3,
                MaxSchedules = 100,
                Reduction = SimScheduleReductionMode.Aggressive,
            });

        Assert.Contains(true, durableAfterCrash);
        Assert.Contains(false, durableAfterCrash);

        // 5. SimFileSystem default RNG disk latency (MinLatency < MaxLatency) under Aggressive mode:
        //    two distinct files contend on _host.Random so DPOR explores both RNG draw orders.
        var rngDrawOrders = new HashSet<string>(StringComparer.Ordinal);
        SimRunner.ExploreSchedules(
            async sim =>
            {
                var h = sim.AddHost("fs-rng");
                TimeSpan t1Done = default;
                TimeSpan t2Done = default;
                var w1 = h.RunTaskAsync(async () =>
                {
                    await h.DelayAsync(TimeSpan.FromMilliseconds(5));
                    await h.FileSystem.WriteAllTextAsync("a.txt", "1", flush: false);
                    t1Done = sim.Elapsed;
                });
                var w2 = h.RunTaskAsync(async () =>
                {
                    await h.DelayAsync(TimeSpan.FromMilliseconds(5));
                    await h.FileSystem.WriteAllTextAsync("b.txt", "2", flush: false);
                    t2Done = sim.Elapsed;
                });

                await Task.WhenAll(w1, w2);
                rngDrawOrders.Add($"{t1Done.Ticks}:{t2Done.Ticks}");
            },
            new SimScheduleExplorationOptions
            {
                MaxPreemptions = 1,
                MaxSchedules = 50,
                Reduction = SimScheduleReductionMode.Aggressive,
            });

        Assert.True(rngDrawOrders.Count >= 2, $"Expected distinct RNG-driven completion times, got {rngDrawOrders.Count}.");

        // 6. Exercise Isolate/Heal/HealAll/SetLatency/SetDropRate/SetDuplicateRate/SetBandwidth & DropMulticastGroup under DPOR.
        var healedOutcomes = new HashSet<bool>();
        SimRunner.ExploreSchedules(
            async sim =>
            {
                var a = sim.AddHost("a");
                var b = sim.AddHost("b");
                var ops = sim.AddHost("ops");
                sim.Network.SetLatency("a", "b", TimeSpan.Zero, TimeSpan.Zero);
                sim.Network.SetDropRate("a", "b", 0.0);
                sim.Network.SetDuplicateRate("a", "b", 0.0);
                sim.Network.SetBandwidth("a", "b", 10_000_000);
                sim.Network.Isolate("a");
                using var tx = a.BindUdp(0);
                using var rx = b.BindUdp(9200);
                var group = IPAddress.Parse("239.1.2.3");
                rx.JoinMulticastGroup(group);
                rx.DropMulticastGroup(group);
                var delivered = false;

                var recvTask = b.RunTaskAsync(async () =>
                {
                    using var cts = new CancellationTokenSource();
                    var r = rx.ReceiveFromAsync(cts.Token);
                    var t = b.DelayAsync(TimeSpan.FromMilliseconds(20));
                    if (await Task.WhenAny(r, t) == r)
                    {
                        delivered = true;
                    }
                    else
                    {
                        cts.Cancel();
                    }
                });
                var sendTask = a.RunTaskAsync(async () =>
                {
                    await a.DelayAsync(TimeSpan.FromMilliseconds(5));
                    await tx.SendToAsync("b", 9200, new byte[] { 7 });
                });
                var healTask = ops.RunTaskAsync(async () =>
                {
                    await ops.DelayAsync(TimeSpan.FromMilliseconds(5));
                    sim.Network.Heal("a", "b");
                    sim.Network.HealAll();
                });

                await Task.WhenAll(recvTask, sendTask, healTask);
                healedOutcomes.Add(delivered);
            },
            new SimScheduleExplorationOptions
            {
                MaxPreemptions = 1,
                MaxSchedules = 50,
                Reduction = SimScheduleReductionMode.DynamicPartialOrder,
            });

        Assert.Contains(true, healedOutcomes);
        Assert.Contains(false, healedOutcomes);
    }

    [Fact]
    public void LaneSyncContexts_ReuseHostContextWithoutSchedule_AndAreCollectibleWithTracking()
    {
        // Standard simulation (no Schedule, no Pct, no TrackScheduleDependencies):
        // all tasks on a host reuse the exact same host SyncContext (zero per-task caching/allocations).
        var standardWorld = new SimWorld(new SimWorldOptions { Seed = 1 });
        SynchronizationContext? firstTaskCtx = null;
        SynchronizationContext? secondTaskCtx = null;
        standardWorld.Run(async sim =>
        {
            var h = sim.AddHost("worker");
            await h.RunTaskAsync(() =>
            {
                firstTaskCtx = SynchronizationContext.Current;
                return Task.CompletedTask;
            });
            await h.RunTaskAsync(() =>
            {
                secondTaskCtx = SynchronizationContext.Current;
                return Task.CompletedTask;
            });
        });

        Assert.NotNull(firstTaskCtx);
        Assert.Same(firstTaskCtx, secondTaskCtx);

        // Tracked simulation: completed lanes' SynchronizationContext instances must NOT remain
        // strongly rooted inside SimScheduleDispatcher while the SimWorld is still alive.
        var trackedWorld = new SimWorld(new SimWorldOptions
        {
            Seed = 1,
            Schedule = new SimScheduleId(1),
            TrackScheduleDependencies = true,
        });
        var completedLaneCtxRefs = RunTrackedShortLivedLanes(trackedWorld);

        for (var i = 0; i < 5 && completedLaneCtxRefs.Any(r => r.TryGetTarget(out _)); i++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
        }

        var stillAlive = completedLaneCtxRefs.Count(r => r.TryGetTarget(out _));
        Assert.True(stillAlive == 0, $"Expected all completed lane SyncContexts to be collected, but {stillAlive}/{completedLaneCtxRefs.Count} remained alive.");
        GC.KeepAlive(trackedWorld);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<WeakReference<SynchronizationContext>> RunTrackedShortLivedLanes(SimWorld world)
    {
        var refs = new List<WeakReference<SynchronizationContext>>();
        world.Run(async sim =>
        {
            var h = sim.AddHost("tracked");
            for (var i = 0; i < 16; i++)
            {
                await h.RunTaskAsync(async () =>
                {
                    refs.Add(new WeakReference<SynchronizationContext>(SynchronizationContext.Current!));
                    await h.DelayAsync(TimeSpan.FromMilliseconds(1));
                });
            }

            await sim.DelayAsync(TimeSpan.FromMilliseconds(1));
        });
        return refs;
    }

    [Theory]
    [InlineData(SimScheduleReductionMode.DynamicPartialOrder)]
    [InlineData(SimScheduleReductionMode.Aggressive)]
    public void Dpor_FutureWakeupOnSameLane_DoesNotSuppressEarlierConflict(SimScheduleReductionMode mode)
    {
        static async Task Scenario(SimWorld sim)
        {
            var tcsW = new TaskCompletionSource();
            var tcsZ1 = new TaskCompletionSource();
            var tcsZ2 = new TaskCompletionSource();
            var order = new List<string>();

            var hA = sim.AddHost("H_A");
            var hB = sim.AddHost("H_B");
            var hW = sim.AddHost("H_W");
            var hZ = sim.AddHost("H_Z");

            var tZ = hZ.RunTaskAsync(async () =>
            {
                await tcsZ1.Task;
                Sim.RecordSharedAccess("a", isWrite: true);
                order.Add("Z1");
                await tcsZ2.Task;
                order.Add("Z2");
            });

            var tW = hW.RunTaskAsync(async () =>
            {
                await tcsW.Task;
                await hW.YieldAsync();
                tcsZ2.TrySetResult();
            });

            var tA = hA.RunTaskAsync(async () =>
            {
                await hA.DelayAsync(TimeSpan.FromMilliseconds(5));
                Sim.RecordSharedAccess("a", isWrite: true);
                order.Add("A1");
                tcsW.TrySetResult();
            });

            var tB = hB.RunTaskAsync(async () =>
            {
                await hB.DelayAsync(TimeSpan.FromMilliseconds(5));
                tcsZ1.TrySetResult();
            });

            await Task.WhenAll(tA, tB, tW, tZ);

            if (order.IndexOf("Z1") < order.IndexOf("A1"))
            {
                throw new InvalidOperationException($"Reached Z1 before A1: {string.Join(",", order)}");
            }
        }

        var failure = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ExploreSchedules(
                Scenario,
                new SimScheduleExplorationOptions
                {
                    Seed = 1,
                    MaxPreemptions = 2,
                    MaxSchedules = 100,
                    Reduction = mode,
                }));

        Assert.Contains("Reached Z1 before A1", failure.InnerException?.Message);

        var replayFailure = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ReplaySchedule(failure.ScheduleId, Scenario));
        Assert.Equal(failure.ScheduleId, replayFailure.ScheduleId);
    }

    [Theory]
    [InlineData(SimScheduleReductionMode.None)]
    [InlineData(SimScheduleReductionMode.DynamicPartialOrder)]
    [InlineData(SimScheduleReductionMode.Aggressive)]
    public void Dpor_SleepSet_DoesNotPruneYieldingIndependentSiblingsUnderPreemptionBound(SimScheduleReductionMode mode)
    {
        static async Task Scenario(SimWorld sim)
        {
            var order = new List<string>();
            var hA = sim.AddHost("H_A");
            var hB = sim.AddHost("H_B");
            var hC = sim.AddHost("H_C");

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
                order.Add("B1");
                await hB.YieldAsync();
                Sim.RecordSharedAccess("w", isWrite: true);
                order.Add("B2");
            });

            var tC = hC.RunTaskAsync(async () =>
            {
                await hC.DelayAsync(TimeSpan.FromMilliseconds(5));
                Sim.RecordSharedAccess("ac", isWrite: true);
                order.Add("C1");
                await hC.YieldAsync();
                Sim.RecordSharedAccess("w", isWrite: true);
                order.Add("C2");
            });

            await Task.WhenAll(tA, tB, tC);

            var idxA = order.IndexOf("A");
            if (order.IndexOf("B1") < idxA
                && order.IndexOf("C1") < idxA
                && order.IndexOf("C2") < order.IndexOf("B2"))
            {
                throw new InvalidOperationException($"Reached B1<A, C1<A, C2<B2: {string.Join(",", order)}");
            }
        }

        var failure = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ExploreSchedules(
                Scenario,
                new SimScheduleExplorationOptions
                {
                    Seed = 1,
                    MaxPreemptions = 2,
                    MaxSchedules = 200,
                    Reduction = mode,
                }));

        Assert.Contains("Reached B1<A, C1<A, C2<B2", failure.InnerException?.Message);

        var replayFailure = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ReplaySchedule(failure.ScheduleId, Scenario));
        Assert.Equal(failure.ScheduleId, replayFailure.ScheduleId);
    }

    [Theory]
    [InlineData(SimScheduleReductionMode.DynamicPartialOrder)]
    [InlineData(SimScheduleReductionMode.Aggressive)]
    public void Dpor_DuplicateBetweenLane_DoesNotPruneUniqueCandidateBranch(SimScheduleReductionMode mode)
    {
        static async Task Scenario(SimWorld sim)
        {
            var order = new List<string>();
            var hC = sim.AddHost("H_C");
            var hB = sim.AddHost("H_B");

            var tC = hC.RunTaskAsync(async () =>
            {
                async Task W1Async()
                {
                    await hC.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.RecordSharedAccess("x", isWrite: true);
                    order.Add("W1");
                }

                async Task W2Async()
                {
                    await hC.DelayAsync(TimeSpan.FromMilliseconds(1));
                    await hC.DelayAsync(TimeSpan.FromMilliseconds(4));
                    Sim.RecordSharedAccess("x", isWrite: true);
                    Sim.RecordSharedAccess("y", isWrite: true);
                    order.Add("W2");
                }

                await Task.WhenAll(W1Async(), W2Async());
            });

            var tB = hB.RunTaskAsync(async () =>
            {
                await hB.DelayAsync(TimeSpan.FromMilliseconds(5));
                Sim.RecordSharedAccess("y", isWrite: true);
                order.Add("H2");
            });

            await Task.WhenAll(tC, tB);

            var trace = string.Join(",", order);
            if (trace == "H2,W2,W1")
            {
                throw new InvalidOperationException($"Reached H2,W2,W1: {trace}");
            }
        }

        var failure = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ExploreSchedules(
                Scenario,
                new SimScheduleExplorationOptions
                {
                    Seed = 1,
                    MaxPreemptions = 2,
                    MaxSchedules = 200,
                    Reduction = mode,
                }));

        Assert.Contains("Reached H2,W2,W1", failure.InnerException?.Message);

        var replayFailure = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ReplaySchedule(failure.ScheduleId, Scenario));
        Assert.Equal(failure.ScheduleId, replayFailure.ScheduleId);
    }

    [Theory]
    [InlineData(SimScheduleReductionMode.DynamicPartialOrder)]
    [InlineData(SimScheduleReductionMode.Aggressive)]
    public void Dpor_ExternalWakeupOfBetweenLane_DoesNotSuppressSameLaneConflict(SimScheduleReductionMode mode)
    {
        static async Task Scenario(SimWorld sim)
        {
            var order = new List<string>();
            var tcs = new TaskCompletionSource();
            var hA = sim.AddHost("H_A");
            var hB = sim.AddHost("H_B");

            var tA = hA.RunTaskAsync(async () =>
            {
                async Task FirstBranchAsync()
                {
                    await hA.DelayAsync(TimeSpan.FromMilliseconds(5));
                    Sim.RecordSharedAccess("x", isWrite: true);
                    order.Add("T1");
                }

                async Task SecondBranchAsync()
                {
                    await tcs.Task;
                    Sim.RecordSharedAccess("x", isWrite: true);
                    order.Add("T2");
                }

                await Task.WhenAll(FirstBranchAsync(), SecondBranchAsync());
            });

            var tB = hB.RunTaskAsync(async () =>
            {
                await hB.DelayAsync(TimeSpan.FromMilliseconds(5));
                tcs.TrySetResult();
            });

            await Task.WhenAll(tA, tB);

            if (order.IndexOf("T2") < order.IndexOf("T1"))
            {
                throw new InvalidOperationException($"Reached T2 before T1: {string.Join(",", order)}");
            }
        }

        var failure = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ExploreSchedules(
                Scenario,
                new SimScheduleExplorationOptions
                {
                    Seed = 1,
                    MaxPreemptions = 2,
                    MaxSchedules = 200,
                    Reduction = mode,
                }));

        Assert.Contains("Reached T2 before T1", failure.InnerException?.Message);
    }

    [Theory]
    [InlineData(SimScheduleReductionMode.DynamicPartialOrder)]
    [InlineData(SimScheduleReductionMode.Aggressive)]
    public void Dpor_ProgressWatcherWakeups_AreAttributedToTriggeringStepWithoutSpuriousSteps(SimScheduleReductionMode mode)
    {
        static async Task Scenario(SimWorld sim)
        {
            var ready = false;
            var order = new List<string>();
            var h3 = sim.AddHost("H3");
            var h2 = sim.AddHost("H2");
            var h1 = sim.AddHost("H1");

            var t3 = h3.RunTaskAsync(async () =>
            {
                await sim.AssertProgressAsync(() => ready, TimeSpan.FromSeconds(1), "ready");
                Sim.RecordSharedAccess("r", isWrite: true);
                order.Add("H3");
            });

            var t2 = h2.RunTaskAsync(async () =>
            {
                await h2.DelayAsync(TimeSpan.FromMilliseconds(5));
                Sim.RecordSharedAccess("r", isWrite: true);
                order.Add("H2");
            });

            var t1 = h1.RunTaskAsync(async () =>
            {
                await h1.DelayAsync(TimeSpan.FromMilliseconds(5));
                ready = true;
                order.Add("H1");
            });

            await Task.WhenAll(t1, t2, t3);

            if (order.IndexOf("H3") < order.IndexOf("H2"))
            {
                throw new InvalidOperationException($"Reached H3 before H2: {string.Join(",", order)}");
            }
        }

        // Baseline run with dependency tracking must not emit spurious LaneId == 0 watcher steps.
        var baseline = new SimWorld(new SimWorldOptions
        {
            Seed = 1,
            Schedule = new SimScheduleId(1),
            TrackScheduleDependencies = true,
            CoalesceSimultaneousTimers = true,
        });
        baseline.Run(Scenario);

        var deps = Assert.IsType<SimScheduleDependencyReport>(baseline.ScheduleDependencies);
        for (var d = 0; d < deps.DecisionCount; d++)
        {
            var summary = deps.GetExecutedStepSummary(d);
            Assert.NotNull(summary);
            Assert.True(summary.LaneId > 0);
        }

        var failure = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ExploreSchedules(
                Scenario,
                new SimScheduleExplorationOptions
                {
                    Seed = 1,
                    MaxPreemptions = 2,
                    MaxSchedules = 100,
                    Reduction = mode,
                }));

        Assert.Contains("Reached H3 before H2", failure.InnerException?.Message);

        var replayFailure = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ReplaySchedule(failure.ScheduleId, Scenario));
        Assert.Equal(failure.ScheduleId, replayFailure.ScheduleId);
    }

    [Theory]
    [InlineData(SimScheduleReductionMode.DynamicPartialOrder)]
    [InlineData(SimScheduleReductionMode.Aggressive)]
    public void Dpor_UninterceptedSemaphoreReleaseDrainerWakeup_IsAttributedToTriggeringStep(SimScheduleReductionMode mode)
    {
        static async Task Scenario(SimWorld sim)
        {
            using var sem = new SemaphoreSlim(initialCount: 0, maxCount: 1);
            var order = new List<string>();
            var h3 = sim.AddHost("H3");
            var h2 = sim.AddHost("H2");
            var h1 = sim.AddHost("H1");

            var t3 = h3.RunTaskAsync(async () =>
            {
                await Faultline.Interception.SimTimeHooks.WaitAsync(sem);
                Sim.RecordSharedAccess("r", isWrite: true);
                order.Add("H3");
            });

            var t2 = h2.RunTaskAsync(async () =>
            {
                await h2.DelayAsync(TimeSpan.FromMilliseconds(5));
                Sim.RecordSharedAccess("r", isWrite: true);
                order.Add("H2");
            });

            var t1 = h1.RunTaskAsync(async () =>
            {
                await h1.DelayAsync(TimeSpan.FromMilliseconds(5));
                // Direct (unintercepted) Release relies on SimEngine.DrainPendingWaiters()
                // to wake H3 while H1's step is still active.
                sem.Release();
                order.Add("H1");
            });

            await Task.WhenAll(t1, t2, t3);

            if (order.IndexOf("H3") < order.IndexOf("H2"))
            {
                throw new InvalidOperationException($"Reached H3 before H2: {string.Join(",", order)}");
            }
        }

        var failure = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ExploreSchedules(
                Scenario,
                new SimScheduleExplorationOptions
                {
                    Seed = 1,
                    MaxPreemptions = 2,
                    MaxSchedules = 100,
                    Reduction = mode,
                }));

        Assert.Contains("Reached H3 before H2", failure.InnerException?.Message);
    }

    [Theory]
    [InlineData(SimScheduleReductionMode.DynamicPartialOrder)]
    [InlineData(SimScheduleReductionMode.Aggressive)]
    public void Dpor_OneSidedSyncYieldRace_ReverseHostOrderAndPlainReadBeforeYield_AreNeverPruned(SimScheduleReductionMode mode)
    {
        // 1. Reverse host order (reader registered before writer): ready-queue decision sees
        //    reader (HasSyncPreemption=false) before writer (HasSyncPreemption=true).
        static async Task ReverseOneSidedCrossHostScenario(SimWorld sim)
        {
            var inFlight = 0;
            var reader = sim.AddHost("reader");
            var writer = sim.AddHost("writer");

            var t1 = reader.RunTaskAsync(async () =>
            {
                await reader.DelayAsync(TimeSpan.FromMilliseconds(5));
                if (inFlight > 0)
                {
                    throw new InvalidOperationException("torn state observed");
                }
            });
            var t2 = writer.RunTaskAsync(async () =>
            {
                await writer.DelayAsync(TimeSpan.FromMilliseconds(5));
                inFlight++;
                Sim.Yield();
                inFlight--;
            });

            await Task.WhenAll(t1, t2);
        }

        var reverseFailure = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ExploreSchedules(
                ReverseOneSidedCrossHostScenario,
                new SimScheduleExplorationOptions
                {
                    Seed = 1,
                    MaxPreemptions = 2,
                    MaxSchedules = 50,
                    Reduction = mode,
                }));

        Assert.Contains("torn state observed", reverseFailure.InnerException?.Message, StringComparison.Ordinal);
        var reverseReplay = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ReplaySchedule(reverseFailure.ScheduleId, ReverseOneSidedCrossHostScenario));
        Assert.Equal(reverseFailure.ScheduleId, reverseReplay.ScheduleId);

        // 2. Plain read before Sim.Yield() raced against a non-yielding writer, plus a 3-way sibling
        //    sleep-set check ([L0, L1, L2]) ensuring L1 is not slept across L2.
        static async Task ThreeWayPlainReadBeforeYieldScenario(SimWorld sim)
        {
            var shared = 0;
            var order = new List<string>();
            var l0 = sim.AddHost("L0");
            var l1 = sim.AddHost("L1");
            var l2 = sim.AddHost("L2");
            var observedBeforeYield = -1;

            var t0 = l0.RunTaskAsync(async () =>
            {
                await l0.DelayAsync(TimeSpan.FromMilliseconds(5));
                Sim.RecordSharedAccess("r0", isWrite: true);
                order.Add("L0");
            });
            var t1 = l1.RunTaskAsync(async () =>
            {
                await l1.DelayAsync(TimeSpan.FromMilliseconds(5));
                observedBeforeYield = shared;
                order.Add("L1");
                Sim.Yield();
            });
            var t2 = l2.RunTaskAsync(async () =>
            {
                await l2.DelayAsync(TimeSpan.FromMilliseconds(5));
                Sim.RecordSharedAccess("r0", isWrite: true);
                shared = 99;
                order.Add("L2");
            });

            await Task.WhenAll(t0, t1, t2);

            if (observedBeforeYield == 99 && order.IndexOf("L1") < order.IndexOf("L0"))
            {
                throw new InvalidOperationException($"Reached L2,L1,L0 with observedBeforeYield=99: {string.Join(",", order)}");
            }
        }

        var siblingFailure = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ExploreSchedules(
                ThreeWayPlainReadBeforeYieldScenario,
                new SimScheduleExplorationOptions
                {
                    Seed = 1,
                    MaxPreemptions = 2,
                    MaxSchedules = 100,
                    Reduction = mode,
                }));

        Assert.Contains("observedBeforeYield=99", siblingFailure.InnerException?.Message, StringComparison.Ordinal);
        var siblingReplay = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ReplaySchedule(siblingFailure.ScheduleId, ThreeWayPlainReadBeforeYieldScenario));
        Assert.Equal(siblingFailure.ScheduleId, siblingReplay.ScheduleId);
    }

    [Theory]
    [InlineData(SimScheduleReductionMode.DynamicPartialOrder)]
    [InlineData(SimScheduleReductionMode.Aggressive)]
    public void Dpor_EnqueuedWorkBatchReordering_SameTickAndCoalescedTimers_IsNotPrunedUnderMaxPreemptions(SimScheduleReductionMode mode)
    {
        // 1. Same-tick batch RunTaskAsync spawning under MaxPreemptions=1:
        //    swapping hB before hA puts [b1, b2] ahead of [a1, a2] in 1 preemption.
        static async Task SameTickBatchSpawnScenario(SimWorld sim)
        {
            var order = new List<string>();
            var hA = sim.AddHost("hA");
            var hB = sim.AddHost("hB");

            var tA = hA.RunTaskAsync(async () =>
            {
                await hA.DelayAsync(TimeSpan.FromMilliseconds(5));
                var a1 = hA.RunTaskAsync(() =>
                {
                    Sim.RecordSharedAccess("w", isWrite: true);
                    order.Add("A1");
                    return Task.CompletedTask;
                });
                var a2 = hA.RunTaskAsync(() =>
                {
                    Sim.RecordSharedAccess("w", isWrite: true);
                    order.Add("A2");
                    return Task.CompletedTask;
                });
                await Task.WhenAll(a1, a2);
            });

            var tB = hB.RunTaskAsync(async () =>
            {
                await hB.DelayAsync(TimeSpan.FromMilliseconds(5));
                var b1 = hB.RunTaskAsync(() =>
                {
                    Sim.RecordSharedAccess("w", isWrite: true);
                    order.Add("B1");
                    return Task.CompletedTask;
                });
                var b2 = hB.RunTaskAsync(() =>
                {
                    Sim.RecordSharedAccess("w", isWrite: true);
                    order.Add("B2");
                    return Task.CompletedTask;
                });
                await Task.WhenAll(b1, b2);
            });

            await Task.WhenAll(tA, tB);

            var idxA1 = order.IndexOf("A1");
            if (order.IndexOf("B1") < idxA1 && order.IndexOf("B2") < idxA1)
            {
                throw new InvalidOperationException($"Reached B1 and B2 before A1: {string.Join(",", order)}");
            }
        }

        var spawnFailure = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ExploreSchedules(
                SameTickBatchSpawnScenario,
                new SimScheduleExplorationOptions
                {
                    Seed = 1,
                    MaxPreemptions = 1,
                    MaxSchedules = 50,
                    Reduction = mode,
                }));

        Assert.Contains("Reached B1 and B2 before A1", spawnFailure.InnerException?.Message, StringComparison.Ordinal);
        var spawnReplay = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ReplaySchedule(spawnFailure.ScheduleId, SameTickBatchSpawnScenario));
        Assert.Equal(spawnFailure.ScheduleId, spawnReplay.ScheduleId);

        // 2. Cross-tick coalesced simultaneous timer batches (CoalesceSimultaneousTimers = true, MaxPreemptions = 1):
        //    swapping hB before hA at T=5ms enqueues B's two T=10ms timers ahead of A's two T=10ms timers in 1 preemption.
        static async Task CrossTickCoalescedTimerBatchScenario(SimWorld sim)
        {
            var order = new List<string>();
            var hA = sim.AddHost("hA");
            var hB = sim.AddHost("hB");

            static async Task DelayedWriteAsync(SimHost host, string label, List<string> log)
            {
                await host.DelayAsync(TimeSpan.FromMilliseconds(5));
                Sim.RecordSharedAccess("w", isWrite: true);
                log.Add(label);
            }

            var tA = hA.RunTaskAsync(async () =>
            {
                await hA.DelayAsync(TimeSpan.FromMilliseconds(5));
                await Task.WhenAll(
                    DelayedWriteAsync(hA, "A1", order),
                    DelayedWriteAsync(hA, "A2", order));
            });

            var tB = hB.RunTaskAsync(async () =>
            {
                await hB.DelayAsync(TimeSpan.FromMilliseconds(5));
                await Task.WhenAll(
                    DelayedWriteAsync(hB, "B1", order),
                    DelayedWriteAsync(hB, "B2", order));
            });

            await Task.WhenAll(tA, tB);

            var idxA1 = order.IndexOf("A1");
            if (order.IndexOf("B1") < idxA1 && order.IndexOf("B2") < idxA1)
            {
                throw new InvalidOperationException($"Reached timer batch B1,B2 before A1: {string.Join(",", order)}");
            }
        }

        var timerFailure = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ExploreSchedules(
                CrossTickCoalescedTimerBatchScenario,
                new SimScheduleExplorationOptions
                {
                    Seed = 1,
                    MaxPreemptions = 1,
                    MaxSchedules = 50,
                    CoalesceSimultaneousTimers = true,
                    Reduction = mode,
                }));

        Assert.Contains("Reached timer batch B1,B2 before A1", timerFailure.InnerException?.Message, StringComparison.Ordinal);
        var timerReplay = Assert.Throws<SimScheduleFailureException>(() =>
            SimRunner.ReplaySchedule(timerFailure.ScheduleId, CrossTickCoalescedTimerBatchScenario));
        Assert.Equal(timerFailure.ScheduleId, timerReplay.ScheduleId);

        // 3. Independent batch-enqueuing hosts whose follow-up work never conflicts still collapse to 1 schedule.
        var independent = SimRunner.ExploreSchedules(
            async sim =>
            {
                var hA = sim.AddHost("indA");
                var hA1 = sim.AddHost("indA1");
                var hA2 = sim.AddHost("indA2");
                var hB = sim.AddHost("indB");
                var hB1 = sim.AddHost("indB1");
                var hB2 = sim.AddHost("indB2");

                var tA = hA.RunTaskAsync(async () =>
                {
                    await hA.DelayAsync(TimeSpan.FromMilliseconds(5));
                    var a1 = hA1.RunTaskAsync(() => hA1.DelayAsync(TimeSpan.FromMilliseconds(5)));
                    var a2 = hA2.RunTaskAsync(() => hA2.DelayAsync(TimeSpan.FromMilliseconds(5)));
                    await Task.WhenAll(a1, a2);
                });
                var tB = hB.RunTaskAsync(async () =>
                {
                    await hB.DelayAsync(TimeSpan.FromMilliseconds(5));
                    var b1 = hB1.RunTaskAsync(() => hB1.DelayAsync(TimeSpan.FromMilliseconds(5)));
                    var b2 = hB2.RunTaskAsync(() => hB2.DelayAsync(TimeSpan.FromMilliseconds(5)));
                    await Task.WhenAll(b1, b2);
                });

                await Task.WhenAll(tA, tB);
            },
            new SimScheduleExplorationOptions
            {
                Seed = 1,
                MaxPreemptions = 1,
                MaxSchedules = 50,
                Reduction = mode,
            });

        Assert.Equal(1, independent.SchedulesExplored);
    }

    [Theory]
    [InlineData(SimScheduleReductionMode.DynamicPartialOrder)]
    [InlineData(SimScheduleReductionMode.Aggressive)]
    public void Dpor_DirectSimRandomCalls_WorldAndHostRandom_RecordDependencies(SimScheduleReductionMode mode)
    {
        // 1. Direct world.Random calls across distinct hosts conflict on SharedRandom.
        var worldRandomPairs = new HashSet<string>(StringComparer.Ordinal);
        SimRunner.ExploreSchedules(
            async sim =>
            {
                var r1 = -1;
                var r2 = -1;
                var h1 = sim.AddHost("h1");
                var h2 = sim.AddHost("h2");

                var t1 = h1.RunTaskAsync(async () =>
                {
                    await h1.DelayAsync(TimeSpan.FromMilliseconds(5));
                    r1 = sim.Random.NextInt(100_000);
                });
                var t2 = h2.RunTaskAsync(async () =>
                {
                    await h2.DelayAsync(TimeSpan.FromMilliseconds(5));
                    r2 = sim.Random.NextInt(100_000);
                });

                await Task.WhenAll(t1, t2);
                worldRandomPairs.Add($"{r1}:{r2}");
            },
            new SimScheduleExplorationOptions
            {
                Seed = 7,
                MaxPreemptions = 1,
                MaxSchedules = 50,
                Reduction = mode,
            });

        Assert.Equal(2, worldRandomPairs.Count);

        // 2. Direct world.Random call racing against variable-latency network delivery (which draws from engine.Random).
        var rngVsNetOutcomes = new HashSet<string>(StringComparer.Ordinal);
        SimRunner.ExploreSchedules(
            async sim =>
            {
                sim.Network.DefaultLink.MinLatency = TimeSpan.FromMilliseconds(1);
                sim.Network.DefaultLink.MaxLatency = TimeSpan.FromMilliseconds(50);
                var roll = -1;
                TimeSpan receivedAt = default;
                var h1 = sim.AddHost("rng-caller");
                var sender = sim.AddHost("sender");
                var receiver = sim.AddHost("receiver");
                using var tx = sender.BindUdp(9300);
                using var rx = receiver.BindUdp(9301);

                var rxTask = receiver.RunTaskAsync(async () =>
                {
                    _ = await rx.ReceiveFromAsync();
                    receivedAt = sim.Elapsed;
                });
                var t1 = h1.RunTaskAsync(async () =>
                {
                    await h1.DelayAsync(TimeSpan.FromMilliseconds(5));
                    roll = sim.Random.NextInt(100_000);
                });
                var t2 = sender.RunTaskAsync(async () =>
                {
                    await sender.DelayAsync(TimeSpan.FromMilliseconds(5));
                    await tx.SendToAsync("receiver", 9301, new byte[] { 1 });
                });

                await Task.WhenAll(rxTask, t1, t2);
                rngVsNetOutcomes.Add($"{roll}:{receivedAt.Ticks}");
            },
            new SimScheduleExplorationOptions
            {
                Seed = 7,
                MaxPreemptions = 1,
                MaxSchedules = 50,
                Reduction = mode,
            });

        Assert.True(rngVsNetOutcomes.Count >= 2, $"Expected >=2 distinct (roll, arrival) pairs, got {rngVsNetOutcomes.Count}.");

        // 3. Direct host.Random calls from two tasks on the same host conflict under Aggressive mode too.
        var hostRandomPairs = new HashSet<string>(StringComparer.Ordinal);
        SimRunner.ExploreSchedules(
            async sim =>
            {
                var r1 = -1;
                var r2 = -1;
                var h = sim.AddHost("shared-host");

                var t1 = h.RunTaskAsync(async () =>
                {
                    await h.DelayAsync(TimeSpan.FromMilliseconds(5));
                    r1 = h.Random.NextInt(100_000);
                });
                var t2 = h.RunTaskAsync(async () =>
                {
                    await h.DelayAsync(TimeSpan.FromMilliseconds(5));
                    r2 = h.Random.NextInt(100_000);
                });

                await Task.WhenAll(t1, t2);
                hostRandomPairs.Add($"{r1}:{r2}");
            },
            new SimScheduleExplorationOptions
            {
                Seed = 7,
                MaxPreemptions = 1,
                MaxSchedules = 50,
                Reduction = mode,
            });

        Assert.Equal(2, hostRandomPairs.Count);

        // 4. Independent per-host host.Random calls across distinct hosts still commute cleanly.
        var independentHostRandom = SimRunner.ExploreSchedules(
            async sim =>
            {
                var h1 = sim.AddHost("rng-a");
                var h2 = sim.AddHost("rng-b");

                var t1 = h1.RunTaskAsync(async () =>
                {
                    await h1.DelayAsync(TimeSpan.FromMilliseconds(5));
                    _ = h1.Random.NextInt(100_000);
                });
                var t2 = h2.RunTaskAsync(async () =>
                {
                    await h2.DelayAsync(TimeSpan.FromMilliseconds(5));
                    _ = h2.Random.NextInt(100_000);
                });

                await Task.WhenAll(t1, t2);
            },
            new SimScheduleExplorationOptions
            {
                Seed = 7,
                MaxPreemptions = 1,
                MaxSchedules = 50,
                Reduction = mode,
            });

        Assert.Equal(1, independentHostRandom.SchedulesExplored);
    }

    [Theory]
    [InlineData(SimScheduleReductionMode.DynamicPartialOrder)]
    [InlineData(SimScheduleReductionMode.Aggressive)]
    public void Dpor_SemaphoreWaitTimeoutAndCancel_VsRelease_ExploresBothOutcomes(SimScheduleReductionMode mode)
    {
        // 1. WaitAsync(timeout) vs Release race: DPOR explores both timeout-first and acquire-first.
        var timeoutOutcomes = new HashSet<(bool AcquiredA, bool AcquiredB)>();
        SimRunner.ExploreSchedules(
            async sim =>
            {
                using var sem = new SemaphoreSlim(0, 1);
                var acquiredA = false;
                var acquiredB = false;

                var hA = sim.AddHost("waiter-a");
                var hB = sim.AddHost("waiter-b");
                var hC = sim.AddHost("releaser");

                var tA = hA.RunTaskAsync(async () =>
                {
                    acquiredA = await SimTimeHooks.WaitAsync(sem, TimeSpan.FromMilliseconds(5));
                });
                var tB = hB.RunTaskAsync(async () =>
                {
                    acquiredB = await SimTimeHooks.WaitAsync(sem, TimeSpan.FromMilliseconds(20));
                });
                var tC = hC.RunTaskAsync(async () =>
                {
                    await hC.DelayAsync(TimeSpan.FromMilliseconds(5));
                    SimTimeHooks.Release(sem);
                });

                await Task.WhenAll(tA, tB, tC);
                timeoutOutcomes.Add((acquiredA, acquiredB));
            },
            new SimScheduleExplorationOptions
            {
                Seed = 1,
                MaxPreemptions = 2,
                MaxSchedules = 100,
                Reduction = mode,
            });

        Assert.Contains((false, true), timeoutOutcomes);
        Assert.Contains((true, false), timeoutOutcomes);

        // 2. WaitAsync(CancellationToken) vs Release race: DPOR explores both cancel-first and acquire-first.
        var cancelOutcomes = new HashSet<(bool AcquiredA, bool AcquiredB)>();
        SimRunner.ExploreSchedules(
            async sim =>
            {
                using var sem = new SemaphoreSlim(0, 1);
                using var cts = new CancellationTokenSource();
                var acquiredA = false;
                var acquiredB = false;

                var hA = sim.AddHost("waiter-a");
                var hB = sim.AddHost("waiter-b");
                var hC = sim.AddHost("releaser");
                var hD = sim.AddHost("canceller");

                var tA = hA.RunTaskAsync(async () =>
                {
                    try
                    {
                        await SimTimeHooks.WaitAsync(sem, cts.Token);
                        acquiredA = true;
                    }
                    catch (OperationCanceledException)
                    {
                        acquiredA = false;
                    }
                });
                var tB = hB.RunTaskAsync(async () =>
                {
                    acquiredB = await SimTimeHooks.WaitAsync(sem, TimeSpan.FromMilliseconds(20));
                });
                var tD = hD.RunTaskAsync(async () =>
                {
                    await hD.DelayAsync(TimeSpan.FromMilliseconds(5));
                    cts.Cancel();
                });
                var tC = hC.RunTaskAsync(async () =>
                {
                    await hC.DelayAsync(TimeSpan.FromMilliseconds(5));
                    SimTimeHooks.Release(sem);
                });

                await Task.WhenAll(tA, tB, tC, tD);
                cancelOutcomes.Add((acquiredA, acquiredB));
            },
            new SimScheduleExplorationOptions
            {
                Seed = 1,
                MaxPreemptions = 2,
                MaxSchedules = 100,
                Reduction = mode,
            });

        Assert.Contains((false, true), cancelOutcomes);
        Assert.Contains((true, false), cancelOutcomes);
    }

    [Theory]
    [InlineData(SimScheduleReductionMode.DynamicPartialOrder)]
    [InlineData(SimScheduleReductionMode.Aggressive)]
    public void Dpor_FileSystemCrash_VsCrossHostFileRead_ExploresBothOutcomes(SimScheduleReductionMode mode)
    {
        var existsOutcomes = new HashSet<bool>();
        SimRunner.ExploreSchedules(
            async sim =>
            {
                var db = sim.AddHost("db");
                var inspector = sim.AddHost("inspector");
                var nemesis = sim.AddHost("nemesis");
                db.FileSystem.Config.MinLatency = TimeSpan.Zero;
                db.FileSystem.Config.MaxLatency = TimeSpan.Zero;

                await db.FileSystem.WriteAllTextAsync("wal.log", "unflushed", flush: false);

                var exists = false;
                var inspectTask = inspector.RunTaskAsync(async () =>
                {
                    await inspector.DelayAsync(TimeSpan.FromMilliseconds(5));
                    exists = db.FileSystem.Exists("wal.log");
                });
                var crashTask = nemesis.RunTaskAsync(async () =>
                {
                    await nemesis.DelayAsync(TimeSpan.FromMilliseconds(5));
                    db.Crash();
                });

                await Task.WhenAll(inspectTask, crashTask);
                existsOutcomes.Add(exists);
            },
            new SimScheduleExplorationOptions
            {
                Seed = 1,
                MaxPreemptions = 1,
                MaxSchedules = 50,
                Reduction = mode,
            });

        Assert.Contains(true, existsOutcomes);
        Assert.Contains(false, existsOutcomes);

        var readOutcomes = new HashSet<bool>();
        SimRunner.ExploreSchedules(
            async sim =>
            {
                var db = sim.AddHost("db");
                var inspector = sim.AddHost("inspector");
                var nemesis = sim.AddHost("nemesis");
                db.FileSystem.Config.MinLatency = TimeSpan.Zero;
                db.FileSystem.Config.MaxLatency = TimeSpan.Zero;

                await db.FileSystem.WriteAllTextAsync("wal.log", "unflushed", flush: false);

                var readSucceeded = false;
                var inspectTask = inspector.RunTaskAsync(async () =>
                {
                    await inspector.DelayAsync(TimeSpan.FromMilliseconds(5));
                    try
                    {
                        _ = await db.FileSystem.ReadAllTextAsync("wal.log");
                        readSucceeded = true;
                    }
                    catch (FileNotFoundException)
                    {
                        readSucceeded = false;
                    }
                });
                var crashTask = nemesis.RunTaskAsync(async () =>
                {
                    await nemesis.DelayAsync(TimeSpan.FromMilliseconds(5));
                    db.Crash();
                });

                await Task.WhenAll(inspectTask, crashTask);
                readOutcomes.Add(readSucceeded);
            },
            new SimScheduleExplorationOptions
            {
                Seed = 1,
                MaxPreemptions = 2,
                MaxSchedules = 50,
                Reduction = mode,
            });

        Assert.Contains(true, readOutcomes);
        Assert.Contains(false, readOutcomes);
    }

    [Theory]
    [InlineData(SimScheduleReductionMode.DynamicPartialOrder)]
    [InlineData(SimScheduleReductionMode.Aggressive)]
    public void Dpor_NetworkReadAcceptReceiveCancel_VsDelivery_ExploresBothOutcomes(SimScheduleReductionMode mode)
    {
        // 1. SimStream.ReadAsync cancel vs DeliverChunk race.
        var streamOutcomes = new HashSet<bool>();
        SimRunner.ExploreSchedules(
            async sim =>
            {
                sim.Network.DefaultLink.MinLatency = TimeSpan.Zero;
                sim.Network.DefaultLink.MaxLatency = TimeSpan.Zero;
                var server = sim.AddHost("server");
                var client = sim.AddHost("client");
                var canceller = sim.AddHost("canceller");

                using var listener = server.Listen(8120);
                var acceptTask = listener.AcceptAsync();
                using var clientStream = await client.ConnectAsync("server", 8120);
                using var serverStream = await acceptTask;
                using var cts = new CancellationTokenSource();

                var readData = false;
                var serverTask = server.RunTaskAsync(async () =>
                {
                    var buf = new byte[4];
                    try
                    {
                        var n = await serverStream.ReadAsync(buf, cts.Token);
                        readData = n > 0;
                    }
                    catch (OperationCanceledException)
                    {
                        readData = false;
                    }
                });
                var cancelTask = canceller.RunTaskAsync(async () =>
                {
                    await canceller.DelayAsync(TimeSpan.FromMilliseconds(5));
                    cts.Cancel();
                });
                var writeTask = client.RunTaskAsync(async () =>
                {
                    await client.DelayAsync(TimeSpan.FromMilliseconds(5));
                    await clientStream.WriteAsync(new byte[] { 1, 2 });
                });

                await Task.WhenAll(serverTask, cancelTask, writeTask);
                streamOutcomes.Add(readData);
            },
            new SimScheduleExplorationOptions
            {
                Seed = 1,
                MaxPreemptions = 2,
                MaxSchedules = 100,
                Reduction = mode,
            });

        Assert.Contains(true, streamOutcomes);
        Assert.Contains(false, streamOutcomes);

        // 2. SimListener.AcceptAsync cancel vs ConnectAsync/EnqueueIncoming race.
        var acceptOutcomes = new HashSet<bool>();
        SimRunner.ExploreSchedules(
            async sim =>
            {
                sim.Network.DefaultLink.MinLatency = TimeSpan.FromMilliseconds(5);
                sim.Network.DefaultLink.MaxLatency = TimeSpan.FromMilliseconds(5);
                var server = sim.AddHost("server");
                var client = sim.AddHost("client");
                var canceller = sim.AddHost("canceller");

                using var listener = server.Listen(8121);
                using var cts = new CancellationTokenSource();

                var accepted = false;
                var serverTask = server.RunTaskAsync(async () =>
                {
                    try
                    {
                        using var s = await listener.AcceptAsync(cts.Token);
                        accepted = true;
                    }
                    catch (OperationCanceledException)
                    {
                        accepted = false;
                    }
                });
                var cancelTask = canceller.RunTaskAsync(async () =>
                {
                    await canceller.DelayAsync(TimeSpan.FromMilliseconds(5));
                    cts.Cancel();
                });
                var connectTask = client.RunTaskAsync(async () =>
                {
                    using var s = await client.ConnectAsync("server", 8121);
                });

                await Task.WhenAll(serverTask, cancelTask, connectTask);
                acceptOutcomes.Add(accepted);
            },
            new SimScheduleExplorationOptions
            {
                Seed = 1,
                MaxPreemptions = 3,
                MaxSchedules = 100,
                Reduction = mode,
            });

        Assert.Contains(true, acceptOutcomes);
        Assert.Contains(false, acceptOutcomes);

        // 3. SimUdpSocket.ReceiveFromAsync cancel vs Deliver race.
        var udpOutcomes = new HashSet<bool>();
        SimRunner.ExploreSchedules(
            async sim =>
            {
                sim.Network.DefaultLink.MinLatency = TimeSpan.Zero;
                sim.Network.DefaultLink.MaxLatency = TimeSpan.Zero;
                var server = sim.AddHost("server");
                var client = sim.AddHost("client");
                var canceller = sim.AddHost("canceller");

                using var rx = server.BindUdp(8122);
                using var tx = client.BindUdp(8123);
                using var cts = new CancellationTokenSource();

                var received = false;
                var serverTask = server.RunTaskAsync(async () =>
                {
                    try
                    {
                        _ = await rx.ReceiveFromAsync(cts.Token);
                        received = true;
                    }
                    catch (OperationCanceledException)
                    {
                        received = false;
                    }
                });
                var cancelTask = canceller.RunTaskAsync(async () =>
                {
                    await canceller.DelayAsync(TimeSpan.FromMilliseconds(5));
                    cts.Cancel();
                });
                var sendTask = client.RunTaskAsync(async () =>
                {
                    await client.DelayAsync(TimeSpan.FromMilliseconds(5));
                    await tx.SendToAsync("server", 8122, new byte[] { 9 });
                });

                await Task.WhenAll(serverTask, cancelTask, sendTask);
                udpOutcomes.Add(received);
            },
            new SimScheduleExplorationOptions
            {
                Seed = 1,
                MaxPreemptions = 2,
                MaxSchedules = 100,
                Reduction = mode,
            });

        Assert.Contains(true, udpOutcomes);
        Assert.Contains(false, udpOutcomes);
    }

    [Theory]
    [InlineData(SimScheduleReductionMode.DynamicPartialOrder)]
    [InlineData(SimScheduleReductionMode.Aggressive)]
    public void Dpor_TimerFire_VsDisposeAndChange_ExploresBothOutcomes(SimScheduleReductionMode mode)
    {
        // 1. SimTimerHooks.CreateTimer callback vs SimTimerHooks.Dispose race.
        var disposeOutcomes = new HashSet<bool>();
        SimRunner.ExploreSchedules(
            async sim =>
            {
                var hA = sim.AddHost("timer-host");
                var hB = sim.AddHost("disposer");
                var fired = false;
                Timer? timer = null;

                await hA.RunTaskAsync(() =>
                {
                    timer = SimTimerHooks.CreateTimer(_ => fired = true, null, 5, Timeout.Infinite);
                    return Task.CompletedTask;
                });

                var disposeTask = hB.RunTaskAsync(async () =>
                {
                    await hB.DelayAsync(TimeSpan.FromMilliseconds(5));
                    SimTimerHooks.Dispose(timer!);
                });

                await disposeTask;
                await sim.DelayAsync(TimeSpan.FromMilliseconds(5));
                disposeOutcomes.Add(fired);
            },
            new SimScheduleExplorationOptions
            {
                Seed = 1,
                MaxPreemptions = 2,
                MaxSchedules = 100,
                Reduction = mode,
            });

        Assert.Contains(true, disposeOutcomes);
        Assert.Contains(false, disposeOutcomes);

        // 2. SimTimerHooks.CreateTimer callback vs SimTimerHooks.Change(Infinite) race.
        var changeOutcomes = new HashSet<bool>();
        SimRunner.ExploreSchedules(
            async sim =>
            {
                var hA = sim.AddHost("timer-host");
                var hB = sim.AddHost("changer");
                var fired = false;
                Timer? timer = null;

                await hA.RunTaskAsync(() =>
                {
                    timer = SimTimerHooks.CreateTimer(_ => fired = true, null, 5, Timeout.Infinite);
                    return Task.CompletedTask;
                });

                var changeTask = hB.RunTaskAsync(async () =>
                {
                    await hB.DelayAsync(TimeSpan.FromMilliseconds(5));
                    SimTimerHooks.Change(timer!, Timeout.Infinite, Timeout.Infinite);
                });

                await changeTask;
                await sim.DelayAsync(TimeSpan.FromMilliseconds(5));
                SimTimerHooks.Dispose(timer!);
                changeOutcomes.Add(fired);
            },
            new SimScheduleExplorationOptions
            {
                Seed = 1,
                MaxPreemptions = 2,
                MaxSchedules = 100,
                Reduction = mode,
            });

        Assert.Contains(true, changeOutcomes);
        Assert.Contains(false, changeOutcomes);

        // 3. SimClock.CreateTimer (ITimer) callback vs Dispose race.
        var clockTimerOutcomes = new HashSet<bool>();
        SimRunner.ExploreSchedules(
            async sim =>
            {
                var hA = sim.AddHost("clock-timer-host");
                var hB = sim.AddHost("disposer");
                var fired = false;
                ITimer? timer = null;

                await hA.RunTaskAsync(() =>
                {
                    timer = hA.Clock.CreateTimer(_ => fired = true, null, TimeSpan.FromMilliseconds(5), Timeout.InfiniteTimeSpan);
                    return Task.CompletedTask;
                });

                var disposeTask = hB.RunTaskAsync(async () =>
                {
                    await hB.DelayAsync(TimeSpan.FromMilliseconds(5));
                    timer!.Dispose();
                });

                await disposeTask;
                await sim.DelayAsync(TimeSpan.FromMilliseconds(5));
                clockTimerOutcomes.Add(fired);
            },
            new SimScheduleExplorationOptions
            {
                Seed = 1,
                MaxPreemptions = 2,
                MaxSchedules = 100,
                Reduction = mode,
            });

        Assert.Contains(true, clockTimerOutcomes);
        Assert.Contains(false, clockTimerOutcomes);
    }
}
