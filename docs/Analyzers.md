# Roslyn Analyzers (`Faultline.Analyzers`)

`Faultline.Analyzers` ships compile-time diagnostics that catch non-deterministic escapes IL rewriting cannot safely virtualize:

| Rule ID | Severity | Description |
|---|---|---|
| `FL0001` | Warning | Direct `new Thread(...)` bypasses Faultline's single-threaded scheduler; use `Task.Run` instead. |
| `FL0002` | Warning | Synchronous `Parallel.*` (`Parallel.For`, `Parallel.ForEach`, `Parallel.Invoke`) and PLINQ (`AsParallel()`) dispatch work to real multi-threaded CLR ThreadPool workers. (`Parallel.ForEachAsync` is intercepted by `Faultline.Rewriter` and exempt.) |
| `FL0003` | Warning | `Thread.Sleep(...)` blocks the single-threaded simulation loop; use `await Task.Delay(...)` instead. |
| `FL0004` | Warning | `[DllImport]` / `[LibraryImport]` P/Invoke methods cannot be intercepted by IL rewriting. |
| `FL0005` | Info | `unsafe` blocks bypass managed safety and may hide unmanaged state/pointers. Opt into `warning`/`error` via `.editorconfig` when auditing strict managed boundaries. |
| `FL0006` | Warning | `GC.Collect(...)` and finalizers (`~T()`) depend on non-deterministic GC timing and background threads. |
| `FL0007` | Info | `ConfigureAwait(false)` and `ConfigureAwait(ConfigureAwaitOptions)` without `ContinueOnCapturedContext` on BCL awaitables (`Task`, `Task<T>`, `ValueTask`, `ValueTask<T>`, `IAsyncEnumerable<T>`, `IAsyncDisposable`) bypass `SimSynchronizationContext` in **unrewritten** assemblies and may allow continuations to escape onto the real `ThreadPool`. Automatically virtualized by `Faultline.Rewriter` (and automatically suppressed when the compiling assembly is listed in `<FaultlineRewriteAssemblies>` with rewriting enabled). |
| `FL0008` | Info | `new TaskCompletionSource(..., TaskCreationOptions.RunContinuationsAsynchronously)` in an unrewritten `.NET 11` `runtime-async=on` assembly referencing `Faultline` can bounce continuations onto the OS `ThreadPool` and cause false quiescence. Omit the flag in test helpers or use `SimSchedulerHooks.CreateTaskCompletionSource(...)`. |

## Scoping to Simulation-Reachable Projects

`Faultline.Analyzers` is intended for simulation-reachable code (production libraries under test and simulation test assemblies). If you install `Faultline.Analyzers` solution-wide via `Directory.Build.props` and want to exclude non-simulation projects (such as real-thread stress tests, benchmarks, or E2E suites), disable the analyzers in those projects via MSBuild:

```xml
<PropertyGroup>
  <FaultlineAnalyzersEnabled>false</FaultlineAnalyzersEnabled>
</PropertyGroup>
```

When `<FaultlineRewriteAssemblies>` is configured in `Directory.Build.props` (or on a project) with `<FaultlineRewriteEnabled>` not set to `false`, `FL0007` is automatically suppressed for any assembly listed in `<FaultlineRewriteAssemblies>` because `Faultline.Rewriter` intercepts those `ConfigureAwait` calls transparently.
