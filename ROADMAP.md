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

## Milestone 3 — Virtual Network & Fault Injection *(Completed)*

- [x] In-memory virtual network (`SimNetwork`, `SimLinkConfig`) with per-link latency, jitter, and packet drop probability
- [x] Symmetric and asymmetric network partitions (`Partition`, `PartitionOneWay`, `Isolate`, `Heal`, `HealAll`)
- [x] In-memory FIFO `SimStream` & `SimListener` with abrupt TCP RST on `SimHost.Crash()` and port rebind on `Restart()`
- [x] Deterministic single-threaded `SimHttpMessageHandler` + IL interception for `new HttpClient()` and `new SocketsHttpHandler()`
- [x] `CancellationTokenSource.CancelAfter` IL interception (instance-method rewriting support in `Faultline.Rewriter`)

## Milestone 4 — Test Runner Ergonomics & Safety Analyzers *(Completed)*

- [x] `Faultline.Testing`: `SimRunner` (`Explore`, `Replay`, `AssertDeterministic`), `SimRunFailureException`, and xUnit `[SimSeeds]` data attribute for multi-seed exploration and single-seed replay
- [x] Bounded execution trace recorder (`SimTrace`, `SimWorldOptions.EnableTracing`) with formatted failure tail
- [x] `Faultline.Analyzers`: Roslyn analyzers (`FL0001` `new Thread`, `FL0002` `Parallel.*`/PLINQ, `FL0003` `Thread.Sleep`, `FL0004` P/Invoke)
- [x] NuGet packaging across all four packages (`Faultline`, `Faultline.Rewriter`, `Faultline.Testing`, `Faultline.Analyzers`) wired into CI and OIDC release workflows

## Future / Stretch

- [x] Virtual durable filesystem (`SimFileSystem`) with simulated `fsync`, torn writes, and crash-loss of unflushed buffers + `WriteAheadLog` and `LeaderElection` samples
- [ ] Seed shrinking / minimal failure timeline discovery
- [ ] Optional `SimClock` drift rates (ppm clock skew over long virtual runs)
