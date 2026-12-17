# Changelog

All notable changes to **Faultline** will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [2.1.1] - 2026-12-16

### Fixed
- **Complete `FileStream` Virtual Member Overrides in `SimFileStream`:** Overrode `CopyTo`, `CopyToAsync`, `ReadByte`, `WriteByte`, `BeginRead`/`EndRead`, `BeginWrite`/`EndWrite`, `Lock`/`Unlock`, `SafeFileHandle`, and `Handle` in `SimFileStream` so callers never hit `NullReferenceException` on the uninitialized base `FileStream._strategy` field (with deterministic single-threaded APM completion and clean `NotSupportedException` for OS-only handle/lock APIs).

## [2.1.0] - 2026-12-13

### Added
- **Zero-Config GitHub Action (`action.yml`, `scripts/faultline-action.py`) & CLI CI Upgrades (`Faultline.Tool`):**
  - Added composite GitHub Action **`bradwestness/Faultline`** supporting three modes: `audit` (zero-`.csproj` `FL0001`–`FL0011` scan with SARIF 2.1.0 upload to GitHub Code Scanning, baseline diffing, Markdown PR job summaries, and workflow annotations), `fuzz` (PR or nightly deterministic seed exploration with automatic `FAULTLINE_TRACE=1` replay and trace-file capture on failure), and `inspect` (compiled assembly async-mode, AOT/trimming, and uncovered-escape summary).
  - Upgraded `dotnet fl audit` with `--sarif <path>`, multiset-accurate `--baseline <sarif>` (content-based `faultline/v1` SHA-256 fingerprints), `--rules <ids>`, and `--warn-only`.
  - Upgraded `dotnet fl fuzz` & `replay` with `--fault-case <name>` (`FAULTLINE_FAULT_CASE`), `--start auto` (deterministic daily rotating seed window), `--format json`, strict flag/filter validation, `ArgumentList` invocation, and ambient `FAULTLINE_*` env sanitization; added `--format json` to `dotnet fl inspect`.
  - Added Python unit tests (`scripts/test_faultline_action.py`), end-to-end GitHub Action CI smoke tests in `.github/workflows/ci.yml`, and [`docs/GitHub-Action.md`](docs/GitHub-Action.md).
- **Native AOT & Trimming Readiness (`Faultline`, `Faultline.Testing.Core`, `Faultline.AspNetCore`):** Enabled `<IsAotCompatible>true</IsAotCompatible>` across the runtime, testing core, and Kestrel transport packages with zero `IL2xxx`/`IL3xxx` warnings by replacing private `HttpContent.SerializeToStreamAsync` reflection in `SimHttp2ClientConnection` with zero-reflection `[UnsafeAccessor]` and tagging `SimHost` precondition exceptions via `Exception.Data` instead of `Exception.TargetSite`.
- **Expanded Runtime-Async & AOT/Trimming Roslyn Analyzers (`FL0008`–`FL0012`):**
  - Expanded **`FL0008`** (`RuntimeAsyncHazardAnalyzer`) to also catch derived `TaskCompletionSource` / `TaskCompletionSource<T>` `: base(..., TaskCreationOptions.RunContinuationsAsynchronously)` initializers and `ManualResetValueTaskSourceCore<T>.RunContinuationsAsynchronously = true` (in both production libraries and test harnesses under `runtime-async=on`).
  - Added **`FL0009`** (`Info`, `RuntimeAsyncHazardAnalyzer`) flagging custom `[AsyncMethodBuilder(...)]` on types, methods, and local functions under `.NET 11` `runtime-async=on` that force C# `IAsyncStateMachine` fallback.
  - Added **`FL0010`** (`Warning`, `RuntimeAsyncHazardAnalyzer`) flagging blocking sync-over-async calls (`Task.Wait`, `WaitAll`, `WaitAny`, `Task<T>.Result`, `ValueTask<T>.Result`, `*.GetAwaiter().GetResult()`) directly inside `async` methods, `async` lambdas, and `async` local functions.
  - Added **`FL0011`** (`Info`, `AotTrimCompatibilityAnalyzer`) flagging dynamic code generation and runtime assembly loading (`DynamicMethod`, `AssemblyBuilder.DefineDynamicAssembly`, `Expression.Compile`, `Assembly.Load*`, `AssemblyLoadContext.LoadFrom*`, `Type.GetType(string)`, string-based `Activator.CreateInstance`/`CreateInstanceFrom`) that break Native AOT/trimming and bypass build-time IL rewriting.
  - Added **`FL0012`** (`Warning`, `AotTrimCompatibilityAnalyzer`) and MSBuild warning **`FLW003`** (`Faultline.Rewriter`) guarding against combining `<PublishAot>true</PublishAot>` or `<PublishTrimmed>true</PublishTrimmed>` with active post-build `Faultline.Rewriter` rewriting.
- **Mixed-Mode & AOT Metadata Inspection (`RuntimeAsyncModeInspector`, `dotnet fl inspect`, `dotnet fl audit`):** Extended `RuntimeAsyncModeReport` with `HasMixedAsyncModes`, `CustomAsyncMethodBuilderCount`, `IsAotCompatible`, and `IsTrimmable`, surfaced them in `dotnet fl inspect`, and wired `RuntimeAsyncHazardAnalyzer` + `AotTrimCompatibilityAnalyzer` into `dotnet fl audit`.
- **Systematic Multi-Host Fault-Matrix Fuzzing (`SimRunner.ExploreFaultMatrix`, `SimRunner.ReplayFaultMatrixCase`, `SimFaultMatrix`, `SimFaultCategories`, `SimFaultMatrixOptions`, `SimFaultMatrixCase`, `SimFaultMatrixResult`, `SimFaultMatrixCaseResult`, `SimFaultMatrixFailureException`):** Automates end-to-end distributed-protocol fuzz campaigns by generating deterministic multi-host fault matrices across `Baseline`, `HostCrash` (single-host crash/restart + rolling restarts), `NetworkPartition` (isolation + pairwise partitions), `AsymmetricSplitBrain`, `ClockSkew`, `PacketLoss`, `DiskFull`, `FsyncDelay`, and seeded overlapping `Compound` schedules (plus custom `AdditionalCases`), and running every matrix cell under `SimScheduleExplorationStrategy.Hybrid` (DPOR + PCT) — or `BoundedPreemption` / `Pct` — with per-case and total campaign schedule budgets (`MaxSchedulesPerCase`, `MaxTotalSchedules`).
- **Schedule-Pinned Fault Shrinking & Exact Matrix Cell Replay:** When any `(faultCase, scheduleId)` cell fails, `ExploreFaultMatrix` automatically delta-debug shrinks the failing `SimFaultSchedule` pinned to the exact failing `SimScheduleId` (`ShrinkOnFailure = true`, preserving paired `Crash`/`Restart` lifecycle semantics and matching nested failure signatures) and reports `MinimalFaultSchedule` alongside one-line `SimRunner.ReplayFaultMatrixCase(...)` and `FAULTLINE_FAULT_CASE` + `FAULTLINE_SCHEDULE` CLI replay commands.
- **Type Forwards (`Faultline.Testing`):** Forwarded all new fault-matrix types and `SimScheduleExplorationStrategy` through `Faultline.Testing` for full `1.x`/`2.x` xUnit v2 compatibility.

