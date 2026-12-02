# Changelog

All notable changes to **Faultline** will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added
- **`Faultline.Tool` (`dotnet tool`):** Added `faultline audit <path> [--format text|json]`, `faultline inspect <assembly.dll>`, and `faultline rewrite` CLI commands.
- **Ferrous Analyzers & API Reference Docs:** Enabled `Ferrous.Analyzers` (`DevelopmentDependency=true`) across `src/` (catching and fixing culture-dependent `int.TryParse`, mutable static arrays, unchecked enum casts, and unawaited tasks) and wired `Ferrous.Tool` (`dotnet fe doc`) into `publish-docs.yml` to publish `https://faultline.westness.cc/api/`.
- **Multi-Targeting (`net10.0;net11.0`) & `.NET 11` Runtime Async:** Multi-targeted `Faultline`, `Faultline.Testing`, `samples/`, and tests across `net10.0;net11.0` with `runtime-async=on` enabled automatically on `net11.0` via `Directory.Build.targets`, verified across all 80 tests on both runtimes.
- **Clock Drift Rates & `FL0005`–`FL0007` Analyzers:** Added per-host ppm linear clock drift (`SimClock.DriftPpm` and `clockDriftPpm` on `SimWorld.AddHost`) plus Roslyn determinism analyzers `FL0005` (`unsafe` blocks), `FL0006` (`GC.Collect` & finalizers), and `FL0007` (`ConfigureAwait(false)`).
- **UDP, Rich Network Faults, `System.IO.File` Interception & `Faultline.AspNetCore`:** Added `SimUdpSocket` (datagrams, out-of-order delivery, `SetDuplicateRate`, `SetBandwidth` serialization throttling), transparent `System.IO.File` IL interception (`SimFileHooks`), zero-allocation `SimStream.ReadAsync` waiter completion for `PipeReader`/Kestrel compatibility, and `Faultline.AspNetCore` (`SimConnectionListenerFactory`, `SimConnectionListener`, `SimConnectionContext`, `AddFaultlineTransport`).

## [0.1.0] - 2026-12-02

### Added
- **Deterministic Core (`Faultline`):** Single-threaded discrete-event simulation engine (`SimWorld`, `SimEngine`, `SimHost`, `SimClock` / `TimeProvider`, `Xoshiro256**` `SimRandom`, deterministic `TaskScheduler` + `SynchronizationContext`, `SimContext` via `AsyncLocal<SimHost>`, `SimTrace` execution recorder, deadlock detection via `SimDeadlockException`, and step/duration timeout guards via `SimTimeoutException`).
- **Virtual Network & Fault Injection (`Faultline.Network`):** In-memory `SimNetwork`, `SimLinkConfig`, FIFO `SimStream`, `SimListener`, single-threaded `SimHttpMessageHandler`, symmetric/asymmetric network partitions (`Partition`, `PartitionOneWay`, `Isolate`, `Heal`, `HealAll`), packet drop simulation, and host crash TCP RST with port rebinding on `Restart()`.
- **Virtual Durable Filesystem (`Faultline.Storage`):** Per-host `SimFileSystem` (`SimDiskConfig`) with simulated disk latency, explicit `fsync` durability (`flush: true` / `FlushAsync` / `FlushAllAsync`), crash-loss of unflushed writes, and deterministic torn writes (`TornWriteProbability`).
- **IL Rewriter & Bundled MSBuild Integration (`Faultline.Rewriter`):** `AsmResolver.DotNet`-based post-build IL rewriter with idempotent `[FaultlineRewrittenAttribute]` marking and bundled `buildTransitive/Faultline.Rewriter.targets`, transparently intercepting `DateTime`, `DateTimeOffset`, `Stopwatch`, `Environment.TickCount`/`TickCount64`, `TimeProvider.System`, `PeriodicTimer`, `Task.Delay`, `CancellationTokenSource` constructor & `CancelAfter`, `Task.Run` (including generic `Task.Run<T>`), `ThreadPool.QueueUserWorkItem`, `Random.Shared`, `new Random()`, `Guid.NewGuid()`, `Guid.CreateVersion7()`, `RandomNumberGenerator.Fill`/`GetBytes`, `HttpClient`, and `SocketsHttpHandler`.
- **Testing Ergonomics (`Faultline.Testing`):** `SimRunner` (`Explore`, `Replay`, `AssertDeterministic`), `SimRunFailureException` with reproduction seed and trace tail, and xUnit `[SimSeeds]` data attribute.
- **Roslyn Non-Determinism Analyzers (`Faultline.Analyzers`):** `FL0001` (`new Thread`), `FL0002` (`Parallel.*` / PLINQ `AsParallel()`), `FL0003` (`Thread.Sleep`), and `FL0004` (`[DllImport]` / `[LibraryImport]` P/Invoke).
- **Samples:** `samples/Faultline.Samples.LeaderElection` (3-node Raft-style leader election over `SimNetwork` + `SimFileSystem`) and `samples/Faultline.Samples.WriteAheadLog` (checksum-framed crash-consistent WAL with torn-tail recovery).

[Unreleased]: https://github.com/bradwestness/Faultline/compare/v0.1.0...HEAD
[0.1.0]: https://github.com/bradwestness/Faultline/releases/tag/v0.1.0
