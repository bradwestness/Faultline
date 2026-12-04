# OSS Determinism Sweep

To evaluate the speed, precision, and real-world coverage of `Faultline.Analyzers` (`FL0001`–`FL0007`), `Faultline.Tool` (`dotnet fl audit`), and `Faultline.Rewriter`, we ran an automated sweep across six .NET repositories spanning resilience, distributed consensus (Raft), messaging, embedded storage, safety primitives, and JSON parsing (**2,599 C# source files**, **~9.7 seconds** total, **0 crashes**).

## Analyzer Audit Results (`dotnet fl audit`)

| Repository | Scope | Files | Time | Warnings (`FL0001`–`FL0004`, `FL0006`) | Info (`FL0005`, `FL0007`) | Total |
|---|---|---:|---:|---:|---:|---:|
| **Polly** (`App-vNext/Polly`) | `src/` | 415 | 1.57s | 0 | 0 | **0** |
| **DotNext** (`dotnet/dotNext`) | `src/` | 1,199 | 3.50s | 33 | 63 | **96** |
| **NATS.Net** (`nats-io/nats.net`) | `src/` | 284 | 1.21s | 0 | 32 | **32** |
| **LiteDB** (`mbdavid/LiteDB`) | `LiteDB/` | 500 | 1.50s | 55 | 0 | **55** |
| **Ferrous** (`bradwestness/Ferrous`) | `src/` | 144 | 1.13s | 0 | 1 | **1** |
| **Celly.Json** (`bradwestness/Celly.Json`) | `src/` | 57 | 0.81s | 0 | 0 | **0** |
| **Total** | | **2,599** | **9.72s** | **88** | **96** | **184** |

### Key Takeaways

- **Fast, zero-config scanning:** `dotnet fl audit` averages ~270 files/second without requiring NuGet restore or modifying target projects.
- **High signal on hard escapes (`FL0001`–`FL0004`, `FL0006`):** Every flagged `new Thread`, `Thread.Sleep`, P/Invoke (e.g., LiteDB's OS file-locking interop), and `GC.Collect`/finalizer is a genuine determinism boundary.
- **Zero false build breaks on `FL0005` & `FL0007`:** Because `FL0005` (`unsafe`) and `FL0007` (`ConfigureAwait(false)`) default to `Info`, high-performance libraries like `NATS.Net` and `Ferrous` build with **0 warnings** under `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` while still surfacing advisories (configurable via `.editorconfig`).
- **Polly, NATS.Net, Ferrous, and Celly.Json have zero `FL*` warnings** across 900 production files.

## BCL Interception Coverage

Scanning all 2,599 files for non-deterministic BCL API call sites shows **721 / 721 call sites covered (100.0%)** by `Faultline.Rewriter`:

| Repository | Covered / Total | Coverage | Key Intercepted APIs |
|---|---:|---:|---|
| **Polly** | 46 / 46 | **100.0%** | `Task.Delay`, `Random`/`Guid`, `DateTime`, `Task.Run`, `CTS`, `HttpClient` |
| **DotNext** | 433 / 433 | **100.0%** | `Random`/`Guid`/`RNG`, `Task.Run`, `Task.Delay`, `Task.Factory.StartNew`, `File.*`, `FileStream`, `Socket`/`TcpClient`/`TcpListener`, `CTS`, `DateTime` |
| **NATS.Net** | 73 / 73 | **100.0%** | `Task.Run`, `System.Threading.Timer`, `Task.Delay`, `CTS`, `Stopwatch`, `Random`/`Guid`, `DateTime`, `File.*`, `Socket`, `PeriodicTimer` |
| **LiteDB** | 120 / 120 | **100.0%** | `File.*`, `DateTime`, `FileStream`, `Random`/`Guid`, `Stopwatch`, `System.Threading.Timer`, `CTS`, `Task.Delay` |
| **Ferrous** | 47 / 47 | **100.0%** | `File.*`, `Task.Run`, `DateTime`, `Random`/`Guid`, `Stopwatch`, `Task.Delay` |
| **Celly.Json** | 2 / 2 | **100.0%** | `Stopwatch` |
| **Total** | **721 / 721** | **100.0%** | **All tracked BCL non-determinism categories intercepted** |

## Live End-to-End DST Case Study: FusionCache (`2.10.0`)

Beyond static analysis, we ran Faultline end-to-end against unmodified **`ZiggyCreatures.FusionCache` 2.10.0** NuGet binaries across both **`.NET 10.0`** and **`.NET 11.0` (`runtime-async=on`)** by listing `ZiggyCreatures.FusionCache;Microsoft.Extensions.Caching.Memory;Microsoft.Extensions.Caching.Abstractions` in `<FaultlineRewriteAssemblies>` with `<FaultlineRewriteSeededRandom>true</FaultlineRewriteSeededRandom>` and targeted `<FaultlinePreemptionTypes>` on `Locking.*`, `SimpleCircuitBreaker`, and `AutoRecovery.*`:

- **IL instrumentation:** `146` rewritten BCL call sites + `10` injected `Sim.Yield()` preemption points in `ZiggyCreatures.FusionCache.dll`, plus `5` each in `Microsoft.Extensions.Caching.Memory.dll` and `Microsoft.Extensions.Caching.Abstractions.dll`.
- **Cross-TFM parity:** Every scenario produced bit-for-bit identical trajectories, step counts, virtual timestamps, and failure seeds across `.NET 10.0` and `.NET 11.0` (`runtime-async=on`).

### Baseline Verification Suite (`7 / 7` Passing — `181 ms` on `net10.0`, `174 ms` on `net11.0`)

| Scenario | Seeds / Mode | Result |
|---|---|---|
| Virtual-time logical expiration & 2-day fast-forward | `AssertDeterministic` (5 runs, `MaxSimDuration = 7d`) | **PASS** |
| Eager refresh (`EagerRefreshThreshold = 0.8f`) | `Explore` (15 seeds) | **PASS** |
| Fail-safe + soft/hard factory timeouts + background completion | `Explore` (15 seeds) | **PASS** |
| Deterministic `JitterMaxDuration` replay | `AssertDeterministic` across 10 seeds (5 runs each) | **PASS** |
| Stampede protection + per-key lock safety | `SweepCancellation` (`AllowScenarioCancellation = false`) | **PASS** |
| Multi-host L2 + backplane invalidation + circuit breaker over `SimNetwork` | `Explore` (15 seeds, partition & heal) | **PASS** |
| Co-timed `GetOrSetAsync` vs `SetAsync` interleavings | `ExploreSchedules` (`MaxPreemptions = 2`) | **PASS** |

### Adversarial Chaos & Preemption Suite (`~240 ms` Total)

| Adversarial Scenario | Result | Finding |
|---|---|---|
| Eager refresh vs `RemoveByTagAsync` & `ClearAsync` | **Caught on Seed=1 (`7 ms`)** | Independently rediscovered open issue [`ZiggyCreatures/FusionCache#628`](https://github.com/ZiggyCreatures/FusionCache/issues/628): unlike foreground `GetOrSetEntryInternalAsync` (which passes a pre-factory `timestamp` to `CreateFromOptions`), `BackgroundCompleteFactory` passes `timestamp: null`, stamping entries at completion time and resurrecting pre-invalidation data after `RemoveByTagAsync` / `ClearAsync`. |
| Cold in-flight `GetOrSetAsync` vs `RemoveByTagAsync` & `ClearAsync` | **PASS** (20 seeds) | Foreground pre-factory timestamp guard properly invalidated the entry. |
| Timed-out background factory vs `RemoveAsync` | **Surfaced on Seed=1 (`55 ms`)** | `RemoveAsync` removes the L1 entry without a per-key tombstone or cancelling active background factories, so background completion re-populates the key (known cache-aside trade-off). |
| Background L2 `Set(v1)` vs `Set(v2)` / `Remove` under jittered latency | **Surfaced on Seed=1 (`4–53 ms`)** | With `AllowBackgroundDistributedCacheOperations = true`, fire-and-forget L2 tasks are not serialized per key, so slower earlier writes can overwrite newer writes/deletes in L2. |
| 3-node `AutoRecovery` + backplane under flapping partitions & out-of-order delivery | **PASS** (25 seeds) | All 3 nodes converged cleanly after healing. |
| `ProbabilisticMemoryLocker` + `SimpleCircuitBreaker` under `ExploreSchedules` | **PASS** (`MaxPreemptions = 2`) | Zero deadlocks or leaked per-key locks with 10 injected preemption points. |
| `SweepException` across L2 + fail-safe + tags | **PASS** (all await points) | Zero leaked locks or unobserved host faults. |
| `FailSafeThrottleDuration` storm protection + post-throttle recovery | **PASS** (20 seeds) | 5 concurrent readers coalesced to 1 failed attempt, stayed throttled for 30 virtual seconds, and recovered cleanly afterward. |

### Faultline Improvements Driven by This Sweep (Shipped in `v1.5.0`)

1. **Opt-in seeded `new Random(int)` interception (`<FaultlineRewriteSeededRandom>true</FaultlineRewriteSeededRandom>`):** FusionCache's `ConcurrentRandom` caches a `[ThreadStatic]` `new Random((int)Stopwatch.GetTimestamp())` across calls, which initially leaked PRNG state across `SimRunner.AssertDeterministic` replays. Routing `new Random(int)` to `SimRandomHooks.CreateRandom(int)` (`SeededAmbientSimRandom`) eliminated the leak while preserving exact BCL parity outside simulations.
2. **Vendor audit coverage for `Microsoft.Extensions.*`:** Narrowed `dotnet fl audit --assemblies` exclusions from blanket `Microsoft.*` to compiler/test-host/BCL prefixes so `Microsoft.Extensions.Caching.Memory` and `Microsoft.Extensions.Caching.Abstractions` are surfaced alongside third-party vendor DLLs, with seeded `new Random(int)` hints included.
