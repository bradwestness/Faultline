# Schedule Exploration, PCT & DST

Faultline combines **Deterministic Simulation Testing (DST)** with **systematic schedule exploration** — **CHESS-style bounded-preemption search**, **DPOR-style schedule-space reduction**, **Probabilistic Concurrency Testing (PCT)**, and **Hybrid search** — all inside the same single-threaded virtual-clock engine and standard `dotnet test`.

Understanding how these modes differ — and which bug classes each exposes — lets you pick the fastest tool for each scenario instead of guessing.

---

## Quick Comparison

| Mode | API | How It Explores | Replay Token | Best For |
|---|---|---|---|---|
| **Seeded DST** | `SimRunner.Explore` / `SimWorld` | Random task interleaving + virtual clock/drift + `SimNetwork` partitions/loss + `SimFileSystem` crashes across `N` seeds | `ulong` seed (`--seed 42`) | Distributed protocols, timeouts, retries, partitions, crash/recovery, long virtual-time runs |
| **Cancellation / Exception Sweeps** | `SimRunner.SweepCancellation` / `SweepException` | Exhaustively cancels or faults **every** `await` point `1..N` one by one | `k` (await index) + seed | Resource/lock leaks on mid-flight cancellation, missing `CancellationToken` forwarding, broken rollback paths |
| **Bounded-Preemption + DPOR** | `ExploreSchedules` (`Strategy = BoundedPreemption`, default) | Iterative context-bounding (`k = 0, 1, ..., MaxPreemptions`) pruned by DPOR-style same-lane, commuting-host, and execution-fingerprint reduction | `s1:p1@5=1` | Guaranteed minimal counterexamples for depth `1`–`2` check-then-act, lost-wakeup, and disposal races in focused harnesses |
| **PCT (Probabilistic Concurrency Testing)** | `ExploreSchedules` (`Strategy = Pct`) | Burckhardt et al. (ASPLOS 2010): random initial priority per concurrent task lane + `PctBugDepth - 1` random priority-lowering change points | `s42:pct3@120` | **Depth `2`–`4` multi-actor bugs** (ABA, 3-way pool/failover/timer races, multi-hop deadlocks) in larger state spaces where BFS hits `MaxSchedules` |
| **Hybrid (Recommended for Sweeps)** | `ExploreSchedules` (`Strategy = Hybrid`) | Exhausts DPOR-pruned bounded depths `0`–`1` (using up to half of `MaxSchedules`), then spends the remaining budget on PCT (`d = 3`) trials | `s1:p1@5=1` or `s42:pct3@120` | Realistic 3–6 actor integration harnesses (connection pools, multiplexers, caches, consensus loops) where you want both guaranteed depth-1 coverage and deep multi-actor reach |
| **Multi-Host Fault-Matrix Fuzzing** | `ExploreFaultMatrix` (`SimFaultMatrixOptions`) | Generates a deterministic matrix of multi-host faults (crashes, rolling restarts, isolations, pairwise/asymmetric partitions, clock skew, packet loss, disk-full/fsync stalls, compound overlaps) and runs every cell under `Hybrid` (DPOR + PCT) with schedule-pinned `ddmin` shrinking on failure | `caseName` + `SimScheduleId` (`FAULTLINE_FAULT_CASE` + `FAULTLINE_SCHEDULE`) | End-to-end distributed protocols (leader election, Raft, replicated WAL, gossip, cluster failover) where bugs hide at the intersection of environment faults and specific task interleavings |

---

## How DST and PCT Differ Under the Hood

### Deterministic Simulation Testing (DST)
DST replaces the **environment** — wall clocks (`DateTime`, `Stopwatch`, `TimeProvider`), timers (`Task.Delay`, `Timer`, `System.Timers.Timer`, `PeriodicTimer`), randomness (`Random`, `Guid`, `RandomNumberGenerator`), networking (`HttpClient`, `Socket`, `TcpClient`, `UdpClient`, `Dns`, Kestrel), and durable storage (`File`, `FileStream`, `Directory`) — with an in-memory discrete-event simulator driven by a single `ulong` seed.

In default `SimSchedulingPolicy.RandomInterleaving`, whenever multiple ready continuations exist at the same instant, Faultline picks uniformly at random from `SimRandom`. Uniform random selection is great for broad environment fuzzing (network partitions, clock skew, packet loss, host crashes, multi-hour TTLs), **but** uniform random scheduling has exponentially decaying probability of keeping a specific thread stalled across 3+ consecutive steps to expose a narrow interleaving window.

