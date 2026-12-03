# IL Rewriter

`Faultline.Rewriter` uses [AsmResolver.DotNet](https://github.com/Washi1337/AsmResolver) to instrument compiled assemblies post-build in your test output directory.

## Intercepted BCL APIs

| Original BCL API | Faultline Hook |
|---|---|
| `DateTime.UtcNow`, `DateTime.Now`, `DateTime.Today` | `SimTimeHooks.GetUtcNow()` / `GetNow()` / `GetToday()` |
| `DateTimeOffset.UtcNow`, `DateTimeOffset.Now` | `SimTimeHooks.GetDateTimeOffsetUtcNow()` / `GetDateTimeOffsetNow()` |
| `Stopwatch.GetTimestamp()`, `Stopwatch.GetElapsedTime(...)`, `Environment.TickCount64`, `Environment.TickCount` | `SimTimeHooks.GetTimestamp()` / `GetElapsedTime(...)` / `GetTickCount64()` / `GetTickCount()` |
| `TimeProvider.System` | `SimTimeHooks.GetSystemTimeProvider()` |
| `new PeriodicTimer(TimeSpan)` | `SimTimeHooks.CreatePeriodicTimer(TimeSpan)` |
| `Task.Delay(...)` (all overloads), `Task.WaitAsync(TimeSpan[, TimeProvider][, CancellationToken])`, `SemaphoreSlim.WaitAsync(...)` (all 6 overloads) & `Release(...)` | `SimTimeHooks.Delay(...)` / `WaitAsync(...)` / `Release(...)` |
| `new CancellationTokenSource(TimeSpan / int)`, `CancelAfter(...)`, `CancelAsync()` | `SimTimeHooks.CreateCancellationTokenSource(...)` / `CancelAfter(...)` / `CancelAsync(...)` |
| `Task.Run(...)` (sync, async, generic `Task.Run<T>`) | `SimSchedulerHooks.Run(...)` |
| `Task.Factory.StartNew(...)` (sync & generic) | `SimSchedulerHooks.StartNew(...)` |
| `ThreadPool.QueueUserWorkItem(...)` | `SimSchedulerHooks.QueueUserWorkItem(...)` |
| `Parallel.ForEachAsync<T>(...)` (`IEnumerable<T>` & `IAsyncEnumerable<T>`, all 6 overloads) | `SimSchedulerHooks.ForEachAsync<T>(...)` |
| `Task`/`Task<T>`/`ValueTask`/`ValueTask<T>.ConfigureAwait(false)` | `SimSchedulerHooks.ConfigureAwait(...)` (preserves `SimSynchronizationContext` in simulation) |
| `Random.Shared` | `SimRandomHooks.GetSharedRandom()` (`AmbientSimRandom`) |
| `new Random()` (parameterless) | `SimRandomHooks.CreateRandom()` (`BoundSimRandom`) |
| `Guid.NewGuid()`, `Guid.CreateVersion7(...)` | `SimRandomHooks.NewGuid()` / `CreateVersion7(...)` |
| `RandomNumberGenerator.Fill`, `RandomNumberGenerator.GetBytes` | `SimRandomHooks.FillCryptoBytes` / `GetCryptoBytes` |
| `new HttpClient()`, `new SocketsHttpHandler()` | `SimNetworkHooks.CreateHttpClient()` / `CreateSocketsHttpHandler()` |
| `Dns.GetHostAddressesAsync`, `Dns.GetHostEntryAsync` | `SimNetworkHooks.GetHostAddressesAsync` / `GetHostEntryAsync` |
| `UdpClient` (unicast, connected, `JoinMulticastGroup` / `DropMulticastGroup`) | `SimUdpHooks.*` (routed to `SimUdpSocket` & `SimNetwork` multicast) |
| `File.ReadAllBytesAsync`, `WriteAllBytesAsync`, `ReadAllTextAsync`, `WriteAllTextAsync`, `Exists`, `Delete` | `SimFileHooks.*` (routed to `SimHost.FileSystem`) |

## Opt-In Synchronous Preemption Points

By default, tasks only interleave at `await` boundaries. To expose races in lock-free `Volatile`/`Interlocked` state machines and `Monitor`/`Lock` acquisition order without modifying production code, opt in to injecting `Faultline.Sim.Yield()` before `Interlocked.*`, `Volatile.*`, `Monitor.Enter`/`TryEnter`/`Wait`/`Pulse*`, and `System.Threading.Lock.Enter`/`TryEnter`/`EnterScope`:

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

## Idempotency & Pass-Through Safety

- Rewritten assemblies are stamped with `[assembly: FaultlineRewrittenAttribute]`. Subsequent incremental builds automatically skip already-rewritten DLLs.
- Every hook checks `SimContext.IsSimulating`. When running outside a `SimWorld` (e.g., regular unit tests in the same test assembly), calls fall through to the real BCL with a single null check.
