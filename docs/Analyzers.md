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
| `FL0008` | Info | `TaskCompletionSource` / `TaskCompletionSource<T>` (including subclass `: base(...)` initializers) constructed with `TaskCreationOptions.RunContinuationsAsynchronously` in unrewritten `.NET 11` `runtime-async=on` assemblies referencing `Faultline`, or `ManualResetValueTaskSourceCore<T>.RunContinuationsAsynchronously = true` in any `runtime-async=on` assembly, can bounce continuations onto the OS `ThreadPool` and cause false quiescence. Omit the flag in test helpers or use `SimSchedulerHooks.CreateTaskCompletionSource(...)`. |
| `FL0009` | Info | Custom `[AsyncMethodBuilder(...)]` on types, methods, or local functions in `.NET 11` `runtime-async=on` compilations forces Roslyn to fall back to a classic C# `IAsyncStateMachine` struct; verify the custom builder respects `SynchronizationContext`/`TaskScheduler` and does not dispatch directly to the OS `ThreadPool`. |
| `FL0010` | Warning | Blocking sync-over-async (`Task.Wait`, `Task.WaitAll`, `Task.WaitAny`, `Task<T>.Result`, `ValueTask<T>.Result`, and `TaskAwaiter`/`ValueTaskAwaiter`/`Configured*Awaiter.GetResult()`) directly inside an `async` method, `async` lambda, or `async` local function deadlocks Faultline's single-threaded simulation loop and prevents `.NET 11` runtime-async cooperative suspension. Use `await` instead. |
| `FL0011` | Info | Dynamic code generation (`new DynamicMethod`, `AssemblyBuilder.DefineDynamicAssembly`, `Expression.Compile()` without `preferInterpretation: true`), runtime assembly loading (`Assembly.Load*`, `AssemblyLoadContext.LoadFrom*`), and string-based reflection activation (`Type.GetType(string)`, `Activator.CreateInstance(string, ...)`, `Activator.CreateInstanceFrom`) are incompatible with Native AOT / trimming and bypass Faultline's build-time IL rewriter. |
| `FL0012` | Warning | Project combines `<PublishAot>true</PublishAot>` or `<PublishTrimmed>true</PublishTrimmed>` with active `Faultline.Rewriter` post-build IL rewriting (`FaultlineRewriterInstalled=true` and `FaultlineRewriteEnabled != false`). Disable rewriting for publish builds (`<FaultlineRewriteEnabled>false</FaultlineRewriteEnabled>`) or keep `Faultline.Rewriter` scoped to non-AOT test projects. |

## Scoping to Simulation-Reachable Projects

`Faultline.Analyzers` is intended for simulation-reachable code (production libraries under test and simulation test assemblies). If you install `Faultline.Analyzers` solution-wide via `Directory.Build.props` and want to exclude non-simulation projects (such as real-thread stress tests, benchmarks, or E2E suites), disable the analyzers in those projects via MSBuild:

```xml
<PropertyGroup>
  <FaultlineAnalyzersEnabled>false</FaultlineAnalyzersEnabled>
</PropertyGroup>
```

When `<FaultlineRewriteAssemblies>` is configured in `Directory.Build.props` (or on a project) with `<FaultlineRewriteEnabled>` not set to `false`, `FL0007` is automatically suppressed for any assembly listed in `<FaultlineRewriteAssemblies>` because `Faultline.Rewriter` intercepts those `ConfigureAwait` calls transparently.

## Native AOT & Trimming Projects

Production libraries compiled with `<PublishAot>true</PublishAot>` or `<PublishTrimmed>true</PublishTrimmed>` can safely reference `Faultline.Analyzers` (compile-time only, zero runtime footprint) while keeping `Faultline.Rewriter` installed exclusively in non-AOT simulation test projects. The runtime packages (`Faultline`, `Faultline.Testing.Core`, `Faultline.AspNetCore`) are annotated `<IsAotCompatible>true</IsAotCompatible>` and ship trim/AOT-clean metadata. If a project enables both `Faultline.Rewriter` and `PublishAot`/`PublishTrimmed`, both Roslyn (`FL0012`) and MSBuild (`FLW003`) emit a warning.