## [2.0.0] - 2026-12-11

> **100% source-compatible with `1.x`.** `2.0.0` marks Faultline's milestone expansion into a unified Deterministic Simulation Testing (DST) + Probabilistic Concurrency Testing (PCT) & DPOR schedule-exploration engine.

### Added
- **Probabilistic Concurrency Testing (`SimPctScheduler`, `SimScheduleExplorationStrategy.Pct`, `SimScheduleId.ForPct`):** Implements Burckhardt et al. (ASPLOS 2010) priority-change depth scheduling using deterministic `AsyncLocal` task-lane identities (`LaneId`), lazy per-lane priority permutations, and `PctBugDepth - 1` random priority-lowering change points. Produces compact, parseable, bit-for-bit replayable schedule tokens (`s<seed>:pct<depth>@<stepEstimate>`, e.g. `s42:pct3@120`) natively supported by `SimRunner.ReplaySchedule` and `SimWorldOptions.FromEnvironment()` (`FAULTLINE_SCHEDULE`).
- **DPOR-Style Schedule-Space Reduction (`SimScheduleReducer`):** Accelerates bounded-preemption search (`EnableScheduleReduction = true`, default) with same-lane / duplicate-alternative pruning, commuting disjoint-host/lane symmetry breaking, and post-prefix execution-fingerprint subtree deduplication, reporting `PrunedSchedules` on `SimScheduleExplorationResult`.
- **Hybrid Schedule Exploration (`SimScheduleExplorationStrategy.Hybrid`):** Exhausts DPOR-pruned bounded depths `0`–`1` (reserving at least half of `MaxSchedules` for PCT when `MaxSchedules >= 4` so large depth-1 frontiers never starve PCT), then spends the remaining budget on PCT trials (`PctBugDepth = 3`) to reach depth 2–4 multi-actor bugs (ABA, 3-way pool/timer/disposal races).
- **CLI Schedule Replay (`dotnet fl replay --schedule <id>`):** Replays bounded-preemption (`s1:p1@3=1`) and PCT (`s42:pct3@120`) schedules directly from `Faultline.Tool` by setting `FAULTLINE_SCHEDULE`, `FAULTLINE_SEED`, and `FAULTLINE_TRACE=1`.
- **Documentation & Site:** Added [`docs/Schedule-Exploration-and-PCT.md`](docs/Schedule-Exploration-and-PCT.md) detailing DST vs. bounded-preemption (DPOR) vs. PCT vs. Hybrid with bug-class matrices and runnable samples, and updated `README.md`, `ROADMAP.md`, and `site/index.html`.

### Fixed
- **Strict TCP FIFO Delivery Order in `SimStream` Under `CoalesceSimultaneousTimers`:** Added a per-stream `_inFlightDeliveries` FIFO queue in `SimStream` so back-to-back TCP writes (and `Dispose`/`Abort`) landing at identical virtual timestamps can never be reordered by `SimRunner.ExploreSchedules`, `RandomInterleaving`, or `Pct` (discovered via live multi-actor `Npgsql` pool hardening probes).

## [1.10.0] - 2026-12-11

### Added
- **State-Passing `ContinueWith`, Generic `TaskFactory<T>.StartNew`, & `ConfiguredCancelableAsyncEnumerable<T>.ConfigureAwait` Interception (`SimContinuationStateHooks`):** Closes all 20 state-passing `Task.ContinueWith` / `Task<T>.ContinueWith` overloads, all 8 `TaskFactory<T>.StartNew` overloads, and `ConfiguredCancelableAsyncEnumerable<T>.ConfigureAwait(bool)` (hit by `await foreach (... in seq.WithCancellation(ct).ConfigureAwait(false))`).
- **`TimeProvider.TimestampFrequency` & Static `RandomNumberGenerator` Interception (`SimTimeHooks.GetTimestampFrequency`, `SimCryptoRandomHooks`):** Intercepts `TimeProvider.TimestampFrequency` on cached `TimeProvider.System` instances so timestamp-frequency scaling matches `SimClock.GetTimestamp()`, and intercepts `RandomNumberGenerator.GetInt32`, `GetItems<T>`, `GetHexString`, `GetString`, and `Shuffle<T>`.
- **Expanded Networking, Timer, & Sync File/Directory Interception (`SimTimerHooks`, `SimNetworkHooks`, `SimTcpHooks`, `SimSocketHooks`, `SimSocketOptionHooks`, `SimUdpHooks`, `SimFileHooks`, `SimSyncFileHooks`):** Covers `Timer.Dispose(WaitHandle)`, `Dns.GetHostName`/`GetHostEntry`/`GetHostEntryAsync(IPAddress)`, missing `TcpClient`/`TcpListener`/`Socket`/`UdpClient` overloads (including `Socket.RemoteEndPoint`, `LocalEndPoint`, `Available`, `Poll`, `Select(TimeSpan)`, scatter/gather `SendAsync`/`ReceiveAsync`, and `GetSocketOption`), async `File` `ReadOnlyMemory<char>` / `FileStreamOptions` / `Create(int, FileOptions)` overloads, and virtualized synchronous `File` + `Directory` operations (`Exists`, `CreateDirectory`, `Delete`, `GetFiles`, `EnumerateFiles`).
- **Proactive Gap Detection (`dotnet fl inspect --uncovered` & Global BCL Overload Completeness Guard):** Added `--uncovered` to `dotnet fl inspect` (`UncoveredEscapeScanner`) to surface unrewritten escape-candidate BCL calls in any compiled assembly before writing a harness, and upgraded `RewriteRuleVerificationTests` to automatically verify every intercepted `(SourceType, SourceMethod)` in `DefaultRewriteRules.All` against all public .NET BCL overloads.

## [1.9.1] - 2026-12-11

