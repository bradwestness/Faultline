# Faultline Roadmap

This document tracks the planned milestones for **Faultline**, a deterministic simulation testing (DST) library for .NET inspired by Rust's MadSim and FoundationDB's simulation engine.

## Milestone 1 — Deterministic Core *(Completed)*

- [x] Single-threaded discrete-event simulation engine (`SimEngine`, `SimWorld`, `SimWorldOptions`)
- [x] Cross-platform seeded PRNG (`Xoshiro256**` via `SplitMix64`) with deterministic `Fork()` and `Shuffle()`
- [x] Virtual `TimeProvider` (`SimClock`) with per-host clock offsets and deterministic `ITimer`
- [x] Deterministic `TaskScheduler` + `SynchronizationContext` with `AsyncLocal<SimHost>` affinity
- [x] Seeded random task interleaving (`RandomInterleaving`) and `Fifo` scheduling policies
- [x] Host `Crash()` / `Restart()` lifecycle
- [x] Automatic deadlock detection (`SimDeadlockException`) and step/duration timeout guards (`SimTimeoutException`)
- [x] Transparent pass-through interception hooks (`SimTimeHooks`, `SimRandomHooks`, `SimSchedulerHooks`)

## Milestone 2 — AsmResolver IL Rewriter & MSBuild Integration *(Completed)*

- [x] `AsmResolver.DotNet`-based IL rewriter (`Faultline.Rewriter`) with idempotent `[FaultlineRewrittenAttribute]`
- [x] Rewriting of `DateTime`, `DateTimeOffset`, `Stopwatch`, `Environment.TickCount64`, `TimeProvider.System`
- [x] Rewriting of `Task.Delay`, `Task.Run` (including generic `Task.Run<T>`), and `ThreadPool.QueueUserWorkItem`
- [x] Rewriting of `Random.Shared` (`AmbientSimRandom`), parameterless `new Random()` (`BoundSimRandom`), `Guid.NewGuid()`, and `Guid.CreateVersion7()`
- [x] Automatic post-build MSBuild integration (`build/Faultline.targets`)
- [x] End-to-end verification against a zero-Faultline-dependency `Faultline.TestSubject` assembly

## Milestone 3 — Virtual Network & Fault Injection *(Next)*

- [ ] In-memory virtual network (`SimNetwork`) with per-link latency, jitter, packet drop, duplication, and reordering
- [ ] Symmetric and asymmetric network partitions (`Partition(hostA, hostB)`, `Heal`, `HealAll`)
- [ ] In-memory `SimStream` with TCP-like backpressure and abrupt reset on `SimHost.Crash()`
- [ ] IL interception for `SocketsHttpHandler` (`ConnectCallback`), `TcpClient`, and `TcpListener`
- [ ] `CancellationTokenSource.CancelAfter` and `PeriodicTimer` IL interception
- [ ] Multi-node distributed sample (e.g., Raft / consensus or leader election) running unmodified under Faultline

## Milestone 4 — Test Runner Ergonomics & Safety Analyzers

- [ ] `Faultline.Testing`: xUnit `[SimTest(Seeds = N)]` / `[SimTest(Seed = ...)]` attribute for multi-seed fuzzing and one-line failure replay
- [ ] Execution trace recorder & structured diff output on failure
- [ ] `Faultline.Analyzers`: Roslyn analyzers flagging non-deterministic escapes (`new Thread`, `Parallel.*`, P/Invoke, `unsafe`, `ConfigureAwait(false)` pitfalls)
- [ ] NuGet packaging of `Faultline` with bundled MSBuild `.targets` and rewriter tool

## Future / Stretch

- [ ] Virtual durable filesystem (`SimFileSystem`) with simulated `fsync`, torn writes, and crash-loss of unflushed buffers
- [ ] Seed shrinking / minimal failure timeline discovery
- [ ] Optional `SimClock` drift rates (ppm clock skew over long virtual runs)
