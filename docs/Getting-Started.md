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

To guard against accidentally running simulations without the rewriter configured, `Faultline` emits MSBuild warning `FLW002` when a test project references `Faultline` without `Faultline.Rewriter` (opt out with `<FaultlineWarnOnMissingRewriter>false</FaultlineWarnOnMissingRewriter>`), and you can enforce rewriting at runtime with `SimWorld.AssertAssemblyRewritten<MyService>()` or `new SimWorldOptions { RequiredRewrittenAssemblies = [typeof(MyService).Assembly] }`.

## Host Crashes & Automatic Host-Fault Detection

- **Airtight crash semantics (`host.Crash()`):** Crashing a host increments `host.Generation`, immediately drops all queued continuations and pending timers for the crashed generation (even timers/awaits not tied to `host.ShutdownToken`), logs `dropped N tasks on crash` in `SimTrace`, discards unflushed disk writes, closes sockets with TCP RST, and rejects any stray stale-generation disk or network calls. Calling `host.Restart()` starts a fresh generation where only the re-invoked entrypoint runs.
- **Host exceptions fail the run by default:** If any host's entrypoint or unobserved `host.RunTaskAsync(...)` task throws an unhandled exception (excluding cancellation from `Crash()`), `SimWorld.Run` throws `SimHostFaultException` (and `SimRunner.Explore` replays with tracing enabled and throws `SimRunFailureException` with the seed, host name, and trace tail). For tests that intentionally expect a host to fault, set `new SimWorldOptions { FailOnHostFault = false }`.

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

### Guarding Against Swallowed or Misattributed Cancellations

`SweepCancellation` always rejects an escaping `OperationCanceledException` whose `CancellationToken` is a *different* cancelable token than the sweep's injected token (for example, a single-flight bug where cancelling one waiter also cancels a shared `CancellationTokenSource` and causes a survivor task to throw from `finally`).

When a scenario is designed to absorb the targeted caller's cancellation locally and verify that sibling/survivor tasks still succeed, pass `SimFaultSweepOptions` with `AllowScenarioCancellation = false` and inspect `SimFaultSweepContext` inside `verifyInvariant`:

```csharp
SimRunner.SweepCancellation(
    scenario: async (sim, callerCt) => await RunSingleFlightWithSurvivorAsync(sim, callerCt),
    verifyInvariant: (_, ctx) =>
    {
        Assert.False(ctx.ScenarioCanceled);
        Assert.True(survivorCompleted);
        Assert.Equal(1, fetchCount);
    },
    options: new SimFaultSweepOptions
    {
        Seed = 17,
        AllowScenarioCancellation = false,
        RequireMatchingCancellationToken = true,
    });
```

## Systematic Schedule Exploration (`ExploreSchedules`)

Random multi-seed exploration (`SimRunner.Explore`) is fast and great for broad multi-host chaos, long timelines, and randomized network/disk fault profiles. However, tight lock-free races (such as a split `Volatile.Read` / `Volatile.Write` vs `Interlocked.Exchange` arbitration between two concurrent paths) can be missed by random seeds unless timing is hand-arranged.

Use `SimRunner.ExploreSchedules` to systematically enumerate interleavings via **iterative preemption-bounded search** over depth `0, 1, ..., MaxPreemptions`:

```csharp
using Faultline.Testing;

var result = SimRunner.ExploreSchedules(
    scenario: async sim => await RunWatchdogRaceAsync(sim),
    options: new SimScheduleExplorationOptions
    {
        Seed = 1,
        MaxPreemptions = 2,
        MaxSchedules = 1_000,
    });
```

`ExploreSchedules` enables `SimWorldOptions.CoalesceSimultaneousTimers = true` by default so tasks whose timers expire at the exact same virtual timestamp enter the ready queue together and interleave at `await` and `Sim.Yield()` preemption points without hand-crafted timing offsets. On failure, it throws `SimScheduleFailureException` containing a compact, replayable `SimScheduleId` (for example `s1:p1@3=1`, also recorded in `SimTrace`) that you can replay deterministically with:

```csharp
SimRunner.ReplaySchedule("s1:p1@3=1", async sim => await RunWatchdogRaceAsync(sim));
```

### PCT Priority-Change Scheduling, DPOR Reduction & Hybrid Search

When larger concurrent state spaces cause exhaustive bounded-preemption search to hit `MaxSchedules`, `SimScheduleExplorationOptions` provides three complementary scaling tools while preserving exact `SimScheduleId` replay on failure:

