# IL Rewriter

`Faultline.Rewriter` uses [AsmResolver.DotNet](https://github.com/Washi1337/AsmResolver) to instrument compiled assemblies post-build in your test output directory.

## Intercepted BCL APIs

| Original BCL API | Faultline Hook |
|---|---|
| `DateTime.UtcNow`, `DateTime.Now`, `DateTime.Today` | `SimTimeHooks.GetUtcNow()` / `GetNow()` / `GetToday()` |
| `DateTimeOffset.UtcNow`, `DateTimeOffset.Now` | `SimTimeHooks.GetDateTimeOffsetUtcNow()` / `GetDateTimeOffsetNow()` |
| `Stopwatch.GetTimestamp()`, `Environment.TickCount64`, `Environment.TickCount` | `SimTimeHooks.GetTimestamp()` / `GetTickCount64()` / `GetTickCount()` |
| `TimeProvider.System` | `SimTimeHooks.GetSystemTimeProvider()` |
| `new PeriodicTimer(TimeSpan)` | `SimTimeHooks.CreatePeriodicTimer(TimeSpan)` |
| `Task.Delay(...)` (all overloads) | `SimTimeHooks.Delay(...)` |
| `new CancellationTokenSource(TimeSpan / int)`, `CancelAfter(...)` | `SimTimeHooks.CreateCancellationTokenSource(...)` / `CancelAfter(...)` |
| `Task.Run(...)` (sync, async, generic `Task.Run<T>`) | `SimSchedulerHooks.Run(...)` |
| `Task.Factory.StartNew(...)` (sync & generic) | `SimSchedulerHooks.StartNew(...)` |
| `ThreadPool.QueueUserWorkItem(...)` | `SimSchedulerHooks.QueueUserWorkItem(...)` |
| `Random.Shared` | `SimRandomHooks.GetSharedRandom()` (`AmbientSimRandom`) |
| `new Random()` (parameterless) | `SimRandomHooks.CreateRandom()` (`BoundSimRandom`) |
| `Guid.NewGuid()`, `Guid.CreateVersion7(...)` | `SimRandomHooks.NewGuid()` / `CreateVersion7(...)` |
| `RandomNumberGenerator.Fill`, `RandomNumberGenerator.GetBytes` | `SimRandomHooks.FillCryptoBytes` / `GetCryptoBytes` |
| `new HttpClient()`, `new SocketsHttpHandler()` | `SimNetworkHooks.CreateHttpClient()` / `CreateSocketsHttpHandler()` |
| `Dns.GetHostAddressesAsync`, `Dns.GetHostEntryAsync` | `SimNetworkHooks.GetHostAddressesAsync` / `GetHostEntryAsync` |
| `File.ReadAllBytesAsync`, `WriteAllBytesAsync`, `ReadAllTextAsync`, `WriteAllTextAsync`, `Exists`, `Delete` | `SimFileHooks.*` (routed to `SimHost.FileSystem`) |

## Idempotency & Pass-Through Safety

- Rewritten assemblies are stamped with `[assembly: FaultlineRewrittenAttribute]`. Subsequent incremental builds automatically skip already-rewritten DLLs.
- Every hook checks `SimContext.IsSimulating`. When running outside a `SimWorld` (e.g., regular unit tests in the same test assembly), calls fall through to the real BCL with a single null check.
