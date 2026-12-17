# OSS Determinism Sweep

To evaluate speed, precision, and real-world coverage of `Faultline.Analyzers` (`FL0001`–`FL0007`), `Faultline.Tool` (`dotnet fl audit`), and `Faultline.Rewriter`, we ran static audits across 13 OSS .NET repositories and full end-to-end deterministic simulation testing (DST) against unmodified binaries of **FusionCache**, **Azure Cosmos DB .NET SDK**, **Confluent Kafka .NET SDK**, **Azure Service Bus .NET SDK**, **Npgsql**, **StackExchange.Redis**, **Microsoft.Azure.StackExchangeRedis**, and **Microsoft.Data.SqlClient**.

> **Want to run this process on your own library?** See the step-by-step [[Maintainer DST Guide|Maintainer-DST-Guide]].

## Static Audit (`dotnet fl audit`)

Zero-config source scans across **6,045 C# files** (0 crashes, ~270 files/sec):

| Repository | Scope | Files | Warnings (`FL0001`–`FL0004`, `FL0006`) | Info (`FL0005`, `FL0007`) | Total |
|---|---|---:|---:|---:|---:|
| **Polly** (`App-vNext/Polly`) | `src/` | 415 | 0 | 0 | **0** |
| **DotNext** (`dotnet/dotNext`) | `src/` | 1,199 | 33 | 63 | **96** |
| **NATS.Net** (`nats-io/nats.net`) | `src/` | 284 | 0 | 32 | **32** |
| **LiteDB** (`mbdavid/LiteDB`) | `LiteDB/` | 500 | 55 | 0 | **55** |
| **Ferrous** (`bradwestness/Ferrous`) | `src/` | 144 | 0 | 1 | **1** |
| **Celly.Json** (`bradwestness/Celly.Json`) | `src/` | 57 | 0 | 0 | **0** |
| **Azure Cosmos DB SDK** (`Azure/azure-cosmos-dotnet-v3`) | `Microsoft.Azure.Cosmos` + `Direct` | 1,830 | 29 | 105 | **134** |
| **Confluent Kafka SDK** (`confluentinc/confluent-kafka-dotnet`) | All 13 `src/` projects | 409 | 894 | 318 | **1,212** |
| **Azure Service Bus SDK** (`Azure/azure-sdk-for-net`) | `Azure.Messaging.ServiceBus/src/` | 154 | 0 | 345 | **345** |
| **Npgsql** (`npgsql/npgsql`) | `src/Npgsql/` | 299 | 1 | 666 | **667** |
| **StackExchange.Redis** (`StackExchange/StackExchange.Redis`) | `src/StackExchange.Redis/` | 345 | 5 | 45 | **50** |
| **Microsoft.Azure.StackExchangeRedis** (`Azure/Microsoft.Azure.StackExchangeRedis`) | `src/` | 9 | 0 | 22 | **22** |
| **Microsoft.Data.SqlClient** (`dotnet/SqlClient`) | `src/Microsoft.Data.SqlClient/src/` | 400 | 21 | 91 | **112** |
| **Total** | | **6,045** | **1,038** | **1,688** | **2,726** |

- **High signal on hard escapes:** Warnings flag genuine OS/native boundaries (e.g., `librdkafka` P/Invokes in `Confluent.Kafka`, OS file-locking P/Invokes in `LiteDB`, `Thread.Sleep` in `Cosmos` `SystemUsageMonitor`).
- **Zero build breaks on `Info` rules:** `FL0005` (`unsafe`) and `FL0007` (`ConfigureAwait(false)`, auto-virtualized in rewritten assemblies) default to `Info`.
- **100% BCL interception coverage:** All **721 / 721** tracked non-deterministic BCL call sites across the initial 6-repo corpus (`Polly`: 46, `DotNext`: 433, `NATS.Net`: 73, `LiteDB`: 120, `Ferrous`: 47, `Celly.Json`: 2) are intercepted by `Faultline.Rewriter`.

---

## Live DST Case Study 1: FusionCache (`2.10.0`)