### Bounded-Preemption Search (CHESS) + DPOR Schedule-Space Reduction
`SimRunner.ExploreSchedules(..., Strategy = BoundedPreemption)` systematically enumerates schedules with `0`, then `1`, then `2`, …, up to `MaxPreemptions` non-default scheduling choices (including opt-in `Sim.Yield()` synchronous preemption points injected around `Interlocked`, `Volatile`, `volatile`, and lock acquisitions by `Faultline.Rewriter`).

To keep the search tree tractable, `EnableScheduleReduction = true` (the default) applies three conservative DPOR-style reductions using Faultline's deterministic per-task lane identity (`LaneId`) and host affinity (`HostId`):

1. **Same-lane / duplicate-alternative pruning:** Skips preempting to a ready item belonging to the same `(LaneId, HostId)` as the default choice (e.g., self-yields at `Sim.Yield()`) or an already-enqueued alternative at the same decision point.
2. **Commuting disjoint-host/lane symmetry breaking:** When consecutive preemptions switch disjoint host/lane pairs with no intervening coupling transition, explores only the canonical pair order instead of both `(A, B)` and `(B, A)`.
3. **Execution-fingerprint subtree deduplication:** Maintains a rolling 64-bit fingerprint per explored path so identical post-prefix states at depth `k` are not re-expanded at depth `k + 1`.

`SimScheduleExplorationResult.PrunedSchedules` reports exactly how many redundant schedules were skipped.

### Probabilistic Concurrency Testing (PCT)
Even with reduction, exhaustive BFS grows combinatorially with decision count $D$ and depth $k$. **PCT** (Burckhardt et al., *A Randomized Scheduler with Probabilistic Guarantees of Finding Bugs*, ASPLOS 2010) solves this by scheduling with **priorities** instead of coin flips:

1. Each logical concurrent task lane (spawned via `AddHost`, `RunTaskAsync`, `Task.Run`, `TaskFactory.StartNew`, `ThreadPool.QueueUserWorkItem`, or `Parallel.ForEachAsync`) is lazily assigned a random distinct initial priority.
2. Faultline samples `PctBugDepth - 1` sorted **priority change points** $c_1, \dots, c_{d-1}$ uniformly across the scenario's baseline step length.
3. At every scheduling point, the highest-priority ready lane runs (and at `Sim.Yield()`, Faultline preempts only if a *different* ready lane has strictly higher priority).
4. Whenever the step counter hits $c_i$, the currently running lane is demoted to the new lowest priority `-i`, forcing a clean priority inversion.

Because lanes retain stable priorities between change points, a task stays preempted long enough for 2 or 3 other actors to complete multi-step sequences — yielding a provable per-trial probability lower bound of $\ge \frac{1}{n \cdot k^{d-1}}$ for any bug of depth $\le d$ across $n$ lanes and $k$ steps.

Every PCT trial has a compact, human-readable, bit-for-bit replayable **`SimScheduleId`**:

```text
s42:pct3@120
 │    │   └─ step estimate used for change-point sampling
 │    └───── bug depth d (d - 1 = 2 priority change points)
 └────────── trial seed
```

---

## Which Bug Classes Each Mode Catches

| Bug Class | Real Examples from OSS Sweeps | Best Mode |
|---|---|---|
| **Clock drift, TTL expiry, timer leaks, retry/backoff bugs** | `Npgsql` `PoolingDataSource` `_pruningTimer` leak after `DisposeAsync`, `AzureAttestationEnclaveProvider` sleeping backoff before terminal throw, `FusionCache` fail-safe expiration under clock skew | **Seeded DST** (`SimRunner.Explore` / `Replay`) |
| **Mid-flight cancellation & cleanup leaks** | `SqlClient` `ConcurrentQueueSemaphore.WaitAsync(ct)` permanent hang & permit leak, `Cosmos` `ReadManyQueryHelper` uncancelled `SemaphoreSlim.WaitAsync()`, `Cosmos` `CosmosHttpClientCore` uncancelled retry delay | **`SweepCancellation` / `SweepException`** |
| **Depth-1 check-then-act, lost-start, & disposal races** | `Microsoft.Azure.StackExchangeRedis` `TokenManager` lost-start heartbeat-timer race, `SqlClient` `ChannelDbConnectionPool` lost warmup wakeup, `BlockingPeriodErrorState` stale `ExitCallback`, `StackExchange.Redis` `MultiGroupMultiplexer` `AddAsync` vs `DisposeAsync` | **Bounded-Preemption + DPOR** (`MaxPreemptions = 1..2`) |
| **Depth 2–4 multi-actor races (ABA, 3-way lifecycle, multi-hop deadlocks)** | 3-actor ABA state corruption (`A` reads `0` -> `B` writes `1` -> `C` resets `0` -> `A` commits stale write); concurrent `Rent`/`Open` + `Clear`/`Dispose` + background `Reclaimer`/`HealthCheck` timers in connection pools | **PCT (`d = 3`)** or **Hybrid** |
| **Network partitions, packet drops, crash-recovery / torn writes** | Split-brain leader election, WAL torn-tail recovery after `host.Crash()` + `Restart()`, HTTP/2 stream resets | **Seeded DST** + **`SimChaosProfiles`** + **`ShrinkFaultSchedule`** |

