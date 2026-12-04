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
| `FL0007` | Info | `ConfigureAwait(false)` bypasses `SimSynchronizationContext` and may allow continuations to escape onto the real `ThreadPool`. Opt into `warning`/`error` via `.editorconfig` for service code. |
| `FL0008` | Info | `new TaskCompletionSource(..., TaskCreationOptions.RunContinuationsAsynchronously)` in an unrewritten `.NET 11` `runtime-async=on` assembly referencing `Faultline` can bounce continuations onto the OS `ThreadPool` and cause false quiescence. Omit the flag in test helpers or use `SimSchedulerHooks.CreateTaskCompletionSource(...)`. |