Rewrote unmodified NuGet binaries (`ZiggyCreatures.FusionCache`, `Microsoft.Extensions.Caching.Memory`, `Microsoft.Extensions.Caching.Abstractions`; `156` rewritten BCL call sites + `10` preemption points) across `.NET 10.0` and `.NET 11.0` (`runtime-async=on`). All scenarios produced bit-for-bit identical trajectories across both TFMs:

- **Baseline suite (`7/7` passing in ~180 ms):** Virtual-time 2-day fast-forward, eager refresh, fail-safe timeouts, deterministic `JitterMaxDuration` replay, `SweepCancellation` stampede protection, multi-host L2 + backplane partition/heal, and `ExploreSchedules` `GetOrSetAsync` vs `SetAsync`.
- **Adversarial chaos suite (~240 ms):**

| Scenario | Mode / Seed | Finding |
|---|---|---|
| Eager refresh vs `RemoveByTagAsync` & `ClearAsync` | `Replay` (`Seed=1`, `7 ms`) | Independently rediscovered [`ZiggyCreatures/FusionCache#628`](https://github.com/ZiggyCreatures/FusionCache/issues/628): `BackgroundCompleteFactory` passes `timestamp: null`, stamping entries at completion time and resurrecting pre-invalidation data. |
| Timed-out background factory vs `RemoveAsync` | `Replay` (`Seed=1`, `55 ms`) | `RemoveAsync` lacks per-key tombstones/cancellation, so background completion re-populates the key (known cache-aside trade-off). |
| Background L2 `Set(v1)` vs `Set(v2)` / `Remove` under jitter | `Replay` (`Seed=1`, `4–53 ms`) | With `AllowBackgroundDistributedCacheOperations = true`, fire-and-forget L2 writes are unserialized per key and can reorder. |
| Cold `GetOrSetAsync` vs invalidation, 3-node `AutoRecovery` flapping partitions, `ProbabilisticMemoryLocker` + `SimpleCircuitBreaker` (`ExploreSchedules`), `SweepException`, `FailSafeThrottleDuration` | `Explore` / `ExploreSchedules` / `SweepException` | **PASS** — zero deadlocks, lock leaks, or unobserved faults. |

**Faultline improvements driven (`v1.5.0`):** Opt-in `<FaultlineRewriteSeededRandom>true</FaultlineRewriteSeededRandom>` for cached `[ThreadStatic]` `new Random(int)` instances; narrowed `dotnet fl audit --assemblies` exclusions to surface `Microsoft.Extensions.*` vendor DLLs.

---

## Live DST Case Study 2: Azure Cosmos DB .NET SDK (`3.65.0`)

Rewrote `Microsoft.Azure.Cosmos.Client` and `Microsoft.Azure.Cosmos.Direct` (`main` @ `b00180b`, `492` rewritten BCL call sites, `<FaultlineExcludeTypes>SystemUsageMonitor</FaultlineExcludeTypes>`, `<FaultlineRewriteSeededRandom>true</FaultlineRewriteSeededRandom>`, targeted `<FaultlinePreemptionTypes>`). Full Gateway-mode `CreateItemAsync` + `ReadItemAsync` passed `SimRunner.AssertDeterministic` (`5/5` identical runs, `159 ms`).

| Scenario | Mode / Seed | Finding & Upstream Tracking |
|---|---|---|
| Bulk `CreateItemAsync` + `CosmosClient.Dispose()` during 50 ms batch window | `Replay` (`Seed=1`, `154 ms`) | `BatchAsyncStreamer.Dispose()` cancels `currentTimer` and disposes `cancellationTokenSource` without failing buffered operations — awaited bulk tasks hang forever. ([Issue #6290](https://github.com/Azure/azure-cosmos-dotnet-v3/issues/6290) · [PR #6291](https://github.com/Azure/azure-cosmos-dotnet-v3/pull/6291)) |
| `PartitionKeyRangeFailoverInfo.IncrementRequestFailureCounts` post-window race | `ExploreSchedules` (`s1:p1@4=1`, `15 ms`) | Never acquires `timestampLock`/`counterLock`; concurrent post-window failures wipe each other's increments (`1` instead of `2`). ([Issue #6292](https://github.com/Azure/azure-cosmos-dotnet-v3/issues/6292) · [PR #6297](https://github.com/Azure/azure-cosmos-dotnet-v3/pull/6297)) |
| `TimerWheelCore.SubscribeForTimeouts` vs `Dispose()` race | `ExploreSchedules` (`s1:p2@0=2,5=2`, `15 ms`) | `Dispose()` drains queues before setting `isDisposed = true`, letting concurrent callers enqueue into a dead wheel (`SimDeadlockException`). ([Issue #6295](https://github.com/Azure/azure-cosmos-dotnet-v3/issues/6295) · [PR #6300](https://github.com/Azure/azure-cosmos-dotnet-v3/pull/6300)) |
| `TimerWheelCore.SubscribeForTimeouts` > 214.7 s timeout | `Replay` (`Seed=1`, `7 ms`) | `(int)timerTimeoutInTicks / resolutionInTicks` overflows `int` before dividing (`IndexOutOfRangeException`). ([Issue #6295](https://github.com/Azure/azure-cosmos-dotnet-v3/issues/6295) · [PR #6300](https://github.com/Azure/azure-cosmos-dotnet-v3/pull/6300)) |
| `CosmosHttpClientCore` retry backoff cancellation | `Replay` (`Seed=1`, `154 ms`) | `await Task.Delay(delayForNextRequest)` omits `cancellationToken`, overshooting cancellation by `980 ms`. ([Issue #6293](https://github.com/Azure/azure-cosmos-dotnet-v3/issues/6293) · [PR #6298](https://github.com/Azure/azure-cosmos-dotnet-v3/pull/6298)) |
| `ReadManyQueryHelper.ReadManyTaskHelperAsync` cancellation | `Replay` (`Seed=1`, `47 ms`) | `await semaphore.WaitAsync()` omits `cancellationToken` and leaks `SemaphoreSlim`; canceled at `50 ms`, blocked `10.02 s`. ([Issue #6294](https://github.com/Azure/azure-cosmos-dotnet-v3/issues/6294) · [PR #6299](https://github.com/Azure/azure-cosmos-dotnet-v3/pull/6299)) |
| `AsyncCacheNonBlocking.GetAsync` vs `Dispose()` & loser exception sharing | `ExploreSchedules` (`13–25 ms`) | Unsynchronized read of `cancellationTokenSource.Token` throws `ObjectDisposedException`; `GetOrAdd` losers bypass `TryCloneException`. |
| `GatewayStoreClient.BufferContentIfAvailableAsync`, `ResourceThrottleRetryPolicy`, `SessionContainer.SetSessionToken` | `Replay` (`7–152 ms`) | Unbounded `Content.CopyToAsync` after timeout CTS disposal; strict `<` rejects `Retry-After == maxWaitTime`; unguarded `tokenParts[1]` indexing. |

**Faultline improvements driven (`v1.7.0`):** `HttpClient(HttpMessageHandler)` deterministic completion wrapper (`SimDeterministicHttpMessageHandler`); generic-arity-aware `PreemptionInjector` + `Concurrent*` / `ReaderWriterLockSlim` yields; instance `RandomNumberGenerator.GetBytes` interception; `<FaultlineExcludeTypes>` / `--exclude-types`.

---

## Live DST Case Study 3: Confluent Kafka .NET SDK (`confluent-kafka-dotnet`)

Rewrote 6 managed Schema Registry assemblies (`Confluent.SchemaRegistry`, `Serdes.{Json,Protobuf,Avro}`, `Encryption`, `Rules`; `master` @ `ab48ed1`) with `--preempt` and `--rewrite-seeded-random` and zero manual `HttpClient` wrappers. All 6 bugs surfaced in `< 0.6 s`:

| Scenario | Mode / Seed | Finding & Upstream Tracking |
|---|---|---|
| `JsonSerializer<T>` & `ProtobufSerializer<T>` multi-topic reuse | `Replay` (`Seed=1`, `19–81 ms`) | Shared mutable instance field `schemaId` causes Topic A message #2 to silently encode Topic B's schema ID (`Expected: 101/301, Actual: 202/402`) and races outside `serdeMutex`. ([Issue #2692](https://github.com/confluentinc/confluent-kafka-dotnet/issues/2692) · [PR #2693](https://github.com/confluentinc/confluent-kafka-dotnet/pull/2693) — **Merged**) |
| `BearerAuthenticationHeaderValueProvider` & `AzureIMDSBearerAuthenticationHeaderValueProvider` concurrent refresh, dispose & request leak | `ExploreSchedules` (`s1:p2@6=1,12=1`, `24 ms`) & `Replay` | `tokenObject` is published before `ExpiryTime` and base `token`, causing `InvalidOperationException("Token not initialized")`; IMDS omits `DisposeSecrets()`; `GenerateToken()` leaks `HttpRequestMessage`. ([Issue #2694](https://github.com/confluentinc/confluent-kafka-dotnet/issues/2694) · [PR #2695](https://github.com/confluentinc/confluent-kafka-dotnet/pull/2695) — **Merged**) |
| `RestService.SendRequest` retries & `maxRetries == 0` | `Replay` (`Seed=1`, `3–4 ms`) | Leaks `HttpResponseMessage` across retries, crashes with `NullReferenceException` when `maxRetries == 0`, and sleeps a wasted backoff after the final attempt. ([Issue #2698](https://github.com/confluentinc/confluent-kafka-dotnet/issues/2698) · [PR #2699](https://github.com/confluentinc/confluent-kafka-dotnet/pull/2699) — **Merged**) |
| `CachedSchemaRegistryClient.GetLatestWithMetadataAsync` cache lookup | `Replay` (`Seed=1`, `9 ms`) | `ValueTuple` key uses reference equality on `IDictionary<string, string>` — 0% cache hit rate (`2` REST calls instead of `1`). ([Issue #2700](https://github.com/confluentinc/confluent-kafka-dotnet/issues/2700) · [PR #2701](https://github.com/confluentinc/confluent-kafka-dotnet/pull/2701) — **Merged**) |
| `ConcurrentDictionaryExtensions.GetOrAddAsync` failure vs `Clear()` + healthy retry | `ExploreSchedules` (`12 ms`) | Catch block calls unconditional `TryRemove(key, out _)` instead of value-checked removal, evicting a newly inserted healthy entry. ([Issue #2702](https://github.com/confluentinc/confluent-kafka-dotnet/issues/2702) · [PR #2703](https://github.com/confluentinc/confluent-kafka-dotnet/pull/2703) — **Merged**) |
| `CachedDekRegistryClient.GetKekAsync` vs `Dispose()` | `ExploreSchedules` (`11 ms`) | `Dispose()` disposes `cacheMutex` while in-flight calls hold it across network `await`s, throwing `ObjectDisposedException` on `cacheMutex.Release()`. ([Issue #2704](https://github.com/confluentinc/confluent-kafka-dotnet/issues/2704) · [PR #2705](https://github.com/confluentinc/confluent-kafka-dotnet/pull/2705) — **Merged**) |

**Faultline improvements driven (`v1.7.0`):** Post-unlock `Sim.Yield()` injection in `PreemptionInjector` after `ExitSyncLock()` and `SemaphoreSlim.Release` / `SimTimeHooks.Release` to expose use-after-unlock races under `ExploreSchedules`.

---

## Live DST Case Study 4: Azure Service Bus .NET SDK (`Azure.Messaging.ServiceBus`)

Rewrote unmodified `Azure.Messaging.ServiceBus.dll` + `Azure.Core.dll` (`main` @ `f0e71eba`, `465` intercepted BCL call sites) with `--preempt` and `--rewrite-seeded-random`. Five adversarial probes detonated real upstream bugs in `< 0.4 s` with zero Faultline deadlocks or hangs:

| Scenario | Mode / Seed | Finding & Upstream Tracking |
|---|---|---|
| `ConcurrentExpiringSet<TKey>` `AddOrUpdate` vs cleanup empty-reset | `ExploreSchedules` (`s1:p2@0=1,3=1`, `5 ms`) | Overwrites `_cleanupTaskCompletionSource` without re-checking `!_dictionary.IsEmpty`, losing the wakeup and leaking expired entries indefinitely. ([Issue #65566](https://github.com/Azure/azure-sdk-for-net/issues/65566) · [PR #65567](https://github.com/Azure/azure-sdk-for-net/pull/65567)) |
| `CbsTokenProvider.Dispose()` vs in-flight `AcquireJwtTokenAsync()` | `ExploreSchedules` (`s1:p0`, `10 ms`) | `Dispose()` disposes `TokenAcquireSemaphore` while held across `await Credential.GetTokenUsingDefaultScopeAsync(...)`, throwing `ObjectDisposedException` on `Release()`. ([Issue #65568](https://github.com/Azure/azure-sdk-for-net/issues/65568) · [PR #65569](https://github.com/Azure/azure-sdk-for-net/pull/65569)) |
| `AmqpReceiver.OnReceiverLinkClosed` non-session link closure | Unit / DST (`30 ms`) | Missing parentheses around `||` causes `!(exception is ServiceBusException)` to wrap non-session receiver link closures as `ServiceBusFailureReason.SessionLockLost`. ([Issue #65570](https://github.com/Azure/azure-sdk-for-net/issues/65570) · [PR #65571](https://github.com/Azure/azure-sdk-for-net/pull/65571)) |
| `ProcessorReceiveActions.CancelMessageLockRenewalAsync` | Unit / DST (`35 ms`) | Disposes `_lockRenewalCancellationSource` before `await Task.WhenAll(_renewalTasks.Keys)`, throwing `ObjectDisposedException` in winding-down renewal tasks. ([Issue #65572](https://github.com/Azure/azure-sdk-for-net/issues/65572) · [PR #65573](https://github.com/Azure/azure-sdk-for-net/pull/65573)) |
| `CancellationTokenSourceExtensions.CancelAfterLockExpired` with `DateTimeOffset.MaxValue` | `Replay` (`Seed=1`, `15 ms`) | Passes `LockedUntil - DateTimeOffset.UtcNow` directly to `CancelAfter(TimeSpan)` with no upper bound, throwing `ArgumentOutOfRangeException` in `ProcessMessageEventArgs` ctor. ([Issue #65574](https://github.com/Azure/azure-sdk-for-net/issues/65574) · [PR #65575](https://github.com/Azure/azure-sdk-for-net/pull/65575)) |
| `ServiceBusAdministrationClient.CreateQueueAsync` (`ForwardTo`) cancellation | `Replay` (`Seed=1`, `22 ms`) | `HttpRequestAndResponse.GetTokenAsync` hardcodes `CancellationToken.None` instead of forwarding the caller's token. ([Issue #65576](https://github.com/Azure/azure-sdk-for-net/issues/65576) · [PR #65577](https://github.com/Azure/azure-sdk-for-net/pull/65577)) |

**Faultline improvements driven (`v1.7.1`):** Enforced .NET BCL `MaxSupportedTimeout` (`0xfffffffe` ms) in `SimTimeHooks.CancelAfter` and `SimTimeHooks.CreateCancellationTokenSource` so overflowing `TimeSpan` delays throw `ArgumentOutOfRangeException` identically to the real BCL.

---

## Live DST Case Study 5: Npgsql (`npgsql/npgsql`)

Rewrote unmodified `Npgsql.dll` (`main` @ `dee1c6f`, `763` intercepted BCL call sites including `Socket`, `Socket` options, `NetworkStream`, and `Dns`) with `--preempt` and `--rewrite-seeded-random` against an in-memory PostgreSQL v3 wire-protocol server over `SimNetwork`. All 5 net-new upstream bugs detonated with zero Faultline deadlocks:

| Scenario | Mode / Seed | Finding & Upstream Tracking |
|---|---|---|
| `NpgsqlDataSource.RefreshPassword` vs `Dispose()`/`DisposeAsync()` | `ExploreSchedules` (`s1:p0`, `24 ms`) | `DisposeBase`/`DisposeAsyncBase` cancels and immediately disposes `_timerPasswordProviderCancellationTokenSource`, causing `ObjectDisposedException` on `.Token` and spurious error logs / unobserved task faults on clean disposal. ([Issue #6804](https://github.com/npgsql/npgsql/issues/6804) · [PR #6805](https://github.com/npgsql/npgsql/pull/6805)) |
| `ResettableCancellationTokenSource` `Start`/`Reset`/`ResetCts` vs `Dispose()` | `ExploreSchedules` (`s1:p1@5=1`, `4 ms`) | `Start()` registers the cancel callback and reads `_cts.Token` outside `lock (lockObject)`, and the callback invokes `_cts.Cancel()` directly without lock/`isDisposed` checks (`ObjectDisposedException`); `Reset()` and `ResetCts()` also access `_cts` unlocked. ([Issue #6806](https://github.com/npgsql/npgsql/issues/6806) · [PR #6807](https://github.com/npgsql/npgsql/pull/6807)) |
| `NpgsqlConnector.Wait`/`WaitAsync` + `KeepAlive` expired finite timeout & unexpected keepalive frame | `Replay` (`Seed=1`, `1–5 ms`) | Clamping expired finite `timeout <= 0` to `0` sets `Socket.ReceiveTimeout = 0` (infinite hang in sync `Wait(timeout)`); unexpected keepalive messages throw without calling `Break(...)` (leaving the connector `Open`/poisoned) and report `RowDescription` instead of `ReadyForQuery`. ([Issue #6808](https://github.com/npgsql/npgsql/issues/6808) · [PR #6809](https://github.com/npgsql/npgsql/pull/6809)) |
| `NpgsqlReadBuffer` `CancellationTimeout = 0` ("Zero for infinity") | Loopback / DST (`2 s`) | All three read paths guard `if (cancellationTimeout > 0)` and omit `Timeout = InfiniteTimeSpan` when `cancellationTimeout == 0`, re-arming `CommandTimeout` and breaking the connection prematurely. ([Issue #6810](https://github.com/npgsql/npgsql/issues/6810) · [PR #6811](https://github.com/npgsql/npgsql/pull/6811)) |

**Faultline improvements driven (`v1.8.0`):** Added transparent `new NetworkStream(Socket, ...)` (4 constructors → `SimNetworkStream`), `Socket` property/option hooks (`AddressFamily`, `Connected`, `NoDelay`, `Blocking`, `ReceiveTimeout`, `SendTimeout`, `ReceiveBufferSize`, `SendBufferSize`, `SetSocketOption`, `GetSocketOption`), `Socket.Connect(EndPoint)`, `Socket.Select`, and sync `Dns.GetHostAddresses` (+ `"localhost"` resolution) in `SimSocketOptionHooks`, `SimSocketHooks`, and `SimNetworkHooks`, plus the [[Maintainer DST Guide|Maintainer-DST-Guide]].

---

## Live DST Case Study 6: `StackExchange.Redis` & `Microsoft.Azure.StackExchangeRedis`

Rewrote unmodified `StackExchange.Redis.dll` (`172` intercepted BCL sites + `TaskResultBox<T>` subclass base-constructor sanitization) over a virtual `DuplexTransport` RESP server and unmodified `Microsoft.Azure.StackExchangeRedis.dll` (`42` intercepted BCL sites including `System.Timers.Timer`) with `--preempt`. Baseline connect + pipelined `StringGetAsync` + `DisposeAsync` ran 10 deterministic seeds in `8 ms` (`0.8 ms`/seed), while adversarial probes surfaced 4 upstream issue/PR pairs across both libraries:

| Scenario | Mode / Seed | Finding & Upstream Tracking |
|---|---|---|
| `TokenManager.StartManagingConnection` vs `StopManagingConnection` lost-start race & `allServersReauthenticated` race | `ExploreSchedules` (`s1:p1@5=1`, `41 ms`) | Unsynchronized `Interlocked` transitions + `_heartbeatTimer.Start()`/`Stop()` permanently stop the Entra ID refresh heartbeat while `_connectionCount == 1`; `bool allServersReauthenticated` mutated across concurrent `Task.Run` tasks. ([Issue #103](https://github.com/Azure/Microsoft.Azure.StackExchangeRedis/issues/103) · [PR #104](https://github.com/Azure/Microsoft.Azure.StackExchangeRedis/pull/104) → [PR #111](https://github.com/Azure/Microsoft.Azure.StackExchangeRedis/pull/111) — **Merged**) |
| `TokenManager.AcquireTokenAsync` & `InvokeHandlerWithTimeoutAsync` | `Replay` (`Seed=1`, `1–16 ms`) | Sleeps an extra backoff interval after the final failed attempt; writes `_tokenExpiry` before `GetUserName(_token)` (poisoning expiry with `IdentityObjectId == null` on bad JWTs); `Task.WhenAny` never awaits `invocation`, silently swallowing event-handler exceptions. ([Issue #105](https://github.com/Azure/Microsoft.Azure.StackExchangeRedis/issues/105) · [PR #106](https://github.com/Azure/Microsoft.Azure.StackExchangeRedis/pull/106) — **Merged**) |
| `MultiGroupMultiplexer.AddAsync` & `RunHealthCheckAsync` vs `DisposeAsync` / `Remove` | `ExploreSchedules` (`s1:p0`, `85 ms`) | `AddAsync` inserts a live `ConnectionMultiplexer` into a disposed group (leaking it forever) and fires `Added`; `RunHealthCheckAsync` fires `ConnectionChanged` after `DisposeAsync()` and `Disconnected` after `Remove(member)`; `DropAll()` omits `RemoveEventHandlers`. ([Issue #3451](https://github.com/seredis/StackExchange.Redis/issues/3451) · [PR #3452](https://github.com/seredis/StackExchange.Redis/pull/3452) — **Merged**) |
| `PhysicalConnection.OnBridgeHeartbeat()` handshake timeout & `TaskExtensions.TimeoutAfter` | Ferrous `FE0505` / `FE0419` + unit repro (`718 ms`) | `OnBridgeHeartbeat()` invokes `Shutdown(UnableToConnect)` while holding `lock (_writtenAwaitingResponse)`, creating an AB-BA lock-order cycle with `QuitAllServers()` (`lock (servers)`); `TimeoutAfter` leaks its `CancellationTokenSource` on every call. ([Issue #3453](https://github.com/seredis/StackExchange.Redis/issues/3453) · [PR #3454](https://github.com/seredis/StackExchange.Redis/pull/3454) — **Merged**) |

**Faultline improvements driven (`v1.9.0`):** Added transparent `System.Timers.Timer` interception (`SimTimersTimerHooks`), `TaskCompletionSource` / `TaskCompletionSource<T>` subclass base-constructor sanitization (`TaskCompletionSourceSubclassSanitizer`), a strictly positive monotonic epoch in `SimClock.GetTimestamp()` for `ValueStopwatch` parity, and post-`Interlocked` preemption points (with `tail.` prefix stripping) in `PreemptionInjector`.

---

## Live DST Case Study 7: Microsoft.Data.SqlClient (`dotnet/SqlClient`)

Rewrote unmodified `Microsoft.Data.SqlClient.dll` (`312` intercepted BCL sites including `TimeProvider`, `ITimer`, `Task.Yield`, `SemaphoreSlim`, and `CancellationTokenSource`) with `--preempt`. Adversarial DST probes (`SimRunner.Replay`, `ExploreSchedules`, and `SweepCancellation`) combined with Ferrous static analysis surfaced **8 distinct upstream bugs**, each filed with a minimal repro and a surgical PR with regression tests:

| Scenario | Mode / Detection | Finding & Upstream Tracking |
|---|---|---|
| `ConcurrentQueueSemaphore.WaitAsync(ct)` cancellation under contention | `Replay` / `SweepCancellation` | `_semaphore.WaitAsync()` omits `cancellationToken` and passes it only to `.ContinueWith(...)`; canceling a waiter hangs its `Task` forever, leaks a permit, and strands the next live waiter in FIFO order. ([Issue #5234](https://github.com/dotnet/SqlClient/issues/5234) · [PR #5235](https://github.com/dotnet/SqlClient/pull/5235)) |
| `BlockingPeriodErrorState` `ExitCallback` race & post-`Dispose()` `Enter()` | `ExploreSchedules` + virtual `ITimer` | Stale `ExitCallback` from a superseded timer wipes a newer blocking period and disposes the new timer; `Enter()` after `Dispose()` arms and leaks a new periodic `ITimer`. ([Issue #5236](https://github.com/dotnet/SqlClient/issues/5236) · [PR #5237](https://github.com/dotnet/SqlClient/pull/5237)) |
| `ChannelDbConnectionPool.RunWarmupLoopAsync` vs concurrent `Clear()` | `ExploreSchedules` + `EventListener` | `Clear()` / `RemoveConnection()` calling `RequestWarmup()` between loop exit and `Interlocked.Exchange(ref _warmupLoopRunning, 0)` loses the wakeup and strands the pool below `MinPoolSize`. ([Issue #5238](https://github.com/dotnet/SqlClient/issues/5238) · [PR #5239](https://github.com/dotnet/SqlClient/pull/5239) — **Merged**) |
| `SqlConnectionFactory.TryGetConnection` non-pooled `Connect Timeout` | DST + Ferrous `FE0419` | `ConnectionTimeout * 1000` overflows `int` for timeouts `> 2,147,483`, throwing `ArgumentOutOfRangeException` and leaking the `CancellationTokenSource`; `CancelAfter` also raced with fast completion disposing the CTS. ([Issue #5240](https://github.com/dotnet/SqlClient/issues/5240) · [PR #5241](https://github.com/dotnet/SqlClient/pull/5241)) |
| `SslOverTdsStream.WriteAsync` flush cancellation | Ferrous `FE0506` + unit test | `_stream.FlushAsync()` dropped the caller's `CancellationToken`. ([Issue #5242](https://github.com/dotnet/SqlClient/issues/5242) · [PR #5243](https://github.com/dotnet/SqlClient/pull/5243)) |
| `AzureAttestationEnclaveProvider` validation retry loop | `Replay` (virtual `Task.Delay`) | Both sync and async verification paths slept `_signingKeyRetryDelay` (default 3s) *before* checking `if (forceRefreshSigningKeys) throw`, doubling failure latency on terminal failures. ([Issue #5244](https://github.com/dotnet/SqlClient/issues/5244) · [PR #5245](https://github.com/dotnet/SqlClient/pull/5245)) |
| `SqlRetryIntervalEnumerators.Clone()` concurrent jitter | `Replay` + reflection probe | `MemberwiseClone()` shared a single non-thread-safe `System.Random` instance across all pooled retry clones. ([Issue #5246](https://github.com/dotnet/SqlClient/issues/5246) · [PR #5247](https://github.com/dotnet/SqlClient/pull/5247) — **Merged**) |
| `SniCommon.ValidateSslServerCertificate` & `VirtualSecureModeEnclaveProviderBase` | Ferrous `FE0419` + `EventListener` | Duplicate `{0}` placeholder logged `connectionId` as `targetServerName` and dropped `policyErrors`; two `X509Chain` instances were never disposed. ([Issue #5248](https://github.com/dotnet/SqlClient/issues/5248) · [PR #5249](https://github.com/dotnet/SqlClient/pull/5249) — **Merged**) |

**Faultline improvements driven (`v1.9.1`):** Added deterministic `Task.Yield()` interception (`SimContinuationHooks.Yield()`) that restores the active host `SimSynchronizationContext` before yielding, preventing `await Task.Yield()` (such as `ChannelDbConnectionPool.RunWarmupLoopAsync`) from escaping to the real `ThreadPool` when `SynchronizationContext.Current` is null.
