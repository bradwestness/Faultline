# Changelog

All notable changes to **Faultline** will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added
- **Milestone 1 (Deterministic Core):** `SimWorld`, `SimEngine`, `SimHost`, `SimClock` (`TimeProvider`), `SimRandom` (`Xoshiro256**`), deterministic `TaskScheduler` + `SynchronizationContext`, `SimContext` (`AsyncLocal<SimHost>`), deadlock/timeout detection, and interception hooks (`SimTimeHooks`, `SimRandomHooks`, `SimSchedulerHooks`).
- **Milestone 2 (IL Rewriter):** `Faultline.Rewriter` powered by `AsmResolver.DotNet`, idempotent `[FaultlineRewrittenAttribute]` marking, `build/Faultline.targets` MSBuild post-build integration, and zero-dependency `Faultline.TestSubject` end-to-end tests.
- **Milestone 3 (Virtual Network & Fault Injection):** `SimNetwork`, `SimLinkConfig`, FIFO `SimStream`, `SimListener`, `SimHttpMessageHandler`, symmetric/asymmetric partitions (`Partition`, `PartitionOneWay`, `Isolate`, `Heal`, `HealAll`), host crash TCP RST, and IL interception for `new HttpClient()`, `new SocketsHttpHandler()`, and `CancellationTokenSource.CancelAfter`.
- **Milestone 4 (Testing Ergonomics & Analyzers):** `SimTrace` execution recorder, `Faultline.Testing` (`SimRunner.Explore`/`Replay`/`AssertDeterministic`, `SimRunFailureException`, xUnit `[SimSeeds]`), `Faultline.Analyzers` (`FL0001`–`FL0004`), and `AGENTS.md`.
- **Virtual Filesystem & Samples:** `SimFileSystem` (`SimDiskConfig`, `fsync` durability, crash-loss of unflushed writes, deterministic torn writes) plus `samples/Faultline.Samples.LeaderElection` (3-node Raft-style election over `SimNetwork` + `SimFileSystem`) and `samples/Faultline.Samples.WriteAheadLog` (checksum-framed WAL with torn-tail recovery).
- **Expanded IL Interception, Bundled Packaging & 90% Coverage Gate:** Added IL rewriter rules for `new PeriodicTimer(TimeSpan)`, `new CancellationTokenSource(TimeSpan/int)`, `DateTime.Today`, `Environment.TickCount`, and `RandomNumberGenerator.Fill`/`GetBytes`; bundled `buildTransitive/Faultline.Rewriter.targets` + `tools/net10.0/*` into `Faultline.Rewriter.nupkg`; enforced a **90.0%** per-package line-coverage floor in `ci.yml`.
- **Repository Hygiene:** `.editorconfig` with strict formatting and complexity guardrails (`CA1502`, `CA1505`, `CA1506`), Central Package Management (`Directory.Packages.props`), `CONTRIBUTING.md`, `ROADMAP.md`, `SECURITY.md`, and GitHub Actions workflows (`ci.yml`, `release.yml` with OIDC NuGet trusted publishing, `codeql.yml`).

[Unreleased]: https://github.com/bradwestness/Faultline/commits/main