1. **Dynamic Partial-Order Reduction + Sleep Sets (`Reduction = SimScheduleReductionMode.DynamicPartialOrder` or `Aggressive`):**
   - Tracks per-step dependencies across `Sim.Yield()` preemption points, `SimNetwork` topology/partitions/TCP/UDP/streams, `SimFileSystem` paths and crashes, `SemaphoreSlim`, timers, `SimHost.Crash()`/`Restart()`, `SimRandom` draws, cross-lane wakeups, and optional `Sim.RecordSharedAccess("name", isWrite)` markers.
   - `DynamicPartialOrder` conservatively treats same-host lanes as dependent (protecting uninstrumented in-process fields) while pruning commutative interleavings across independent `SimHost` nodes.
   - `Aggressive` applies lane-level DPOR even within a single host for actor/channel/rewritten workloads.
   - Inspect `result.PrunedBranches` to see how many redundant branches were skipped.
2. **Probabilistic Concurrency Testing (`Strategy = SimScheduleSearchStrategy.ProbabilisticConcurrencyTesting`):**
   - Implements Burckhardt et al. (ASPLOS 2010) priority-change depth scheduling: assigns each logical execution lane a deterministic random priority per trial and lowers the active lane's priority at `PriorityChangeDepth - 1` dynamically calibrated decision points (default `PriorityChangeDepth = 3`).
   - Scales polynomially to deep concurrency bugs in large concurrent state spaces. Every failing PCT trial records its exact non-default decisions into a replayable `SimScheduleId` (e.g. `s1:p4@2=1,5=2,8=1,11=1:r`) that reproduces bit-for-bit via `SimRunner.ReplaySchedule(...)`.
3. **Adaptive Hybrid Portfolio (`Strategy = SimScheduleSearchStrategy.Hybrid`):**
   - Starts with bounded-preemption search (optionally with DPOR) for `HybridBoundedShare` (default `0.5`) of `MaxSchedules`; if the bounded phase exhausts `MaxPreemptions`, stops cleanly with a full bounded proof (`PctTrialsExecuted == 0`). If the bounded cap is hit, seamlessly transitions to PCT for the remaining budget.

```csharp
var result = SimRunner.ExploreSchedules(
    scenario: async sim => await RunClusterRaceAsync(sim),
    options: new SimScheduleExplorationOptions
    {
        Seed = 1,
        Strategy = SimScheduleSearchStrategy.Hybrid,
        Reduction = SimScheduleReductionMode.DynamicPartialOrder,
        MaxPreemptions = 2,
        PriorityChangeDepth = 3,
        MaxSchedules = 500,
    });
```

### Cost Model, Budget Cap & Choosing Between `ExploreSchedules` and `Explore`

- **Schedule count:** Exhaustive depth `0` runs `1` baseline schedule; depth `k` explores `O(C(D, k) * (B - 1)^k)` schedules, where `D` is the number of branching scheduling decision points (`>= 2` ready tasks) and `B` is the average branching factor. Enabling `Reduction = SimScheduleReductionMode.DynamicPartialOrder` collapses independent multi-host permutations, while `ProbabilisticConcurrencyTesting` runs `MaxSchedules` polynomial-scaling trials at bug depth `PriorityChangeDepth`.
- **Budget cap (`MaxSchedules`):** Defaults to `1_000` schedules to bound CI runtime. In `PreemptionBounded` and `Hybrid` modes, if bounded search hits its cap before exhausting `MaxPreemptions`, `ExploreSchedules` sets `result.BudgetExhausted = true` and reports `result.HighestCompletedPreemptionDepth` (plus `result.PctTrialsExecuted` when `Hybrid` falls back to PCT). Set `ThrowOnBudgetExhausted = true` if you want CI to fail whenever a focused test's state space exceeds its bounded budget.
- **When to use `ExploreSchedules` vs `Explore` (seeds):**
  - Use **`ExploreSchedules`** (`PreemptionBounded` + optional `DynamicPartialOrder` for small/medium state spaces, or `ProbabilisticConcurrencyTesting` / `Hybrid` for larger concurrent fan-out) for concurrency primitives, state machines, watchdogs, single-flight caches, and lock-free arbitration where you want systematic or priority-guided interleaving coverage without hand-arranging delays.
  - Use **`Explore` / `ExploreWithSchedule`** (50–1,000+ seeds) for end-to-end distributed scenarios with randomized packet drops, clock drift, disk faults, and long timelines.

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
