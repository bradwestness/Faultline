using Faultline;
using Faultline.Samples.LeaderElection;
using Faultline.Samples.WriteAheadLog;
using Faultline.Testing;

namespace Faultline.Tests;

public sealed class SamplesTests
{
    [Theory]
    [SimSeeds(Count = 10, Start = 1)]
    public void WriteAheadLog_SurvivesCrashAndTruncatesTornTail(ulong seed)
    {
        SimRunner.Replay(seed, async sim =>
        {
            var host = sim.AddHost("storage");
            host.FileSystem.Config.TornWriteProbability = 1.0;

            var store = new WalStore(host.FileSystem);
            await store.PutAsync("alpha", "1", flush: true);
            await store.PutAsync("beta", "2", flush: true);

            // Unflushed write that will tear when the host crashes.
            await store.PutAsync("gamma", "uncommitted-value-that-will-tear", flush: false);

            host.Crash();

            var recovered = new WalStore(host.FileSystem);
            await recovered.RecoverAsync();

            Assert.Equal("1", recovered.State["alpha"]);
            Assert.Equal("2", recovered.State["beta"]);
            Assert.False(recovered.State.ContainsKey("gamma"));
            Assert.True(recovered.TruncatedTailBytes > 0);
        });
    }

    [Theory]
    [SimSeeds(Count = 10, Start = 1)]
    public void LeaderElection_ElectsSingleLeader_SurvivesPartitionAndCrash(ulong seed)
    {
        SimRunner.Replay(seed, async sim =>
        {
            string[] names = ["node-a", "node-b", "node-c"];
            var nodes = names.ToDictionary(
                n => n,
                n => new ElectionNode(n, names.Where(p => p != n).ToArray()));

            var hosts = names.ToDictionary(
                n => n,
                n => sim.AddHost(n, h => nodes[n].RunAsync(h)));

            // 1. Wait for initial leader election.
            await sim.DelayAsync(TimeSpan.FromSeconds(2));
            var initialLeaders = nodes.Values.Where(n => n.Role == ElectionRole.Leader).ToArray();
            Assert.Single(initialLeaders);
            var firstLeader = initialLeaders[0].Name;

            // 2. Isolate the leader — it must step down and the remaining majority must elect a new leader.
            sim.Network.Isolate(firstLeader);
            await sim.DelayAsync(TimeSpan.FromSeconds(2));

            Assert.NotEqual(ElectionRole.Leader, nodes[firstLeader].Role);
            var majorityLeaders = nodes.Values
                .Where(n => n.Name != firstLeader && n.Role == ElectionRole.Leader)
                .ToArray();
            Assert.Single(majorityLeaders);
            var secondLeader = majorityLeaders[0].Name;

            // 3. Heal network, crash the current leader, and verify cluster elects a new leader.
            sim.Network.HealAll();
            hosts[secondLeader].Crash();
            await sim.DelayAsync(TimeSpan.FromSeconds(2));

            var postCrashLeaders = nodes.Values
                .Where(n => n.Name != secondLeader && n.Role == ElectionRole.Leader)
                .ToArray();
            Assert.Single(postCrashLeaders);

            // Clean shutdown.
            foreach (var h in hosts.Values)
            {
                h.Crash();
            }
        });
    }

    [Fact]
    public void LeaderElection_UnderChaosProfiles_MaintainsBoundedLivenessAcross100Seeds()
    {
        string[] names = ["node-a", "node-b", "node-c"];
        var chaos = SimFaultSchedule.Combine(
            SimChaosProfiles.AsymmetricSplitBrain(["node-a"], ["node-b", "node-c"], TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)),
            SimChaosProfiles.ClockSkewStorm(names, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(200)));

        SimRunner.ExploreWithSchedule(
            seedCount: 100,
            chaos,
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
                    TimeSpan.FromSeconds(4),
                    "single leader recovered after chaos");

                foreach (var h in hosts.Values)
                {
                    h.Crash();
                }
            },
            startSeed: 1000);
    }

    [Fact]
    public void WriteAheadLog_SurvivesExceptionSweepAcrossEveryAwait()
    {
        var result = SimRunner.SweepException(
            scenario: async sim =>
            {
                var host = sim.AddHost("wal-host");
                var store = new WalStore(host.FileSystem);
                await store.PutAsync("k1", "v1", flush: true);
                await store.PutAsync("k2", "v2", flush: true);
                await store.RecoverAsync();
            },
            exceptionFactory: () => new IOException("injected disk error"),
            verifyCleanup: async sim => await sim.WaitForQuiescenceAsync(),
            seed: 42);

        Assert.True(result.TestedPoints >= 3);
    }
}
