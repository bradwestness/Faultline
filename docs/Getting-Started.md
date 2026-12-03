# Getting Started

## Running a Simulation

> **Test framework compatibility:** Reference `Faultline.Testing.Core` in **xUnit v3**, **NUnit**, **MSTest**, or **TUnit** projects for the zero-dependency `SimRunner`, `SimChaosProfiles`, `SimFaultSchedule`, and `SimSeeds` helpers without pulling in xUnit v2. Existing **xUnit v2** projects can continue referencing `Faultline.Testing` (which includes `[SimSeeds]` and forwards all core types).

Create a `SimWorld` with a fixed `ulong` seed and run your async scenario inside `world.Run(...)`:

```csharp
using Faultline;

var world = new SimWorld(new SimWorldOptions
{
    Seed = 42,
    StartTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
});

world.Run(async sim =>
{
    sim.AddHost("node-a", async host =>
    {
        await host.DelayAsync(TimeSpan.FromSeconds(5));
        // host.Clock.UtcNow is 2026-01-01T00:00:05Z
    });

    await sim.DelayAsync(TimeSpan.FromSeconds(10));
});
```

## Transparent IL Rewriting

To run **unmodified** production code (using `DateTime.UtcNow`, `Task.Delay`, `Task.Run`, `Random.Shared`, `new Random()`, `Guid.NewGuid()`) without referencing Faultline in your production project:

1. Keep your production project completely free of Faultline references.
2. In your test project, import `build/Faultline.targets` and list the target assemblies:

```xml
<PropertyGroup>
  <FaultlineRewriteAssemblies>MyProductionAssembly</FaultlineRewriteAssemblies>
</PropertyGroup>

<Import Project="..\..\build\Faultline.targets" />
```

On build, `Faultline.Rewriter` instruments `MyProductionAssembly.dll` in the test output directory. Outside a `SimWorld`, every rewritten call transparently passes through to the real .NET BCL.

## Liveness & Bounded-Progress Assertions

`SimDeadlockException` only fires when the simulation has no ready continuations and no pending timers at all — a single background heartbeat timer hides lost-wakeup and stuck-after-resume bugs from deadlock detection.

Use `SimWorld`'s liveness assertions to catch stalls deterministically with full trace diagnostics (`SimLivenessException`):

```csharp
// 1. Bounded-progress: condition or task must complete within virtual time T
await sim.AssertProgressAsync(
    () => cluster.Leader is not null,
    within: TimeSpan.FromSeconds(5),
    description: "a leader should be elected");

var reply = await sim.AssertProgressAsync(rpcTask, TimeSpan.FromSeconds(2), "RPC reply");

// 2. Quiescence with outstanding work: must complete before only idle timers remain
await sim.AssertProgressBeforeQuiescenceAsync(
    () => waiter.Task.IsCompleted,
    description: "waiter must be signaled before quiescence");

// 3. Drain all ready continuations and in-flight network/disk I/O without firing idle timers
await sim.WaitForQuiescenceAsync();
```

## Cancellation & Exception Sweeps at Every Await

Cleanup bugs (leaked permits, undisposed leases/gates, unobserved task faults) often only trigger when cancellation or an I/O exception lands at one specific `await` boundary. Use `SimRunner.SweepCancellation` and `SimRunner.SweepException` to exhaustively fault every await point `N = 1..M` and assert cleanup invariants:

```csharp
using Faultline.Testing;

// Cancels the CancellationToken at every await point N = 1..M
SimRunner.SweepCancellation(
    scenario: async (sim, ct) => await RunOperationAsync(sim, ct),
    verifyCleanup: async sim =>
    {
        await sim.WaitForQuiescenceAsync();
        Assert.Equal(0, activeLeases);
    },
    seed: 42);

// Throws a configured exception at every simulated await point N = 1..M
SimRunner.SweepException(
    scenario: async sim => await RunOperationAsync(sim, CancellationToken.None),
    exceptionFactory: () => new IOException("injected fault"),
    verifyCleanup: _ => Assert.Equal(0, openHandles),
    seed: 42);
```

On the first failure, Faultline replays that exact `(seed, N)` with tracing enabled and throws `SimFaultSweepFailureException` with the failing `FaultPoint`, `AwaitSite`, and trace tail.

## Seed Shrinking & Minimal Repro Timelines

When a long chaos schedule or multi-seed exploration fails, use `SimRunner.ShrinkFaultSchedule` (delta debugging / `ddmin`) to strip away irrelevant faults and `SimRunner.FindShortestFailure` to locate the shortest failing seed:

```csharp
using Faultline.Testing;

var schedule = new SimFaultSchedule([
    SimFaultAction.Partition(TimeSpan.FromSeconds(1), "n1", "n2"),
    SimFaultAction.SetDropRate(TimeSpan.FromSeconds(2), "n2", "n3", 0.3),
    SimFaultAction.Crash(TimeSpan.FromSeconds(3), "n3"),
    SimFaultAction.HealAll(TimeSpan.FromSeconds(5)),
]);

var shrunk = SimRunner.ShrinkFaultSchedule(
    seed: 42,
    schedule,
    scenario: async (sim, faults) => await RunClusterAsync(sim, faults));

Console.WriteLine(shrunk.FormatTimeline());
```

## Composable Chaos & Fault-Injection Profiles

Build complex multi-host failure scenarios from prebuilt `SimChaosProfiles` and combine them with `SimFaultSchedule.Combine` / `ShiftBy`:

```csharp
var chaos = SimFaultSchedule.Combine(
    SimChaosProfiles.RollingRestarts(["n1", "n2", "n3"], TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1)),
    SimChaosProfiles.AsymmetricSplitBrain(["n1"], ["n2", "n3"], TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(4)),
    SimChaosProfiles.ClockSkewStorm(["n1", "n2", "n3"], TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(2)),
    SimChaosProfiles.DiskFullBurst("n2", TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(3)),
    SimChaosProfiles.FsyncDelayBurst("n3", TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(500)));

SimRunner.ExploreWithSchedule(seedCount: 50, chaos, async (sim, faults) => await RunClusterAsync(sim, faults));
```
