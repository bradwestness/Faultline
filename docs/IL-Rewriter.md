# IL Rewriter

`Faultline.Rewriter` uses [AsmResolver.DotNet](https://github.com/Washi1337/AsmResolver) to instrument compiled assemblies post-build in your test output directory.

## Intercepted BCL APIs

| Original BCL API | Faultline Hook |
|---|---|
| `DateTime.UtcNow`, `DateTime.Now` | `SimTimeHooks.GetUtcNow()` / `GetNow()` |
| `DateTimeOffset.UtcNow`, `DateTimeOffset.Now` | `SimTimeHooks.GetDateTimeOffsetUtcNow()` / `GetDateTimeOffsetNow()` |
| `Stopwatch.GetTimestamp()`, `Environment.TickCount64` | `SimTimeHooks.GetTimestamp()` / `GetTickCount64()` |
| `TimeProvider.System` | `SimTimeHooks.GetSystemTimeProvider()` |
| `Task.Delay(...)` (all overloads) | `SimTimeHooks.Delay(...)` |
| `Task.Run(...)` (sync, async, generic `Task.Run<T>`) | `SimSchedulerHooks.Run(...)` |
| `ThreadPool.QueueUserWorkItem(...)` | `SimSchedulerHooks.QueueUserWorkItem(...)` |
| `Random.Shared` | `SimRandomHooks.GetSharedRandom()` (`AmbientSimRandom`) |
| `new Random()` (parameterless) | `SimRandomHooks.CreateRandom()` (`BoundSimRandom`) |
| `Guid.NewGuid()`, `Guid.CreateVersion7(...)` | `SimRandomHooks.NewGuid()` / `CreateVersion7(...)` |

## Idempotency & Pass-Through Safety

- Rewritten assemblies are stamped with `[assembly: FaultlineRewrittenAttribute]`. Subsequent incremental builds automatically skip already-rewritten DLLs.
- Every hook checks `SimContext.IsSimulating`. When running outside a `SimWorld` (e.g., regular unit tests in the same test assembly), calls fall through to the real BCL with a single null check.
