using Faultline;
using Faultline.Testing;

namespace Faultline.Tests;

[Collection("EnvVarTests")]
public sealed class SimTestingAndTraceTests
{
    [Theory]
    [SimSeeds(Count = 10, Start = 100)]
    public void SimSeedsTheory_ExploresMultipleDeterministicSeeds(ulong seed)
    {
        var world = SimRunner.Replay(seed, async sim =>
        {
            var host = sim.AddHost("worker", async h =>
            {
                await h.DelayAsync(TimeSpan.FromSeconds(2));
            });

            await sim.DelayAsync(TimeSpan.FromSeconds(5));
            Assert.False(host.IsRunning);
        });

        Assert.Equal(seed, world.Seed);
        Assert.NotNull(world.Trace);
        Assert.Contains("worker | host: started", world.Trace.FormatTail(), StringComparison.Ordinal);
    }

    [Fact]
    public void SimRunnerExplore_CapturesFailingSeedAndTraceTail()
    {
        var ex = Assert.Throws<SimRunFailureException>(() =>
        {
            SimRunner.Explore(seedCount: 20, startSeed: 1, scenario: async sim =>
            {
                sim.AddHost("alpha");
                sim.Network.Partition("alpha", "beta");
                await sim.DelayAsync(TimeSpan.FromSeconds(1));

                if (sim.Seed == 7)
                {
                    throw new InvalidOperationException("Simulated invariant violation");
                }
            });
        });

        Assert.Equal(7UL, ex.Seed);
        Assert.IsType<InvalidOperationException>(ex.InnerException);
        Assert.Contains("SimRunner.Replay(7UL", ex.Message, StringComparison.Ordinal);
        Assert.NotNull(ex.TraceTail);
        Assert.Contains("partition alpha -> beta", ex.TraceTail, StringComparison.Ordinal);
    }

    [Fact]
    public void SimRunnerAssertDeterministic_PassesForDeterministicScenario()
    {
        var result = SimRunner.AssertDeterministic(seed: 555, async sim =>
        {
            await sim.DelayAsync(TimeSpan.FromSeconds(3));
            return sim.Random.NextGuid();
        }, runs: 5);

        Assert.NotEqual(Guid.Empty, result);
    }

    [Fact]
    public void SimTrace_RespectsBoundedCapacity()
    {
        var trace = new SimTrace(capacity: 3);
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        for (var i = 1; i <= 5; i++)
        {
            trace.Record(i, start + TimeSpan.FromSeconds(i), "node-1", "test", $"event-{i}");
        }

        Assert.Equal(3, trace.Count);
        var formatted = trace.FormatTail(10);
        Assert.DoesNotContain("event-1", formatted, StringComparison.Ordinal);
        Assert.DoesNotContain("event-2", formatted, StringComparison.Ordinal);
        Assert.Contains("event-3", formatted, StringComparison.Ordinal);
        Assert.Contains("event-5", formatted, StringComparison.Ordinal);
    }

    [Fact]
    public void FaultlineTestingCore_HasNoXunitDependencyAndProvidesSimSeedsHelpers()
    {
        var coreAssembly = typeof(SimRunner).Assembly;
        Assert.Equal("Faultline.Testing.Core", coreAssembly.GetName().Name);
        Assert.DoesNotContain(
            coreAssembly.GetReferencedAssemblies(),
            r => r.Name is not null && r.Name.StartsWith("xunit", StringComparison.OrdinalIgnoreCase));

        // Faultline.Testing preserves binary compatibility via TypeForwardedTo.
        var xunitTestingAssembly = typeof(SimSeedsAttribute).Assembly;
        Assert.Equal("Faultline.Testing", xunitTestingAssembly.GetName().Name);
        Assert.Equal(typeof(SimRunner), xunitTestingAssembly.GetType("Faultline.Testing.SimRunner", throwOnError: true));
        Assert.Equal(typeof(SimFaultSweepContext), xunitTestingAssembly.GetType("Faultline.Testing.SimFaultSweepContext", throwOnError: true));
        Assert.Equal(typeof(SimFaultSweepOptions), xunitTestingAssembly.GetType("Faultline.Testing.SimFaultSweepOptions", throwOnError: true));
        Assert.Equal(typeof(SimScheduleExplorationOptions), xunitTestingAssembly.GetType("Faultline.Testing.SimScheduleExplorationOptions", throwOnError: true));
        Assert.Equal(typeof(SimScheduleExplorationResult), xunitTestingAssembly.GetType("Faultline.Testing.SimScheduleExplorationResult", throwOnError: true));
        Assert.Equal(typeof(SimScheduleFailureException), xunitTestingAssembly.GetType("Faultline.Testing.SimScheduleFailureException", throwOnError: true));

        // SimSeeds helpers for xUnit v3 / NUnit / MSTest / TUnit [MemberData].
        Assert.Equal([10UL, 11UL, 12UL], SimSeeds.Range(count: 3, start: 10).ToArray());
        Assert.Equal([1UL, 2UL], SimSeeds.Rows(count: 2, start: 1).Select(r => (ulong)r[0]).ToArray());
        Assert.Equal([7UL, 42UL], SimSeeds.Rows(7UL, 42UL).Select(r => (ulong)r[0]).ToArray());
        Assert.Throws<ArgumentOutOfRangeException>(() => SimSeeds.Range(count: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => SimSeeds.Rows(count: -1));
    }
}
