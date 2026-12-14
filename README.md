[![Faultline Logo](https://raw.githubusercontent.com/bradwestness/Faultline/main/assets/icon.png)](https://faultline.westness.cc/)

# Faultline

[![CI](https://github.com/bradwestness/Faultline/actions/workflows/ci.yml/badge.svg)](https://github.com/bradwestness/Faultline/actions/workflows/ci.yml)
[![Website & API Docs](https://github.com/bradwestness/Faultline/actions/workflows/publish-docs.yml/badge.svg)](https://faultline.westness.cc/)
[![NuGet](https://img.shields.io/nuget/v/Faultline.svg)](https://www.nuget.org/packages/Faultline/)
[![.NET 10 / 11](https://img.shields.io/badge/.NET-10.0%20%7C%2011.0-512BD4)](https://dotnet.microsoft.com/)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](https://github.com/bradwestness/Faultline/blob/main/LICENSE)

**Deterministic simulation testing (DST) for .NET 10 & .NET 11** — *"They tell me the fault line runs right through here."*

[Website](https://faultline.westness.cc) · [API Docs](https://faultline.westness.cc/api/) · [Wiki](https://github.com/bradwestness/Faultline/wiki) · [Roadmap](https://github.com/bradwestness/Faultline/blob/main/ROADMAP.md) · [Changelog](https://github.com/bradwestness/Faultline/blob/main/CHANGELOG.md)

You don't know when a partition, clock skew, or crash will hit in production—you just know it's gonna be. Inspired by Rust's [MadSim](https://github.com/madsim-rs/madsim) and FoundationDB's simulation engine, Faultline runs concurrent and distributed C# `async`/`await` systems inside a **single-threaded, seed-driven discrete-event simulator**—giving you virtual time, deterministic task interleaving, simulated networks, durable storage crash faults, and exact seed-based bug replay.

## Goals

- **Zero production footprint** — Production projects never reference Faultline; IL interception runs only in test builds.
- **Bit-for-bit deterministic replay** — Every failure prints a `ulong` seed that reproduces the exact same interleaving, timestamps, and random numbers on any machine.
- **Fast virtual time** — Multi-minute timeouts, clock drift, and election intervals execute in microseconds.
- **Multi-host in one process** — Run a full cluster of virtual hosts with independent clocks, network partitions, latency, durable filesystems, and crash/restart semantics.

## Faultline vs. Microsoft Coyote

Both Faultline and [Microsoft Coyote](https://github.com/microsoft/coyote) use post-build IL rewriting to reproduce non-deterministic .NET bugs, but they solve different primary problems: Coyote focuses on **controlled concurrency testing (CCT)** for in-process threads, locks, and actors, whereas Faultline is a **deterministic simulation testing (DST)** framework for full distributed environments.

Reach for **Faultline** when you need:

- **First-class virtual time & clock drift** — Per-host `SimClock` (`Offset` / `DriftPpm`) where `DateTime.UtcNow`, `Stopwatch`, `TimeProvider`, `Task.Delay`, and timers advance instantaneously along a coherent timeline rather than ignoring delay durations.
- **Built-in virtual network, Kestrel & durable storage** — Transparent interception for `HttpClient` (HTTP/1.1 & HTTP/2 / gRPC), `Socket`, `TcpClient`/`TcpListener`, `UdpClient` multicast, `Faultline.AspNetCore` Kestrel, and `SimFileSystem` (`fsync`, crash loss, disk-full, torn writes) with generation-pinned `host.Crash()` / `Restart()`.
- **DST + PCT & DPOR in one engine** — Composable `SimChaosProfiles`, delta-debugging fault-schedule shrinking (`ShrinkFaultSchedule`), liveness/quiescence assertions, exhaustive per-await `SweepCancellation` / `SweepException`, plus CHESS bounded-preemption search with DPOR-style schedule-space reduction, Probabilistic Concurrency Testing (PCT, `s<seed>:pct<d>@<steps>`), and `Hybrid` search.
- **Modern `.NET 10` & `.NET 11` support** — Full `.NET 11` Runtime Async parity, zero production dependencies, and standard `dotnet test` integration.

See [Schedule Exploration, PCT & DST](https://github.com/bradwestness/Faultline/wiki/Schedule-Exploration-and-PCT) for when to reach for DST vs. bounded-preemption vs. PCT vs. Hybrid, and [Faultline vs. Microsoft Coyote](https://github.com/bradwestness/Faultline/wiki/Faultline-vs-Coyote) for the side-by-side comparison.

## Packages & Solution Structure

- `src/Faultline` — Core deterministic simulation runtime (`SimWorld`, `SimEngine`, `SimHost`, `SimClock`, `SimRandom`, `SimScheduler`, `SimNetwork`, `SimStream`, `SimUdpSocket`, `SimFileSystem`, `SimTrace`, and interception hooks). Zero third-party dependencies, `IsAotCompatible` / `IsTrimmable`.
- `src/Faultline.AspNetCore` — Kestrel virtual transport (`SimConnectionListenerFactory`, `AddFaultlineTransport`) for running ASP.NET Core servers over `SimNetwork` (`IsAotCompatible` / `IsTrimmable`).
- `src/Faultline.Rewriter` — MSBuild-integrated IL rewriter (`AsmResolver.DotNet`) with bundled `buildTransitive` targets (`FLW001` runtime-async mismatch check, `FLW003` AOT/trimming guard) to transparently redirect BCL time, randomness, scheduling, networking, and file I/O calls in test builds.
- `src/Faultline.Testing.Core` — Test-framework-agnostic multi-seed simulation runner (`SimRunner`, `SimChaosProfiles`, `SimFaultSchedule`, `SimSeeds`) with zero xUnit dependency (`IsAotCompatible` / `IsTrimmable`; works with xUnit v3, NUnit, MSTest, TUnit).
- `src/Faultline.Testing` — xUnit v2 integration (`[SimSeeds]` data attribute) re-exporting `Faultline.Testing.Core` via type forwards for seamless 1.x compatibility.
- `src/Faultline.Analyzers` — Roslyn analyzers (`FL0001`–`FL0012`) flagging non-deterministic escapes (`new Thread`, `Parallel.*`, `Thread.Sleep`, P/Invoke, `unsafe`, `GC.Collect`/finalizers, `ConfigureAwait(false)`), `.NET 11` runtime-async hazards (`RunContinuationsAsynchronously` on `TaskCompletionSource`/`ManualResetValueTaskSourceCore`, custom `[AsyncMethodBuilder]`, blocking sync-over-async inside `async` methods), and Native AOT / trimming conflicts (dynamic IL/loading, `PublishAot`/`PublishTrimmed` with active rewriting).
- `src/Faultline.Tool` — Global CLI tool (`dotnet tool install -g Faultline.Tool`) with `audit` (SARIF 2.1.0 + baselines + `--rules`), `inspect`, `rewrite`, `fuzz` (`--start auto`, `--fault-case`), and `replay`, plus a drop-in composite [GitHub Action](https://github.com/bradwestness/Faultline/wiki/GitHub-Action) (`action.yml`).
- `samples/` — End-to-end distributed-systems samples (`Faultline.Samples.LeaderElection`, `Faultline.Samples.WriteAheadLog`).
- `tests/Faultline.Tests` — Unit, determinism, IL-rewriting, network, filesystem, Kestrel transport, analyzer, CLI, and sample verification tests across `net10.0` and `net11.0` (with `.NET 11` Runtime Async).

## Capabilities

- **Deterministic discrete-event core** — `SimWorld`, `SimEngine`, `SimHost`, `SimClock` (`TimeProvider` with per-host `Offset` & `DriftPpm`), `Xoshiro256**` `SimRandom`, deterministic `TaskScheduler` + `SynchronizationContext`, `SimTrace`, deadlock/timeout detection, and liveness/bounded-progress assertions (`AssertProgressAsync`, `AssertProgressBeforeQuiescenceAsync`, `WaitForQuiescenceAsync`, `SimLivenessException`).
- **Transparent IL rewriting** — `Faultline.Rewriter` (`AsmResolver.DotNet`) + `buildTransitive` MSBuild integration for `DateTime`, `DateTimeOffset`, `Stopwatch` (static & instances), `Environment.TickCount`/`TickCount64`, `TimeProvider.System` & cached `TimeProvider` calls, `PeriodicTimer`, `System.Threading.Timer`, `Task.Delay` (including `Timeout.Infinite` & `TimeProvider`), `Task.WaitAsync` (all 10 overloads), `SemaphoreSlim.WaitAsync` (all 6 overloads) & `Release`, `CancellationTokenSource` constructor, `CancelAfter` & `CancelAsync`, `TaskCompletionSource` (`RunContinuationsAsynchronously`), `Task.Run`, `Task.Factory.StartNew`, `Task.ContinueWith`, `ThreadPool.QueueUserWorkItem` / `UnsafeQueueUserWorkItem`, `Parallel.ForEachAsync`, `ConfigureAwait(false)` (`Task`/`ValueTask`/`IAsyncEnumerable`/`IAsyncDisposable`), `ChannelReader.ReadAllAsync`, `Task.WhenEach`, `Random.Shared`, `new Random()`, `Guid.NewGuid()`, `Guid.CreateVersion7()`, `RandomNumberGenerator.Fill`/`GetBytes`, `HttpClient`, `SocketsHttpHandler`, `HttpClientHandler`, `Dns`, `TcpClient`, `TcpListener`, `UdpClient` (unicast & multicast), `Socket`, `System.IO.File`, `FileStream`, and opt-in synchronous preemption injection (`Sim.Yield()`) before `Interlocked`, `Volatile`, C# `volatile` fields, `Monitor`, and `System.Threading.Lock`.
- **Virtual network, Kestrel & durable storage** — In-memory `SimNetwork` (latency, jitter, packet drop, duplication, out-of-order datagrams, bandwidth throttling, symmetric/asymmetric partitions), FIFO `SimStream` & `SimListener`, `SimUdpSocket`, single-threaded `SimHttpMessageHandler` (HTTP/1.1 & multiplexed bidirectional HTTP/2 / gRPC streaming with HPACK & trailing headers), `Faultline.AspNetCore` Kestrel transport, host `Crash()` (TCP RST) / `Restart()`, and `SimFileSystem` (`fsync`, crash-loss, torn writes).
- **Testing, CLI & safety analyzers** — `SimRunner` (`Explore`/`ExploreWithSchedule`/`ExploreSchedules` with `BoundedPreemption` + DPOR reduction, `Pct`, and `Hybrid` strategies/`ExploreFaultMatrix` & `ReplayFaultMatrixCase` for systematic multi-host fault-matrix fuzzing with schedule-pinned shrinking/`Replay`/`ReplaySchedule`/`AssertDeterministic`/`SweepCancellation`/`SweepException`/`ShrinkFaultSchedule`/`FindShortestFailure`), `SimScheduleId` (`s<seed>:p...` and `s<seed>:pct<d>@<steps>`), `SimFaultMatrix`/`SimFaultCategories`/`SimFaultMatrixOptions`, `SimFaultSweepOptions`/`SimFaultSweepContext`, `SimFaultSchedule`, `SimChaosProfiles`, xUnit `[SimSeeds]`, `Faultline.Tool` (`audit`, `inspect [--uncovered]`, `rewrite`, `fuzz`, `replay --seed | --schedule`), and Roslyn analyzers `FL0001`–`FL0012`.

See the prioritized [Roadmap](https://github.com/bradwestness/Faultline/blob/main/ROADMAP.md) for what's coming **Now / Next / Later**, and [CHANGELOG.md](https://github.com/bradwestness/Faultline/blob/main/CHANGELOG.md) for shipped history.

## Try the CLI in 10 Seconds

Audit any C# codebase for determinism escapes without modifying a single `.csproj`, inspect IL rewrite targets, fuzz across hundreds of seeds, or replay a failing seed with tracing enabled:

```bash
# Install the global CLI tool
dotnet tool install -g Faultline.Tool

# Scan any repo for non-deterministic escapes & AOT/runtime-async hazards (FL0001–FL0011) with SARIF + baseline
dotnet fl audit ./src --sarif faultline.sarif
dotnet fl audit ./src --baseline .faultline/baseline.sarif --rules FL0001,FL0003,FL0010

# Inspect a compiled assembly for interceptable BCL calls (and any uncovered escape candidates)
dotnet fl inspect ./bin/Release/net10.0/MyService.dll --uncovered

# Fuzz a simulation test project across 200 deterministic seeds (or --start auto for nightly CI)
dotnet fl fuzz ./tests/MyApp.Tests/MyApp.Tests.csproj --seeds 200 --start auto

# Replay a specific failing seed, schedule, or fault-matrix case with full trace logging enabled
dotnet fl replay ./tests/MyApp.Tests/MyApp.Tests.csproj --seed 481516 --filter RaftElectionTests
dotnet fl replay ./tests/MyApp.Tests/MyApp.Tests.csproj --schedule s42:pct3@120 --fault-case isolate:n2 --filter PoolRaceTests
```

Or drop the zero-config [GitHub Action](https://github.com/bradwestness/Faultline/wiki/GitHub-Action) (`uses: bradwestness/Faultline@main`) into any workflow for Code Scanning SARIF uploads, PR triage summaries, and nightly fuzzing with automatic traced replay.

## Quick Example

```csharp
using Faultline;

var world = new SimWorld(new SimWorldOptions { Seed = 42 });

world.Run(async sim =>
{
    var api = sim.AddHost("api", async host =>
    {
        using var listener = host.Listen(80);
        await MyServer.ServeAsync(listener, host.ShutdownToken);
    }, clockOffset: TimeSpan.FromSeconds(4), clockDriftPpm: +100);

    sim.AddHost("caller", async _ =>
    {
        // Unmodified code using HttpClient, DateTime.UtcNow, Task.Delay, Random.Shared, File.*
        var ok = await MyClient.FetchAsync("http://api/ping");

        sim.Network.Partition("caller", "api");
        await sim.DelayAsync(TimeSpan.FromMinutes(5)); // runs in microseconds
        sim.Network.HealAll();
    });

    await sim.DelayAsync(TimeSpan.FromMinutes(15));
});
```

## Building & Testing

```bash
dotnet test
```