### Fixed
- **Deterministic `Task.Yield()` Interception (`SimContinuationHooks.Yield`):** Added an IL rewrite rule for `System.Threading.Tasks.Task.Yield()` that restores the active simulation/host `SimSynchronizationContext` before yielding, preventing `await Task.Yield()` (e.g., `Microsoft.Data.SqlClient`'s `ChannelDbConnectionPool.RunWarmupLoopAsync`) from escaping to the real `ThreadPool` when `SynchronizationContext.Current` is null, and surfacing `Task.Yield()` call sites in `dotnet fl inspect`.

## [1.9.0] - 2026-12-10

### Added
- **Transparent `System.Timers.Timer` Interception (`SimTimersTimerHooks`):** Intercepts `System.Timers.Timer` constructors (`()`, `(double)`, `(TimeSpan)`), `Interval`, `AutoReset`, `Enabled`, `Start()`, `Stop()`, `Close()`, `BeginInit()`, `EndInit()`, `Elapsed +=`/`-=`, and `Component.Disposed` cleanup onto `SimEngine`'s virtual clock with BCL millisecond-ceiling (`Math.Ceiling`), `ArgumentException` bounds, and `Elapsed` exception-suppression parity (discovered during the `Microsoft.Azure.StackExchangeRedis` sweep).
- **`TaskCompletionSource` Subclass Base-Constructor Sanitization (`TaskCompletionSourceSubclassSanitizer`):** Splices `SimSchedulerHooks.SanitizeTaskCreationOptions(TaskCreationOptions)` before `call instance void TaskCompletionSource[.ctor]` base-constructor calls in subclasses (such as `StackExchange.Redis`'s `TaskResultBox<T> : TaskCompletionSource<T>`), preventing `TaskCreationOptions.RunContinuationsAsynchronously` from escaping `Task.WhenAll`/`Task.WhenAny` continuations onto the real `ThreadPool`.
- **Post-`Interlocked` Synchronous Preemption Points (`PreemptionInjector`):** Injects `Sim.Yield()` after `System.Threading.Interlocked.*` calls (outside lock-protected regions) when preemption injection is enabled, allowing `SimRunner.ExploreSchedules` to surface lost-start / lost-wakeup races around atomic counter transitions.

### Fixed
- **Non-Zero Monotonic Epoch for `SimClock.GetTimestamp()`:** Anchored `SimClock.GetTimestamp()` at a strictly positive deterministic epoch (`TimestampEpochTicks = TimeSpan.TicksPerDay`) independent of wall-clock `Offset`, preventing `ValueStopwatch` implementations across ASP.NET Core, `StackExchange.Redis`, and OpenTelemetry from treating `t = 0` (`GetTimestamp() == 0`) as uninitialized or jumping backward under `SimFaultAction.SetClockSkew`.
- **`PreemptionInjector` Pre+Post Yield Refresh & `tail.` Prefix Safety:** Refreshed `current = instructions[i]` after `SpliceYieldBefore` so calls receiving both pre- and post-yields emit both points reliably, and stripped any preceding `tail.` CIL prefix to `nop` before post-call insertion so rewritten tail-called `Interlocked`/`Monitor`/`SemaphoreSlim` methods remain valid ECMA-335 CIL.

## [1.8.0] - 2026-12-10

### Added
- **Transparent `Socket` + `NetworkStream` & Sync DNS Interception (`SimSocketOptionHooks`, `SimSocketHooks`, `SimNetworkHooks`):** Intercepts `new NetworkStream(Socket, ...)` (all 4 constructors → `SimNetworkStream`), `Socket` properties & options (`AddressFamily`, `Connected`, `NoDelay`, `Blocking`, `ReceiveTimeout`, `SendTimeout`, `ReceiveBufferSize`, `SendBufferSize`, `SetSocketOption`, `GetSocketOption`), `Socket.Connect(EndPoint)`, `Socket.Select`, and synchronous `Dns.GetHostAddresses` (plus `"localhost"` resolution). Unlocks zero-modification deterministic simulation of raw-socket .NET drivers (such as `Npgsql`) over `SimNetwork` (discovered during the Npgsql sweep).
- **Documentation — Maintainer DST Guide:** Added [`docs/Maintainer-DST-Guide.md`](docs/Maintainer-DST-Guide.md), a 5-stage zero-touch DST playbook for open-source .NET authors and maintainers, wired into the Wiki sidebar, home page, and OSS sweep index.

## [1.7.1] - 2026-12-10

### Fixed
- **BCL Timeout Upper-Bound Parity (`SimTimeHooks.CancelAfter` & `CreateCancellationTokenSource`):** Enforced .NET's `MaxSupportedTimeout` (`4,294,967,294` ms / `0xfffffffe`) on `CancellationTokenSource` delays inside simulations so out-of-range delays (such as `DateTimeOffset.MaxValue - UtcNow`) throw `ArgumentOutOfRangeException` identically to the real BCL (discovered during the `Azure.Messaging.ServiceBus` sweep).

## [1.7.0] - 2026-12-10

### Added
- **Deterministic `HttpClient(HttpMessageHandler)` & `HttpClient(HttpMessageHandler, bool)` Interception (`SimNetworkHooks`):** Intercepts both handler-accepting `HttpClient` constructors and wraps custom `HttpMessageHandler` instances in `SimDeterministicHttpMessageHandler` while simulating (completing via `SimEngine.CompleteDeterministically`). Prevents unrewritten BCL `HttpClient.SendAsync` `ConfigureAwait(false)` continuations from escaping to the real `ThreadPool` and deadlocking `SimWorld` (discovered during the Azure Cosmos DB .NET SDK sweep).
- **Instance `RandomNumberGenerator` Interception (`SimRandomHooks`):** Added `VirtualInstanceCall` rules for `RandomNumberGenerator.GetBytes(byte[])`, `GetBytes(byte[], int, int)`, `GetBytes(Span<byte>)`, `GetNonZeroBytes(byte[])`, and `GetNonZeroBytes(Span<byte>)` for `netstandard2.0` libraries.
- **Type Exclusion Filter (`FaultlineExcludeTypes` / `--exclude-types`):** Added `RewriteOptions.ExcludeTypes`, CLI `--exclude-types`, and MSBuild `<FaultlineExcludeTypes>` to skip rewriting and preemption injection for ambient background monitors that block on `Thread.Sleep` inside `Task.Run` (such as `Microsoft.Azure.Cosmos.Direct`'s `SystemUsageMonitor`).
- **Expanded Synchronous Preemption Targets (`PreemptionInjector`):** Added `Sim.Yield()` injection before `System.Collections.Concurrent` (`ConcurrentDictionary`, `ConcurrentQueue`, `ConcurrentStack`, `ConcurrentBag`) and `ReaderWriterLockSlim` acquisition calls (outside lock-protected regions) and stripped generic arity suffixes (`` `N ``) in `PreemptionTypes` / `ExcludeTypes` matching so filters like `AsyncCacheNonBlocking` match `AsyncCacheNonBlocking<TKey, TValue>`.
- **Post-Unlock Synchronous Preemption Points (`PreemptionInjector`):** Injects `Sim.Yield()` after synchronous lock exits (`Monitor.Exit`, `System.Threading.Lock.Exit`/`Scope.Dispose`, `ReaderWriterLockSlim.Exit*Lock`, post-`ExitSyncLock`) and after `SemaphoreSlim.Release` / `SimTimeHooks.Release` (outside lock-protected regions) when preemption injection is enabled, allowing `SimRunner.ExploreSchedules` to surface use-after-unlock races (discovered during the Confluent Kafka .NET SDK sweep).

## [1.6.2] - 2026-12-05

### Added
- **Documentation — Faultline vs. Microsoft Coyote:** Added a side-by-side comparison guide ([`docs/Faultline-vs-Coyote.md`](docs/Faultline-vs-Coyote.md)), Wiki navigation links, a landing-page comparison section (`site/index.html` `#vs-coyote`), and a `README.md` summary highlighting how Faultline's DST model differs from Coyote's CCT approach and when to reach for Faultline.
- **MSBuild Analyzer Opt-Out (`FaultlineAnalyzersEnabled`):** Bundled `buildTransitive/Faultline.Analyzers.props` in `Faultline.Analyzers` exposing `FaultlineAnalyzersEnabled`, `FaultlineRewriteEnabled`, and `FaultlineRewriteAssemblies` as compiler-visible properties so non-simulation projects (such as real-thread stress tests or benchmarks) can opt out with `<FaultlineAnalyzersEnabled>false</FaultlineAnalyzersEnabled>`.

### Fixed
- **Analyzer `FL0007` Precision & Rewriter Awareness (`NonDeterminismAnalyzer`):** Restricted `FL0007` to BCL awaitable types (`Task`, `Task<T>`, `ValueTask`, `ValueTask<T>`, `TaskAsyncEnumerableExtensions`, `ConfiguredCancelableAsyncEnumerable<T>`) instead of name-only `ConfigureAwait` matching (eliminating false positives on user-defined lookalike methods); added detection for `ConfigureAwait(ConfigureAwaitOptions)` without `ContinueOnCapturedContext` (such as `ConfigureAwaitOptions.None` and `SuppressThrowing`) and extension-method `IAsyncEnumerable<T>`/`IAsyncDisposable.ConfigureAwait(false)`; updated the diagnostic text to clarify that `Faultline.Rewriter` virtualizes `ConfigureAwait` in rewritten assemblies; and automatically suppressed `FL0007` when the compiling assembly is listed in `<FaultlineRewriteAssemblies>` (unless `<FaultlineRewriteEnabled>` is `false`).

## [1.6.1] - 2026-12-03

### Fixed
- **Lock-Safe Synchronous Preemption Injection (`PreemptionInjector`, `Sim.EnterSyncLock` / `ExitSyncLock`):** Prevented single-thread reentrancy false positives when `<FaultlineInjectPreemptionPoints>true</FaultlineInjectPreemptionPoints>` or `<FaultlinePreemptionTypes>` rewrites methods containing `Volatile.*`, `Interlocked.*`, or `volatile` accesses inside `lock (System.Threading.Lock)` / `lock (object)` (`Monitor`) critical sections (or inside inter-procedural helper methods invoked while holding a synchronous lock). `PreemptionInjector` now skips `Sim.Yield()` inside lock-protected `try`/`finally` regions (while preserving preemption before lock entry) and instruments synchronous lock enter/exit (`Monitor`, `System.Threading.Lock`, `ReaderWriterLockSlim`) with `Sim.EnterSyncLock()` / `Sim.ExitSyncLock()` so `SimEngine.PreemptSync()` suppresses preemption while any synchronous lock is held.

## [1.6.0] - 2026-12-03

### Added
- **Host Fault Enforcement (`SimHostFaultException` & `SimWorldOptions.FailOnHostFault`):** `SimWorld.Run` and `SimRunner.Explore` now automatically fail with `SimHostFaultException` (wrapped in `SimRunFailureException` with seed, host name, root exception, and trace tail in `Explore`/`Replay`) whenever any host's entrypoint or unobserved `SimHost.RunTaskAsync` task faults. Enabled by default (`SimWorldOptions.FailOnHostFault = true`; set to `false` for tests that expect a host to fault). Cancellation from `Crash()` does not count as a fault.
- **Missing-Rewriter Detection (`FLW002` & `SimWorld` Runtime Checks):** Bundled `buildTransitive/Faultline.targets` in the `Faultline` NuGet package emitting MSBuild warning `FLW002` when a test project (or a project specifying `<FaultlineRewriteAssemblies>`) references `Faultline` without `Faultline.Rewriter` (suppressible via `<FaultlineWarnOnMissingRewriter>false</FaultlineWarnOnMissingRewriter>`). Added runtime checks `SimWorld.IsAssemblyRewritten`, `SimWorld.AssertAssemblyRewritten`, `SimWorldOptions.RequiredRewrittenAssemblies`, and an automatic trace warning when no loaded assembly carries `[FaultlineRewrittenAttribute]`.

### Fixed
- **Airtight `SimHost.Crash()` Task & Timer Termination (`SimHost.Generation`):** Added a monotonic lifecycle `Generation` on `SimHost` (bumped on `Crash()` and `Restart()`) and generation-pinned `SimSynchronizationContext` / `ReadyItem` / `TimedEvent` tracking in `SimEngine`. `Crash()` now immediately drops all queued continuations and pending timers/I/O from the crashed generation (even tasks not tied to `ShutdownToken` or woken by another host's `TaskCompletionSource`), logs `dropped N tasks on crash` in `SimTrace`, and rejects stale-generation operations across `SimFileSystem`, `SimNetwork`, `SimStream`, `SimUdpSocket`, and `SimListener` so crashed hosts can never flush durable writes or send network traffic after crashing.

## [1.5.0] - 2026-12-03

### Added
- **Opt-In Seeded `new Random(int)` Rewriting (`FaultlineRewriteSeededRandom` / `--rewrite-seeded-random`):** Added `SimRandomHooks.CreateRandom(int)` (`SeededAmbientSimRandom`), `DefaultRewriteRules.SeededRandomRule`, `RewriteOptions.RewriteSeededRandom`, CLI `--rewrite-seeded-random`, and MSBuild `<FaultlineRewriteSeededRandom>true</FaultlineRewriteSeededRandom>`. Dynamically routes to the active `SimWorld` PRNG inside a simulation (preventing `[ThreadStatic]` or `static`-cached seeded `Random` instances—such as `ZiggyCreatures.FusionCache`'s `ConcurrentRandom` used by `JitterMaxDuration`—from leaking PRNG state across simulation replays) while preserving exact `new Random(seed)` behavior outside a simulation.

### Fixed
- **Vendor Assembly Audit Coverage (`dotnet fl audit --assemblies`):** Narrowed `InspectCommand.ScanVendorAssemblies` exclusions from blanket `Microsoft.*` to compiler/test-host/BCL prefixes (`Microsoft.Build`, `Microsoft.CodeAnalysis`, `Microsoft.CSharp`, `Microsoft.DiaSymReader`, `Microsoft.NET.`, `Microsoft.TestPlatform`, `Microsoft.VisualBasic`, `Microsoft.VisualStudio`, `Microsoft.Win32.`) so runtime libraries like `Microsoft.Extensions.Caching.Memory` are reported when they read wall-clock time, and added seeded `new Random(int)` advisory hints (`VendorAssemblyHint.SeededRandomCallCount`).

## [1.4.0] - 2026-12-03

### Added
- **Strict Cancellation-Sweep Filtering & Per-Pass Metadata (`SimFaultSweepOptions` / `SimFaultSweepContext`):** Added additive `SimRunner.SweepCancellation` and `SimRunner.SweepException` overloads accepting `SimFaultSweepOptions` (`AllowScenarioCancellation`, `RequireMatchingCancellationToken`) and `SimFaultSweepContext` (`FaultPoint`, `TotalAwaitPoints`, `AwaitSite`, `FaultInjected`, `ScenarioCanceled`, `SurfacedException`, `SweepCancellationToken`), forwarded through `Faultline.Testing`.
- **Bounded-Preemption Schedule Exploration (`SimRunner.ExploreSchedules` & `SimScheduleId`):** Added iterative preemption-bounded schedule search (`SimRunner.ExploreSchedules`, `SimRunner.ReplaySchedule`, `SimScheduleExplorationOptions`, `SimScheduleExplorationResult`, `SimScheduleFailureException`, `SimScheduleId`) with replayable schedule IDs (e.g. `s1:p1@3=1`) in failure exceptions and `SimTrace`, configurable `MaxPreemptions` and `MaxSchedules` budget caps (`BudgetExhausted`, `HighestCompletedPreemptionDepth`, `ThrowOnBudgetExhausted`), and opt-in `SimWorldOptions.CoalesceSimultaneousTimers` (enabled by default in `ExploreSchedules`) so co-timed tasks interleave at preemption points without hand-arranged timing.
- **C# `volatile` Field Preemption Injection:** Extended `Faultline.Rewriter`'s opt-in preemption injector (`FaultlinePreemptionTypes` / `FaultlineInjectPreemptionPoints`) to also inject `Sim.Yield()` before C# `volatile` field loads/stores (`volatile.` CIL prefix) in addition to `Interlocked`, `Volatile`, `Monitor`, and `System.Threading.Lock`.
- **Deterministic `TaskCompletionSource` `RunContinuationsAsynchronously` Stripping for `.NET 11` Runtime Async:** Added `SimSchedulerHooks.CreateTaskCompletionSource` and `Faultline.Rewriter` rules for all 4 `TaskCompletionSource` / `TaskCompletionSource<T>` constructors taking `TaskCreationOptions`, stripping `TaskCreationOptions.RunContinuationsAsynchronously` during simulation (passing through unchanged outside simulation). Prevents CoreCLR's `.NET 11` `runtime-async=on` `RuntimeAsyncTask` continuations from bouncing onto the OS `ThreadPool` before posting back to `SimSynchronizationContext`.
- **Dual `.NET 11` Compilation Matrix (`runtime-async=on` & `runtime-async=off`), Build-Time Mismatch Warning (`FLW001`), & Roslyn Advisory (`FL0008`):** Added `<FaultlineRuntimeAsync>` MSBuild toggle and `RUNTIME_ASYNC` define constant in `Directory.Build.targets`, a self-verifying `MethodImplAttributes.Async` guard test, a parallel `test-net11-state-machine` CI job covering `net11.0` with `runtime-async=off`, `RuntimeAsyncModeInspector` (`--check-runtime-async` / `<FaultlineCheckRuntimeAsyncMode>`) in `Faultline.Rewriter` emitting MSBuild warning `FLW001` on test/subject `runtime-async` mismatches (ignoring pre-.NET 11 vendor NuGet DLLs), and Roslyn analyzer `FL0008` (`Info`, `RuntimeAsyncHazardAnalyzer`) flagging `new TaskCompletionSource(..., TaskCreationOptions.RunContinuationsAsynchronously)` in unrewritten `runtime-async=on` test assemblies referencing `Faultline`.

### Fixed
- **Swallowed Foreign-Token Cancellations in `SweepCancellation`:** `SimRunner.SweepCancellation` (including existing 1.x overloads) now rejects any escaping `OperationCanceledException` whose `CancellationToken` is a different cancelable token than the sweep's injected token (for example, a single-flight bug where cancelling one waiter also cancels a shared `CancellationTokenSource` and causes a survivor task to throw from `finally`), preventing false-green sweeps.

## [1.3.0] - 2026-12-03

### Added
- **xUnit-Free `Faultline.Testing.Core` Package:** Split framework-agnostic simulation runner types (`SimRunner`, `SimRunFailureException`, `SimChaosProfiles`, `SimFaultSchedule`, `SimFaultAction`, `SimShrinkResult`, `SimMinimalRepro`, `SimFaultSweepResult`, `SimFaultSweepFailureException`) into a zero-third-party-dependency `Faultline.Testing.Core` package (plus `SimSeeds.Range` / `SimSeeds.Rows` helpers) so xUnit v3, NUnit, MSTest, and TUnit projects avoid `xunit.extensibility.core` v2 `CS0433` collisions. `Faultline.Testing` remains 100% source- and binary-compatible via `[assembly: TypeForwardedTo(...)]` and continues to provide the xUnit v2 `[SimSeeds]` attribute.
- **Fully Deterministic `Task.WaitAsync` (`SimTaskWaiter`) & Full `TimeProvider` Interception:** Replaced BCL `CancellationPromise` delegation with single-threaded `SimTaskWaiter` across all 10 `Task`/`Task<TResult>.WaitAsync` overloads (adding token-only `WaitAsync(CancellationToken)` and guaranteeing zero `RunContinuationsAsynchronously` / `ThreadPool` escapes on `net10.0` and `net11.0`). Added `TimeProvider` overloads for `Task.Delay`, `new CancellationTokenSource`, `new PeriodicTimer`, and `callvirt`-guarded `TimeProvider` instance methods (`GetUtcNow`, `GetLocalNow`, `GetTimestamp`, `GetElapsedTime`, `CreateTimer`) so pre-cached `TimeProvider.System` references use `SimClock`.
- **Deterministic `ChannelReader<T>.ReadAllAsync`, `Task.WhenEach`, `IAsyncEnumerable`/`IAsyncDisposable.ConfigureAwait(false)`, `Task.ContinueWith`, `ThreadPool` Generic/Unsafe, and `TaskFactory.StartNew` Overloads:** Added `SimChannelHooks` and `SimContinuationHooks` plus combined generic declaring-type + generic-method rewriting (`Task<T>.ContinueWith<TNewResult>`) so `await foreach (...ReadAllAsync(ct).ConfigureAwait(false))`, `Task.WhenEach`, `ContinueWith`, `QueueUserWorkItem<TState>`, `UnsafeQueueUserWorkItem`, and `StartNew(..., LongRunning, ...)` stay single-threaded on `SimEngine`.
- **Virtual `Stopwatch` Instances, `File.*Async` Overloads, `HttpClientHandler`, and `Dns` `AddressFamily` Overloads:** Added `SimStopwatchHooks` (`new Stopwatch()`, `StartNew()`, `Start`/`Stop`/`Reset`/`Restart`/`Elapsed*`), `File.ReadAllLinesAsync`/`WriteAllLinesAsync`/`AppendAllTextAsync`/`AppendAllLinesAsync`/`Encoding`/`ReadOnlyMemory<byte>` overloads, `SimHttpClientHandler` (`new HttpClientHandler()`), and `Dns.GetHostAddressesAsync`/`GetHostEntryAsync` `AddressFamily` overloads.
- **Vendor Assembly Wall-Time Audit Hints (`dotnet fl audit --assemblies <dir>`):** Added `--assemblies <dir>` to `dotnet fl audit` to scan non-rewritten referenced/vendor DLLs for wall-time/timer call sites (e.g. FusionCache's `DateTimeOffset.UtcNow`) with `<FaultlineRewriteAssemblies>` hints, fixed `dotnet fl inspect` matching for generic declaring types, and documented third-party assembly rewriting in `docs/IL-Rewriter.md`.

### Fixed
- **Infinite `Task.Delay` & `CancelAfter`:** Fixed `SimEngine.DelayAsync` and `SimTimeHooks.CancelAfter`/`CreateCancellationTokenSource` to accept `Timeout.Infinite` / `Timeout.InfiniteTimeSpan` (parking until cancelled without scheduling a timer or throwing `ArgumentOutOfRangeException`, and cancelling any prior `CancelAfter` timer on reset).
- **Hook Boundary Hardening:** Preserved inner `OperationCanceledException.CancellationToken` on canceled source tasks in `SimTaskWaiter`, clamped `SimEngine.ScheduleTimer` against `long` tick overflow on huge delays (e.g. `TimeSpan.MaxValue`), added synchronous null guards to `SimSchedulerHooks.StartNew`, lazily attached virtual state for pre-created `Stopwatch` instances in `SimStopwatchHooks`, validated negative `SimTimer` periods in `SimClock`, and added automated BCL metadata verification and differential parity suites across `net10.0` and `net11.0`.

## [1.2.0] - 2026-12-03

### Added
- **Deterministic `CancellationTokenSource.CancelAsync`, `Task.WaitAsync(..., TimeProvider)`, and All `SemaphoreSlim.WaitAsync` / `Release` Overloads:** Added `SimTimeHooks.CancelAsync`, `SimTimeHooks.WaitAsync` (`TimeProvider` overloads for `Task` and `Task<TResult>`, substituting cached `TimeProvider.System` references with `SimClock`), and a single-threaded `SimSemaphoreCoordinator` backing all 6 `SemaphoreSlim.WaitAsync` overloads (including parameterless `WaitAsync()` and token-only `WaitAsync(CancellationToken)`) plus `SemaphoreSlim.Release()` / `Release(int)` — eliminating `ThreadPool.UnsafeQueueUserWorkItem` escapes on semaphore release and cancellation, and updated `SimConnectionContext.DisposeAsync` to use `SimTimeHooks.CancelAsync`.

## [1.1.0] - 2026-12-03

### Added
- **Deterministic `Task.WaitAsync`, `SemaphoreSlim.WaitAsync`, `Stopwatch.GetElapsedTime`, and `ConfigureAwait(false)` Interception:** Added `SimTimeHooks` & `SimSchedulerHooks` overloads plus `Faultline.Rewriter` generic-declaring-type and value-type receiver support to transparently virtualize `Stopwatch.GetElapsedTime`, `Task`/`Task<T>.WaitAsync(TimeSpan[, CancellationToken])`, `SemaphoreSlim.WaitAsync(timeout[, CancellationToken])`, and `Task`/`Task<T>`/`ValueTask`/`ValueTask<T>.ConfigureAwait(false)` (preserving `SimSynchronizationContext` during simulation so continuations never escape to the real `ThreadPool`).
- **Deterministic `Parallel.ForEachAsync` Interception:** Added `SimSchedulerHooks.ForEachAsync` and `Faultline.Rewriter` rules covering all 6 `Parallel.ForEachAsync` overloads (`IEnumerable<TSource>` and `IAsyncEnumerable<TSource>` with default, `CancellationToken`, and `ParallelOptions`), honoring `MaxDegreeOfParallelism`, seeded worker interleaving, cancellation propagation, and first-exception sibling cancellation inside `SimEngine`.

### Changed
- **Analyzer `FL0002`:** Exempted `Parallel.ForEachAsync` from `FL0002` since it is now transparently virtualized by `Faultline.Rewriter` (synchronous `Parallel.For`, `Parallel.ForEach`, `Parallel.Invoke`, and PLINQ `AsParallel()` remain flagged).

## [1.0.0] - 2026-12-03

### Added
- **HTTP/2 & gRPC-dotnet Streaming over `SimNetwork`:** Added zero-dependency RFC 9113 HTTP/2 framing (`SimHttp2FrameCodec`, `SimHttp2Frame`), RFC 7541 HPACK encoding/decoding with dynamic table & Huffman support (`SimHpackCodec`), and single-threaded multiplexed bidirectional HTTP/2 (h2c) streaming in `SimHttpMessageHandler` (with connection coalescing, streaming request/response bodies, `WINDOW_UPDATE`, `PING`/`SETTINGS` ACKs, `CONTINUATION`, `RST_STREAM`, `GOAWAY`, and response `TrailingHeaders` for `grpc-status`).
- **Deterministic `UdpClient` & Multicast Virtualization:** Added multicast group membership (`JoinMulticastGroup`, `DropMulticastGroup`, `MulticastLoopback`) and ephemeral UDP port binding to `SimUdpSocket` / `SimNetwork`, `SimUdpHooks`, and `Faultline.Rewriter` rules intercepting `System.Net.Sockets.UdpClient` (unicast, connected, and multicast gossip/discovery) without opening OS sockets.
- **Chaos & Fault-Injection Profiles:** Added `SimChaosProfiles` (`RollingRestarts`, `AsymmetricSplitBrain`, `ClockSkewStorm`, `DiskFullBurst`, `FsyncDelayBurst`), `SimFaultSchedule.Combine` / `ShiftBy`, `SimFaultAction.SetClockSkew` / `SetDiskFull` / `SetDiskLatency`, `SimRunner.ExploreWithSchedule`, and `SimDiskConfig.IsDiskFull` / `FsyncDelay` on `SimFileSystem`.
- **Seed Shrinking & Minimal Repro Timelines:** Added `SimFaultAction`, `SimFaultSchedule`, `SimRunner.ShrinkFaultSchedule` (delta-debugging `ddmin` minimization of failing multi-host fault schedules), `SimRunner.FindShortestFailure` (fewest-step failing seed search), and `SimShrinkResult` / `SimMinimalRepro` with `FormatTimeline()` for human-readable minimal reproduction timelines.
- **Opt-In Synchronous Preemption Points:** Added `Sim.Yield()` (zero-cost no-op outside a simulation) and `SimEngine` cooperative synchronous preemption (`SimWorldOptions.MaxSyncPreemptionDepth`, `SimEngine.SyncPreemptionCount`) honoring the active `SimSchedulingPolicy`, plus opt-in IL injection in `Faultline.Rewriter` (`RewriteOptions.InjectPreemptionPoints` / `PreemptionTypes`, CLI `--preempt` / `--preempt-types`, MSBuild `FaultlineInjectPreemptionPoints` / `FaultlinePreemptionTypes`) before `Interlocked`, `Volatile`, `Monitor`, and `System.Threading.Lock` calls to expose lock-free and check-then-act races between `await` boundaries.
- **Cancellation & Exception Injection at Every Await:** Added `SimAwaitFaultController` (`SimEngine.AwaitFaults`, `SimFaultKind`) and `SimRunner.SweepCancellation` / `SimRunner.SweepException` (`SimFaultSweepResult`, `SimFaultSweepFailureException`) to deterministically cancel or throw a configured exception at every await point `N = 1..M`, verify cleanup invariants and check for unobserved host task faults (`SimHost.HasFaultedTask`), and report the first failing `N` with its seed, await site, and trace tail.
- **Liveness & Bounded-Progress Assertions:** Added `SimWorld.AssertProgressAsync` (condition, `Task`, and `Task<T>` overloads) to assert progress within a virtual-time budget, `SimWorld.AssertProgressBeforeQuiescenceAsync` and `SimWorld.WaitForQuiescenceAsync` to detect quiescence with outstanding work even when idle timers remain scheduled, `SimWorld.PendingTimerCount` / `PendingIoCount` / `IsQuiescent`, and `SimLivenessException` carrying the reproduction seed, virtual time, step count, pending timer count, and trace tail.

## [0.3.2] - 2026-12-02

### Changed
- **CLI Tool Command Name (`dotnet-fl`):** Shortened `Faultline.Tool`'s `<ToolCommandName>` to `dotnet-fl` (`dotnet fl <audit|inspect|rewrite|fuzz|replay>`) to align with the `FL*` analyzer codes (matching `dotnet fe` / `FE*`).

## [0.3.1] - 2026-12-02

### Changed
- **CLI Tool Command Name (`dotnet-faultline`):** Renamed `Faultline.Tool`'s `<ToolCommandName>` to `dotnet-faultline` so it integrates natively as `dotnet faultline <audit|inspect|rewrite|fuzz|replay>`.
- **README & Docs:** Moved the CLI quick-start ahead of the C# simulation example and aligned `fuzz`/`replay` usage examples with the CLI flags.

## [0.3.0] - 2026-12-02

### Added
- **Virtual `FileStream` & `File.Open*` Interception:** Added `SimFileStream` (`SimFileSystem.OpenFileStream`) and `SimFileHooks` / `Faultline.Rewriter` rules covering `new FileStream(...)` (common constructors + `FileStreamOptions`) and `File.Open` / `OpenRead` / `OpenWrite` / `Create`, preserving buffered vs. `fsync` crash semantics without touching the OS filesystem.
- **Virtual `System.Threading.Timer` Interception:** Added `SimTimerHooks` and `Faultline.Rewriter` rules intercepting `new System.Threading.Timer(...)`, `Change(...)`, `Dispose()`, and `DisposeAsync()` on `SimEngine` without activating real OS timer threads.
- **Raw `TcpClient`, `TcpListener` & `Socket` Virtualization:** Added `SimNetworkStream`, `SimTcpHooks`, `SimSocketHooks`, virtual IP/loopback resolution in `SimNetwork.ConnectAsync`, and `Faultline.Rewriter` rules routing unmodified TCP client/server and raw `Socket` traffic over `SimNetwork`.
- **Virtual DNS & `Task.Factory.StartNew` Interception:** Added deterministic virtual IPv4 addresses (`SimHost.Address`, `10.0.x.y`), `Dns.GetHostAddressesAsync`/`GetHostEntryAsync` interception, and generic/non-generic `TaskFactory.StartNew` interception.
- **Structured Trace Export:** Added AOT-safe `SimTrace.ToJson()` and `SimTrace.ToChromeTraceJson()` (`chrome://tracing` and Perfetto compatible).
- **Environment-Driven Replay & Fuzz CLI:** Added `SimWorldOptions.FromEnvironment()` (`FAULTLINE_SEED` / `FAULTLINE_TRACE`), `SimRunner.Explore` automatic `FAULTLINE_SEED` override, and `faultline fuzz` / `faultline replay` commands in `Faultline.Tool`.

### Changed
- **Analyzer Severity (`FL0005` & `FL0007`):** Lowered `FL0005` (`unsafe` blocks) and `FL0007` (`ConfigureAwait(false)`) default severities from `Warning` to `Info` so high-performance class libraries build cleanly under `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` while still surfacing advisories (configurable via `.editorconfig`).
- **NuGet Package Metadata & README:** Switched `README.md` to pure Markdown so NuGet.org renders the logo, badges, and links cleanly, and set `<PackageProjectUrl>` to `https://faultline.westness.cc`.

## [0.2.0] - 2026-12-02

### Added
- **`Faultline.AspNetCore`:** Kestrel virtual transport (`SimConnectionListenerFactory`, `SimConnectionListener`, `SimConnectionContext`, `services.AddFaultlineTransport(host)`) for running ASP.NET Core servers over `SimNetwork`, backed by zero-allocation `SimStream.ReadAsync` waiter completion for `PipeReader`/Kestrel compatibility.
- **`Faultline.Tool` (`dotnet tool`):** Global CLI (`faultline audit <path> [--format text|json]`, `faultline inspect <assembly.dll>`, `faultline rewrite`).
- **Multi-Targeting (`net10.0;net11.0`) & `.NET 11` Runtime Async:** Multi-targeted `Faultline`, `Faultline.AspNetCore`, `Faultline.Testing`, `samples/`, and tests across `net10.0;net11.0` with `runtime-async=on` enabled automatically on `net11.0` via `Directory.Build.targets`.
- **UDP Datagrams & Rich Network Faults:** Added `SimUdpSocket` (`host.BindUdp(port)`, `SendToAsync`, `ReceiveFromAsync`, automatic crash cleanup), out-of-order datagram delivery, `SimNetwork.SetDuplicateRate`, and `SimNetwork.SetBandwidth` deterministic serialization delay.
- **Transparent `System.IO.File` IL Interception:** Added `SimFileHooks` and rewriter rules for `File.ReadAllBytesAsync`, `WriteAllBytesAsync`, `ReadAllTextAsync`, `WriteAllTextAsync`, `Exists`, and `Delete`.
- **Clock Drift Rates:** Added per-host linear ppm clock drift (`SimClock.DriftPpm` and `clockDriftPpm` on `SimWorld.AddHost`).
- **Additional Roslyn Analyzers (`FL0005`–`FL0007`):** Added `FL0005` (`unsafe` blocks), `FL0006` (`GC.Collect` & finalizers), and `FL0007` (`ConfigureAwait(false)`).
- **Build Hygiene & API Docs:** Enabled `Ferrous.Analyzers` (`DevelopmentDependency=true`) across `src/`, enforced a **90.0%** per-package line-coverage floor across all 6 packages in CI, and wired `Ferrous.Tool` (`dotnet fe doc`) into `publish-docs.yml` to publish `https://faultline.westness.cc/api/`.

## [0.1.0] - 2026-12-02

### Added
- **Deterministic Core (`Faultline`):** Single-threaded discrete-event simulation engine (`SimWorld`, `SimEngine`, `SimHost`, `SimClock` / `TimeProvider`, `Xoshiro256**` `SimRandom`, deterministic `TaskScheduler` + `SynchronizationContext`, `SimContext` via `AsyncLocal<SimHost>`, `SimTrace` execution recorder, deadlock detection via `SimDeadlockException`, and step/duration timeout guards via `SimTimeoutException`).
- **Virtual Network & Fault Injection (`Faultline.Network`):** In-memory `SimNetwork`, `SimLinkConfig`, FIFO `SimStream`, `SimListener`, single-threaded `SimHttpMessageHandler`, symmetric/asymmetric network partitions (`Partition`, `PartitionOneWay`, `Isolate`, `Heal`, `HealAll`), packet drop simulation, and host crash TCP RST with port rebinding on `Restart()`.
- **Virtual Durable Filesystem (`Faultline.Storage`):** Per-host `SimFileSystem` (`SimDiskConfig`) with simulated disk latency, explicit `fsync` durability (`flush: true` / `FlushAsync` / `FlushAllAsync`), crash-loss of unflushed writes, and deterministic torn writes (`TornWriteProbability`).
- **IL Rewriter & Bundled MSBuild Integration (`Faultline.Rewriter`):** `AsmResolver.DotNet`-based post-build IL rewriter with idempotent `[FaultlineRewrittenAttribute]` marking and bundled `buildTransitive/Faultline.Rewriter.targets`, transparently intercepting `DateTime`, `DateTimeOffset`, `Stopwatch`, `Environment.TickCount`/`TickCount64`, `TimeProvider.System`, `PeriodicTimer`, `Task.Delay`, `CancellationTokenSource` constructor & `CancelAfter`, `Task.Run` (including generic `Task.Run<T>`), `ThreadPool.QueueUserWorkItem`, `Random.Shared`, `new Random()`, `Guid.NewGuid()`, `Guid.CreateVersion7()`, `RandomNumberGenerator.Fill`/`GetBytes`, `HttpClient`, and `SocketsHttpHandler`.
- **Testing Ergonomics (`Faultline.Testing`):** `SimRunner` (`Explore`, `Replay`, `AssertDeterministic`), `SimRunFailureException` with reproduction seed and trace tail, and xUnit `[SimSeeds]` data attribute.
- **Roslyn Non-Determinism Analyzers (`Faultline.Analyzers`):** `FL0001` (`new Thread`), `FL0002` (`Parallel.*` / PLINQ `AsParallel()`), `FL0003` (`Thread.Sleep`), and `FL0004` (`[DllImport]` / `[LibraryImport]` P/Invoke).
- **Samples:** `samples/Faultline.Samples.LeaderElection` (3-node Raft-style leader election over `SimNetwork` + `SimFileSystem`) and `samples/Faultline.Samples.WriteAheadLog` (checksum-framed crash-consistent WAL with torn-tail recovery).

[Unreleased]: https://github.com/bradwestness/Faultline/compare/v2.1.1...HEAD
[2.1.1]: https://github.com/bradwestness/Faultline/compare/v2.1.0...v2.1.1
[2.1.0]: https://github.com/bradwestness/Faultline/compare/v2.0.0...v2.1.0
[2.0.0]: https://github.com/bradwestness/Faultline/compare/v1.10.0...v2.0.0
[1.10.0]: https://github.com/bradwestness/Faultline/compare/v1.9.1...v1.10.0
[1.9.1]: https://github.com/bradwestness/Faultline/compare/v1.9.0...v1.9.1
[1.9.0]: https://github.com/bradwestness/Faultline/compare/v1.8.0...v1.9.0
[1.8.0]: https://github.com/bradwestness/Faultline/compare/v1.7.1...v1.8.0
[1.7.1]: https://github.com/bradwestness/Faultline/compare/v1.7.0...v1.7.1
[1.7.0]: https://github.com/bradwestness/Faultline/compare/v1.6.2...v1.7.0
[1.6.2]: https://github.com/bradwestness/Faultline/compare/v1.6.1...v1.6.2
[1.6.1]: https://github.com/bradwestness/Faultline/compare/v1.6.0...v1.6.1
[1.6.0]: https://github.com/bradwestness/Faultline/compare/v1.5.0...v1.6.0
[1.5.0]: https://github.com/bradwestness/Faultline/compare/v1.4.0...v1.5.0
[1.4.0]: https://github.com/bradwestness/Faultline/compare/v1.3.0...v1.4.0
[1.3.0]: https://github.com/bradwestness/Faultline/compare/v1.2.0...v1.3.0
[1.2.0]: https://github.com/bradwestness/Faultline/compare/v1.1.0...v1.2.0
[1.1.0]: https://github.com/bradwestness/Faultline/compare/v1.0.0...v1.1.0
[1.0.0]: https://github.com/bradwestness/Faultline/compare/v0.3.2...v1.0.0
[0.3.2]: https://github.com/bradwestness/Faultline/compare/v0.3.1...v0.3.2
[0.3.1]: https://github.com/bradwestness/Faultline/compare/v0.3.0...v0.3.1
[0.3.0]: https://github.com/bradwestness/Faultline/compare/v0.2.0...v0.3.0
[0.2.0]: https://github.com/bradwestness/Faultline/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/bradwestness/Faultline/releases/tag/v0.1.0
