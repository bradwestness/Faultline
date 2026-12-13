# IL Rewriter

`Faultline.Rewriter` uses [AsmResolver.DotNet](https://github.com/Washi1337/AsmResolver) to instrument compiled assemblies post-build in your test output directory.

## Intercepted BCL APIs

| Original BCL API | Faultline Hook |
|---|---|
| `DateTime.UtcNow`, `DateTime.Now`, `DateTime.Today` | `SimTimeHooks.GetUtcNow()` / `GetNow()` / `GetToday()` |
| `DateTimeOffset.UtcNow`, `DateTimeOffset.Now` | `SimTimeHooks.GetDateTimeOffsetUtcNow()` / `GetDateTimeOffsetNow()` |
| `Stopwatch.GetTimestamp()`, `Stopwatch.GetElapsedTime(...)`, `Stopwatch.StartNew()`, `new Stopwatch()` (`Start`/`Stop`/`Reset`/`Restart`/`Elapsed*`), `Environment.TickCount64`, `Environment.TickCount` | `SimTimeHooks.*` / `SimStopwatchHooks.*` |
| `TimeProvider.System` & cached `TimeProvider.System` instance calls (`GetUtcNow`, `GetLocalNow`, `GetTimestamp`, `TimestampFrequency`, `GetElapsedTime`, `CreateTimer`) | `SimTimeHooks.GetSystemTimeProvider()` / `SimTimeHooks.*(TimeProvider, ...)` |
| `new PeriodicTimer(TimeSpan[, TimeProvider])`, `System.Threading.Timer` (`Dispose(WaitHandle)` included) & `new System.Timers.Timer(...)` (`Interval`, `AutoReset`, `Enabled`, `Start`/`Stop`/`Close`/`BeginInit`/`EndInit`/`Elapsed`) | `SimTimeHooks.CreatePeriodicTimer(...)` / `SimTimerHooks.*` / `SimTimersTimerHooks.*` |
| `Task.Delay(...)` (all overloads, including `Timeout.Infinite` / `Timeout.InfiniteTimeSpan` & `TimeProvider`), `Task.WaitAsync(...)` (all 10 overloads), `SemaphoreSlim.WaitAsync(...)` (all 6 overloads) & `Release(...)` | `SimTimeHooks.Delay(...)` / `WaitAsync(...)` / `Release(...)` |
| `new CancellationTokenSource(TimeSpan / int[, TimeProvider])`, `CancelAfter(...)`, `CancelAsync()` | `SimTimeHooks.CreateCancellationTokenSource(...)` / `CancelAfter(...)` / `CancelAsync(...)` |
| `Task.Run(...)` (sync, async, generic `Task.Run<T>`) & `Task.Yield()` | `SimSchedulerHooks.Run(...)` / `SimContinuationHooks.Yield()` |
| `Task.Factory.StartNew(...)` & `TaskFactory<T>.StartNew(...)` (all 24 overloads) | `SimSchedulerHooks.StartNew(...)` / `SimContinuationStateHooks.StartNew(...)` |
| `Task.ContinueWith(...)` & `Task<T>.ContinueWith(...)` (all 40 action, func, state-passing, generic, options, and scheduler overloads) | `SimContinuationHooks.ContinueWith(...)` / `SimContinuationStateHooks.ContinueWith(...)` |
| `ThreadPool.QueueUserWorkItem(...)` (including generic `<TState>`) & `UnsafeQueueUserWorkItem(...)` | `SimSchedulerHooks.QueueUserWorkItem(...)` / `UnsafeQueueUserWorkItem(...)` |
| `Parallel.ForEachAsync<T>(...)` (`IEnumerable<T>` & `IAsyncEnumerable<T>`, all 6 overloads) | `SimSchedulerHooks.ForEachAsync<T>(...)` |
| `Task`/`Task<T>`/`ValueTask`/`ValueTask<T>`/`IAsyncEnumerable<T>`/`ConfiguredCancelableAsyncEnumerable<T>`/`IAsyncDisposable.ConfigureAwait(false)` | `SimSchedulerHooks.ConfigureAwait(...)` / `SimContinuationStateHooks.ConfigureAwait(...)` (preserves `SimSynchronizationContext` in simulation) |
| `new TaskCompletionSource(TaskCreationOptions)`, `new TaskCompletionSource<T>(TaskCreationOptions)`, and subclass `base(..., TaskCreationOptions)` calls | `SimSchedulerHooks.CreateTaskCompletionSource(...)` / `SanitizeTaskCreationOptions(...)` (strips `RunContinuationsAsynchronously` during simulation) |
| `ChannelReader<T>.ReadAllAsync(CancellationToken)` & `Task.WhenEach(...)` | `SimChannelHooks.ReadAllAsync(...)` / `WhenEach(...)` |
| `Random.Shared` | `SimRandomHooks.GetSharedRandom()` (`AmbientSimRandom`) |
| `new Random()` (parameterless) & opt-in `new Random(int)` (`<FaultlineRewriteSeededRandom>true</FaultlineRewriteSeededRandom>`) | `SimRandomHooks.CreateRandom()` (`BoundSimRandom`) / `CreateRandom(int)` (`SeededAmbientSimRandom`) |
| `Guid.NewGuid()`, `Guid.CreateVersion7(...)` | `SimRandomHooks.NewGuid()` / `CreateVersion7(...)` |
| `RandomNumberGenerator` (`Fill`, `GetBytes`, `GetNonZeroBytes`, `GetInt32`, `GetItems<T>`, `GetHexString`, `GetString`, `Shuffle<T>`) | `SimRandomHooks.*` / `SimCryptoRandomHooks.*` |
| `new HttpClient()`, `new SocketsHttpHandler()`, `new HttpClientHandler()` | `SimNetworkHooks.CreateHttpClient()` / `CreateSocketsHttpHandler()` / `CreateHttpClientHandler()` |
| `Dns` (`GetHostName`, `GetHostAddresses*`, `GetHostEntry*`, including `IPAddress` and `AddressFamily` overloads) | `SimNetworkHooks.*` |
| `TcpClient`, `TcpListener`, `Socket` (including `RemoteEndPoint`, `LocalEndPoint`, `Available`, `Poll`, `Select`, scatter/gather `SendAsync`/`ReceiveAsync`), `NetworkStream`, and `UdpClient` (unicast, connected, multicast) | `SimTcpHooks.*` / `SimSocketHooks.*` / `SimSocketOptionHooks.*` / `SimUdpHooks.*` |
| `File` (async & sync read/write/append/move/copy/exists/delete/open/create), `new FileStream(...)`, and `Directory` (`Exists`, `CreateDirectory`, `Delete`, `GetFiles`, `EnumerateFiles`) | `SimFileHooks.*` / `SimSyncFileHooks.*` (routed to `SimHost.FileSystem`) |

## Rewriting Third-Party / Vendor Assemblies

By default, `Faultline.Rewriter` only rewrites assemblies explicitly listed in `<FaultlineRewriteAssemblies>`. Third-party NuGet libraries that read wall-clock time directly (for example, `ZiggyCreatures.FusionCache` calling `DateTimeOffset.UtcNow` inside `IsLogicallyExpired`, or retry/circuit-breaker libraries calling `Stopwatch.GetTimestamp`) will continue reading real OS time unless you include their assembly name in `<FaultlineRewriteAssemblies>`:

```xml
<!-- In your test .csproj -->
<PropertyGroup>
  <FaultlineRewriteAssemblies>MyProductionAssembly;ZiggyCreatures.FusionCache;Microsoft.Extensions.Caching.Memory</FaultlineRewriteAssemblies>
  <!-- Opt in when a rewritten library caches new Random(int) in [ThreadStatic]/static fields (e.g. FusionCache's ConcurrentRandom): -->
  <FaultlineRewriteSeededRandom>true</FaultlineRewriteSeededRandom>
</PropertyGroup>
```

To discover which referenced/vendor DLLs in your test output directory read wall-clock time, timers, or seeded `new Random(int)`, run `dotnet fl audit` with `--assemblies` pointing at your build output directory (or inspect an individual DLL with `dotnet fl inspect`):

```bash
dotnet fl audit ./src --assemblies ./tests/MyApp.Tests/bin/Debug/net10.0
dotnet fl inspect ./tests/MyApp.Tests/bin/Debug/net10.0/ZiggyCreatures.FusionCache.dll
```

Any non-rewritten vendor or `Microsoft.Extensions.*` assembly calling `DateTime`, `DateTimeOffset`, `Stopwatch`, `TimeProvider`, `Task.Delay`, `PeriodicTimer`, `Timer`, `CancellationTokenSource` timers, or `new Random(int)` is flagged with an advisory hint showing the exact assembly name to add to `<FaultlineRewriteAssemblies>` (and `<FaultlineRewriteSeededRandom>true</FaultlineRewriteSeededRandom>` when seeded `Random` constructors are present).

## Opt-In Synchronous Preemption Points

By default, tasks only interleave at `await` boundaries. To expose races in lock-free `Volatile`/`Interlocked` state machines, C# `volatile` fields, and `Monitor`/`Lock` acquisition order without modifying production code, opt in to injecting `Faultline.Sim.Yield()` before `Interlocked.*`, `Volatile.*`, `volatile.` CIL field loads/stores, `Monitor.Enter`/`TryEnter`/`Wait`/`Pulse*`, and `System.Threading.Lock.Enter`/`TryEnter`/`EnterScope`:

```xml
<!-- In your test .csproj -->
<PropertyGroup>
  <FaultlineRewriteAssemblies>MyProductionAssembly</FaultlineRewriteAssemblies>
  <!-- Opt in per type (exact name, simple name, or Namespace.* wildcard) -->
  <FaultlinePreemptionTypes>MyApp.LockFreeStateMachine;MyApp.State.*</FaultlinePreemptionTypes>
  <!-- Or opt in for the entire rewritten assembly: -->
  <!-- <FaultlineInjectPreemptionPoints>true</FaultlineInjectPreemptionPoints> -->
</PropertyGroup>
```

From the CLI, pass `--preempt` or `--preempt-types "TypeA;Namespace.*"` to `dotnet fl rewrite`. For hand-placed preemption points in test helpers or custom code, call `Sim.Yield()` directly (it is a no-op outside a `SimWorld`).

**Lock-critical-section safety:** `Faultline.Rewriter` still injects `Sim.Yield()` *before* acquiring `Monitor` / `System.Threading.Lock` so lock acquisition order is explored, while suppressing `Sim.Yield()` inside active `lock` / `Monitor` / `System.Threading.Lock` / `ReaderWriterLockSlim` critical sections (including across inter-procedural helper calls) via `Sim.EnterSyncLock()` / `Sim.ExitSyncLock()`. This prevents another simulated task running on the single simulation OS thread from re-entering a reentrant lock mid-critical-section.

## .NET 11 `runtime-async=on` Notes

`Faultline.Rewriter` preserves `MethodImplAttributes.Async` and intercepts calls inside `.NET 11` runtime-async methods identically to state-machine async methods.

However, on `.NET 11` with `<Features>runtime-async=on</Features>`, awaiting a `TaskCompletionSource` / `TaskCompletionSource<T>` created with `TaskCreationOptions.RunContinuationsAsynchronously` causes CoreCLR's `RuntimeAsyncTask` to bounce continuation dispatch onto the OS `ThreadPool` before posting back to `SimSynchronizationContext`, which can trigger false quiescence (`SimDeadlockException` / `SimLivenessException`). `Faultline.Rewriter` automatically strips `RunContinuationsAsynchronously` in all rewritten assemblies via `SimSchedulerHooks.CreateTaskCompletionSource(...)`.

**Limitation for unrewritten assemblies:** Test assemblies themselves (and third-party NuGet DLLs not listed in `<FaultlineRewriteAssemblies>`) are not rewritten. If unrewritten test harness code or an unlisted dependency constructs `new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)` and awaits it inside a `net11.0` `runtime-async=on` method, either list the assembly in `<FaultlineRewriteAssemblies>`, omit `RunContinuationsAsynchronously` in test-only helpers, or use `SimSchedulerHooks.CreateTaskCompletionSource(...)` directly.

**Build-time `runtime-async` mismatch check (`FLW001`):** During MSBuild post-build rewriting, `Faultline.Rewriter` compares the compiled async mode (`MethodImplAttributes.Async` vs `[AsyncStateMachineAttribute]`) of your test assembly against every rewritten `.NET 11+` assembly and emits MSBuild warning `FLW001` if one is `runtime-async=on` and the other is `runtime-async=off`. Pre-.NET 11 vendor NuGet assemblies (e.g., `net8.0` / `net10.0`) are skipped automatically to avoid false positives. Set `<FaultlineCheckRuntimeAsyncMode>false</FaultlineCheckRuntimeAsyncMode>` to opt out when intentionally testing mixed-mode builds. `RuntimeAsyncModeInspector` also reports `HasMixedAsyncModes`, `CustomAsyncMethodBuilderCount`, `IsAotCompatible`, and `IsTrimmable` (surfaced by `dotnet fl inspect`).

## Idempotency & Pass-Through Safety

- Rewritten assemblies are stamped with `[assembly: FaultlineRewrittenAttribute]`. Subsequent incremental builds automatically skip already-rewritten DLLs.
- Every hook checks `SimContext.IsSimulating`. When running outside a `SimWorld` (e.g., regular unit tests in the same test assembly), calls fall through to the real BCL with a single null check.
- **Missing-rewriter protection (`FLW002`):** The `Faultline` package ships `buildTransitive/Faultline.targets` which emits MSBuild warning **`FLW002`** if a test project (or a project setting `<FaultlineRewriteAssemblies>`) references `Faultline` without `Faultline.Rewriter` (suppressible via `<FaultlineWarnOnMissingRewriter>false</FaultlineWarnOnMissingRewriter>`). At runtime, call `SimWorld.AssertAssemblyRewritten<T>()` or set `SimWorldOptions.RequiredRewrittenAssemblies` to fail fast if an expected assembly was not rewritten.
- **Native AOT / Trimming guard (`FLW003`):** `Faultline.Rewriter`'s `buildTransitive/Faultline.Rewriter.targets` emits MSBuild warning **`FLW003`** (alongside Roslyn diagnostic **`FL0012`**) if `<FaultlineRewriteEnabled>` is `true` while `<PublishAot>true</PublishAot>` or `<PublishTrimmed>true</PublishTrimmed>` is set, preventing rewritten simulation hooks from being linked into published AOT/trimmed binaries.