---

## Setup & Code Samples

### 1. Seeded DST with Chaos & Virtual Time

Use `SimRunner.Explore` when testing time-dependent, network-fault, or crash-recovery behavior across many seeds:

```csharp
using Faultline;
using Faultline.Testing;

SimRunner.Explore(
    seeds: 100,
    scenario: async sim =>
    {
        var server = sim.AddHost("api", async host =>
        {
            using var listener = host.Listen(80);
            await MyServer.ServeAsync(listener, host.ShutdownToken);
        }, clockOffset: TimeSpan.FromSeconds(5), clockDriftPpm: +200);

        var client = sim.AddHost("client");
        await client.RunTaskAsync(async () =>
        {
            sim.Network.Partition("client", "api");
            await sim.DelayAsync(TimeSpan.FromMinutes(2)); // instantaneous virtual time
            sim.Network.HealAll();

            var response = await MyClient.FetchWithRetryAsync("http://api/health");
            Assert.True(response.IsSuccessStatusCode);
        });
    });
```

### 2. Bounded-Preemption Search with DPOR Schedule-Space Reduction

Use `BoundedPreemption` (the default) when you want a guaranteed minimal `k = 1` or `k = 2` counterexample on a focused concurrency harness. Enable `--preempt` / `<FaultlineInjectPreemptionPoints>true</FaultlineInjectPreemptionPoints>` (or `<FaultlinePreemptionTypes>`) in your test `.csproj` so `Interlocked`, `Volatile`, and lock sites automatically yield:

```csharp
var result = SimRunner.ExploreSchedules(
    scenario: async sim =>
    {
        var pool = new MyConnectionPool();
        var h1 = sim.AddHost("opener");
        var h2 = sim.AddHost("clearer");

        await Task.WhenAll(
            h1.RunTaskAsync(() => pool.OpenAsync()),
            h2.RunTaskAsync(() => pool.ClearAsync()));

        Assert.True(pool.Count >= pool.MinPoolSize);
    },
    options: new SimScheduleExplorationOptions
    {
        Strategy = SimScheduleExplorationStrategy.BoundedPreemption,
        MaxPreemptions = 2,
        MaxSchedules = 500,
        EnableScheduleReduction = true, // DPOR pruning (default)
    });

// Inspect how many redundant interleavings DPOR pruned:
Console.WriteLine($"Explored={result.SchedulesExplored}, Pruned={result.PrunedSchedules}");
```

### 3. Pure PCT (`Strategy = Pct`) for Deep Multi-Actor Bugs (ABA / 3+ Concurrent Actors)

Use `Pct` when a scenario has 3+ concurrent actors or 50+ decision points and requires 2–3+ coordinated preemptions:

```csharp
var result = SimRunner.ExploreSchedules(
    scenario: async sim =>
    {
        var cache = new MyLockFreeCache();
        var a = sim.AddHost("reader");
        var b = sim.AddHost("writer");
        var c = sim.AddHost("evictor");

        await Task.WhenAll(
            a.RunTaskAsync(() => cache.CompareAndRefreshAsync("k")),
            b.RunTaskAsync(() => cache.UpdateAsync("k", "v2")),
            c.RunTaskAsync(() => cache.EvictAndResetAsync("k")));

        Assert.True(cache.VerifyInvariants());
    },
    options: new SimScheduleExplorationOptions
    {
        Strategy = SimScheduleExplorationStrategy.Pct,
        PctBugDepth = 3,      // d - 1 = 2 priority change points per trial
        MaxSchedules = 250,   // runs 1 baseline + up to 249 deterministic PCT trials
        Seed = 1,
    });
```

### 4. Hybrid Search (`Strategy = Hybrid`) — Best Default for Subsystem Fuzzing

`Hybrid` gives you both worlds: it runs DPOR-pruned bounded depths `0` and `1` (using up to half of `MaxSchedules` so large depth-1 frontiers never starve PCT), then spends the rest of `MaxSchedules` on PCT `d = 3` trials:

