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

## Live End-to-End DST Case Study: Azure Cosmos DB .NET SDK (`3.65.0`)

We ran a combined Ferrous + Faultline sweep against `Azure/azure-cosmos-dotnet-v3` (`main` @ `b00180b`, SDK `3.65.0`, `1,830` C# source files across `Microsoft.Azure.Cosmos` + `Microsoft.Azure.Cosmos.Direct`) with `<FaultlineRewriteAssemblies>Microsoft.Azure.Cosmos.Client;Microsoft.Azure.Cosmos.Direct</FaultlineRewriteAssemblies>`, `<FaultlineExcludeTypes>SystemUsageMonitor</FaultlineExcludeTypes>`, `<FaultlineRewriteSeededRandom>true</FaultlineRewriteSeededRandom>`, and targeted `<FaultlinePreemptionTypes>`:

- **Static audit (`dotnet fl audit`):** `1,830` files scanned — `29` hard escapes (`23 FL0004` P/Invokes, `5 FL0006` finalizers, `1 FL0003` `Thread.Sleep` in `SystemUsageMonitor.cs:219`), `3 FL0005`, `102 FL0007`.
- **IL instrumentation:** `492` rewritten BCL call sites (`296` in `Microsoft.Azure.Cosmos.Client.dll`, `196` in `Microsoft.Azure.Cosmos.Direct.dll`) plus targeted preemption points across caches, timer wheels, bulk batching, hedging, and partition circuit breakers.
- **Baseline determinism:** Full Gateway-mode `CosmosClient` `CreateItemAsync` + `ReadItemAsync` passed `SimRunner.AssertDeterministic` (`5/5` identical runs, `159 ms`).

### Real Bugs Surfaced by Faultline DST

| Scenario | Mode / Seed | Finding & Upstream Tracking |
|---|---|---|
| Bulk `CreateItemAsync` + `CosmosClient.Dispose()` during 50 ms batch window | `Replay` (`Seed=1`, `154 ms`) | `BatchAsyncStreamer.Dispose()` cancels `currentTimer` and disposes `cancellationTokenSource` without failing/canceling operations buffered in `currentBatcher` — awaited bulk tasks hang forever. ([Issue #6290](https://github.com/Azure/azure-cosmos-dotnet-v3/issues/6290) · [PR #6291](https://github.com/Azure/azure-cosmos-dotnet-v3/pull/6291)) |
| `PartitionKeyRangeFailoverInfo.IncrementRequestFailureCounts` post-window race | `ExploreSchedules` (`s1:p1@4=1`, `15 ms`) | `IncrementRequestFailureCounts` never acquires `timestampLock`/`counterLock`; concurrent post-window failures wipe each other's increments (`1` instead of `2`). ([Issue #6292](https://github.com/Azure/azure-cosmos-dotnet-v3/issues/6292) · [PR #6297](https://github.com/Azure/azure-cosmos-dotnet-v3/pull/6297)) |
| `TimerWheelCore.SubscribeForTimeouts` vs `Dispose()` race | `ExploreSchedules` (`s1:p2@0=2,5=2`, `15 ms`) | `Dispose()` drains queues via `DisposeAllTimers()` before setting `isDisposed = true`, allowing concurrent `SubscribeForTimeouts` to enqueue into a dead wheel (`SimDeadlockException`). ([Issue #6295](https://github.com/Azure/azure-cosmos-dotnet-v3/issues/6295) · [PR #6300](https://github.com/Azure/azure-cosmos-dotnet-v3/pull/6300)) |
| `TimerWheelCore.SubscribeForTimeouts` > 214.7 s timeout | `Replay` (`Seed=1`, `7 ms`) | `(int)timerTimeoutInTicks / resolutionInTicks` casts `Ticks` to `int` before dividing, overflowing to negative and throwing `IndexOutOfRangeException`. ([Issue #6295](https://github.com/Azure/azure-cosmos-dotnet-v3/issues/6295) · [PR #6300](https://github.com/Azure/azure-cosmos-dotnet-v3/pull/6300)) |
| `AsyncCacheNonBlocking.GetAsync` vs `Dispose()` | `ExploreSchedules` (`s1:p1@0=1`, `13 ms`) | Unsynchronized read of `cancellationTokenSource.Token` throws `ObjectDisposedException`. |
| `AsyncCacheNonBlocking.GetAsync` `GetOrAdd` loser exception sharing | `ExploreSchedules` (`s1:p2@5=1,7=1`, `25 ms`) | `GetOrAdd` losers bypass `ExceptionHandlingUtility.TryCloneException`, sharing the same `TimeoutException` instance despite `enableAsyncCacheExceptionNoSharing = true`. |
| `CosmosHttpClientCore` retry backoff cancellation | `Replay` (`Seed=1`, `154 ms`) | `await Task.Delay(delayForNextRequest)` omits `cancellationToken`, overshooting cancellation by `980 ms`. ([Issue #6293](https://github.com/Azure/azure-cosmos-dotnet-v3/issues/6293) · [PR #6298](https://github.com/Azure/azure-cosmos-dotnet-v3/pull/6298)) |
| `GatewayStoreClient.BufferContentIfAvailableAsync` stalled body | `Replay` (`Seed=1`, `7 ms`) | `Content.CopyToAsync(bufferedStream)` runs after `ResponseHeadersRead` timeout CTS disposal with no timeout or `CancellationToken`, hanging indefinitely. |
| `ReadManyQueryHelper.ReadManyTaskHelperAsync` cancellation | `Replay` (`Seed=1`, `47 ms`) | `await semaphore.WaitAsync()` omits `cancellationToken` and leaks `SemaphoreSlim`; canceled at `50 ms`, blocked `10.02 s`. ([Issue #6294](https://github.com/Azure/azure-cosmos-dotnet-v3/issues/6294) · [PR #6299](https://github.com/Azure/azure-cosmos-dotnet-v3/pull/6299)) |
| `ResourceThrottleRetryPolicy` `Retry-After == MaxRetryWaitTime` | `Replay` (`Seed=1`, `10 ms`) | Strict `<` rejects `Retry-After == maxWaitTime` on attempt 1 with 0 retries. |
| `SessionContainer.SetSessionToken` malformed header | `Replay` (`Seed=1`, `152 ms`) | `encodedToken.Split(':')` indexes `tokenParts[1]` without bounds check (`IndexOutOfRangeException`). |
### Faultline Improvements Driven by This Sweep

1. **`HttpClient(HttpMessageHandler)` deterministic completion wrapper:** Intercepts both handler-taking `HttpClient` constructors so custom handlers (`HttpClientFactory` mocks, `DelegatingHandler`s) never escape BCL `HttpClient.SendAsync`'s `ConfigureAwait(false)` continuations to the real `ThreadPool`.
2. **Generic-arity-aware `PreemptionInjector` + `Concurrent*` / `ReaderWriterLockSlim` yields:** Immediately unlocked automatic `ExploreSchedules` detection of both the `TimerWheelCore.Dispose()` deadlock (`s1:p2@0=2,5=2`) and the `AsyncCacheNonBlocking` `GetOrAdd` exception-sharing race (`s1:p2@5=1,7=1`).
3. **Instance `RandomNumberGenerator` interception:** Covers `netstandard2.0` `GetBytes(byte[])` / `GetNonZeroBytes(byte[])` call sites.
4. **Type exclusion (`<FaultlineExcludeTypes>` / `--exclude-types`):** Cleanly excludes ambient `Thread.Sleep` background monitors (`SystemUsageMonitor`) when rewriting third-party SDK assemblies.

## Live End-to-End DST Case Study: Confluent Kafka .NET SDK (`confluent-kafka-dotnet`)

We ran a combined Ferrous + Faultline sweep against `confluentinc/confluent-kafka-dotnet` (`master` @ `ab48ed1`, `409` C# source files across all `13` production projects) rewriting `Confluent.SchemaRegistry`, `Confluent.SchemaRegistry.Serdes.{Json,Protobuf,Avro}`, `Confluent.SchemaRegistry.Encryption`, and `Confluent.SchemaRegistry.Rules` with `--preempt` and `--rewrite-seeded-random` (and zero manual `HttpClient` wrappers, exercising `SimDeterministicHttpMessageHandler` end to end):

- **Static audit (`dotnet fl audit`):** `409` files scanned — `894 FL0004` (`librdkafka` P/Invokes in `Confluent.Kafka`), `311 FL0007` (`ConfigureAwait(false)`), `7 FL0005`, `0 FL0001`/`FL0002`/`FL0003`/`FL0006`.
- **Adversarial DST suite (`< 0.6s` total):** Surfaced 6 confirmed runtime bugs across serdes, OAuth/IMDS bearer providers, `RestService`, `CachedSchemaRegistryClient`, `ConcurrentDictionaryExtensions`, and `CachedDekRegistryClient` — including sub-microsecond volatile publication races (`Schedule=s1:p2@6=1,12=1`, `24 ms`) and cache eviction/dispose races via `SimRunner.ExploreSchedules`.

### Faultline Improvements Driven by This Sweep

1. **Post-unlock `Sim.Yield()` injection (`PreemptionInjector`):** Injects cooperative yields immediately after `ExitSyncLock()` and `SemaphoreSlim.Release` / `SimTimeHooks.Release` so `ExploreSchedules` catches use-after-unlock races such as `JsonSerializer<T>`/`ProtobufSerializer<T>` reading shared mutable `schemaId` outside `serdeMutex`.