```csharp
var result = SimRunner.ExploreSchedules(
    scenario: RunPoolWorkloadAsync,
    options: new SimScheduleExplorationOptions
    {
        Strategy = SimScheduleExplorationStrategy.Hybrid,
        MaxPreemptions = 2,
        PctBugDepth = 3,
        MaxSchedules = 200,
        EnableScheduleReduction = true,
        Seed = 1,
    });
```

### 5. Exact Replay in C# and via CLI

On any failure, `SimScheduleFailureException` prints the exact `SimScheduleId` (e.g., `s1:p1@5=1` for bounded search or `s31:pct3@6` for PCT) and trace tail. Replay it deterministically in code:

```csharp
// Replays either a bounded-preemption schedule or a PCT schedule with tracing enabled:
SimRunner.ReplaySchedule("s31:pct3@6", RunPoolWorkloadAsync);
```

Or directly from the command line using `Faultline.Tool` (`SimWorldOptions.FromEnvironment()` automatically reads `FAULTLINE_SCHEDULE`, `FAULTLINE_SEED`, and `FAULTLINE_TRACE`):

```bash
dotnet fl replay ./tests/MyApp.Tests/MyApp.Tests.csproj --schedule s31:pct3@6 --filter MyPoolTests
```

### 6. Systematic Multi-Host Fault-Matrix Fuzzing (`ExploreFaultMatrix`)

For end-to-end distributed protocols (consensus/leader election, replicated storage, gossip, cluster failover), use `SimRunner.ExploreFaultMatrix` to sweep an automatically generated multi-host fault matrix (`Baseline`, `HostCrash`, `NetworkPartition`, `AsymmetricSplitBrain`, `ClockSkew`, `PacketLoss`, `DiskFull`, `FsyncDelay`, and seeded overlapping `Compound` faults) with `Hybrid` (DPOR + PCT) schedule exploration inside every matrix cell:

```csharp
var options = new SimFaultMatrixOptions
{
    Hosts = ["node-a", "node-b", "node-c"],
    Categories = SimFaultCategories.DistributedProtocol, // Baseline, HostCrash, NetworkPartition, AsymmetricSplitBrain, ClockSkew, Compound
    FaultStartAt = TimeSpan.FromSeconds(1),
    FaultDuration = TimeSpan.FromMilliseconds(500),
    Strategy = SimScheduleExplorationStrategy.Hybrid,    // DPOR + PCT per fault cell
    MaxSchedulesPerCase = 12,
    ShrinkOnFailure = true,                              // Auto-shrink failing faults pinned to failing SimScheduleId
    Seed = 500,
};

var result = SimRunner.ExploreFaultMatrix(
    scenario: async (sim, faults) =>
    {
        // Spin up cluster hosts, run faults.ExecuteAsync(sim), and assert safety + bounded liveness.
        await RunClusterProtocolAsync(sim, faults);
    },
    options);
```

When any `(faultCase, scheduleId)` cell fails, `SimFaultMatrixFailureException` automatically delta-debug shrinks the failing fault schedule pinned to that exact `SimScheduleId` (preserving paired `Crash`/`Restart` actions), prints the minimal fault timeline, and gives exact one-line replay commands:

```csharp
// Replay in C#:
SimRunner.ReplayFaultMatrixCase(options, "asymmetric-split:node-a", "s524:pct3@48", RunClusterProtocolAsync);
```

```bash
# Or replay directly via environment variables / dotnet test:
FAULTLINE_FAULT_CASE="asymmetric-split:node-a" FAULTLINE_SCHEDULE="s524:pct3@48" dotnet test --filter MyClusterMatrixTests
```

---

## Decision Flowchart

```text
What are you trying to test?
├─ End-to-end distributed protocol across cluster faults + interleavings
│    └─> SimRunner.ExploreFaultMatrix (Hybrid DPOR + PCT across multi-host fault matrix)
├─ Timeouts, clock drift, partitions, packet loss, crash/restart, WAL durability
│    └─> Seeded DST (SimRunner.Explore + SimChaosProfiles + ShrinkFaultSchedule)
├─ Mid-flight cancellation / exception cleanup & permit/resource leaks
│    └─> SimRunner.SweepCancellation / SimRunner.SweepException
├─ Focused 2-task race (check-then-act, lost wakeup, disposal race)
│    └─> ExploreSchedules(Strategy = BoundedPreemption, MaxPreemptions = 1..2)
└─ 3–6 concurrent actors (connection pools, multiplexers, lock-free caches, ABA)
     └─> ExploreSchedules(Strategy = Hybrid, PctBugDepth = 3, MaxSchedules = 200..500)
```
