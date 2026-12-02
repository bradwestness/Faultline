<p align="center">
  <img src="https://raw.githubusercontent.com/bradwestness/Faultline/main/assets/logo.png" alt="Faultline Logo" width="128" />
</p>

<h1 align="center">Faultline</h1>

<p align="center">
  <strong>Deterministic simulation testing (DST) for .NET</strong><br />
  <em>&ldquo;They tell me the fault line runs right through here.&rdquo;</em><br />
  <a href="https://faultline.westness.cc">Website</a> &middot;
  <a href="https://github.com/bradwestness/Faultline/wiki">Wiki</a> &middot;
  <a href="https://github.com/bradwestness/Faultline/blob/main/ROADMAP.md">Roadmap</a> &middot;
  <a href="https://github.com/bradwestness/Faultline/blob/main/CHANGELOG.md">Changelog</a>
</p>

You don't know when a partition, clock skew, or crash will hit in production—you just know it's gonna be. Inspired by Rust's [MadSim](https://github.com/madsim-rs/madsim) and FoundationDB's simulation engine, Faultline runs concurrent and distributed C# `async`/`await` systems inside a **single-threaded, seed-driven discrete-event simulator**—giving you virtual time, deterministic task interleaving, simulated networks, fault injection, and exact seed-based bug replay.

## Goals

- **Zero production footprint** — Production projects never reference Faultline; interception happens in test builds.
- **Bit-for-bit deterministic replay** — Every failure prints a `ulong` seed that reproduces the exact same interleaving, timestamps, and random numbers on any machine.
- **Fast virtual time** — Multi-minute timeouts and election intervals execute in microseconds.
- **Multi-host in one process** — Run a full cluster of virtual hosts with independent clocks, network partitions, latency, and crash/restart semantics.

## Solution Structure

- `src/Faultline` — Core deterministic simulation runtime (`SimWorld`, `SimEngine`, `SimHost`, `SimClock`, `SimRandom`, `SimScheduler`, `SimNetwork`, `SimFileSystem`, `SimTrace`, and interception hooks).
- `src/Faultline.Rewriter` — MSBuild-integrated IL rewriter (`AsmResolver`) to transparently redirect BCL time, randomness, scheduling, and networking calls in test builds.
- `src/Faultline.Testing` — Multi-seed simulation runner (`SimRunner`) and xUnit `[SimSeeds]` data attribute.
- `src/Faultline.Analyzers` — Roslyn analyzers (`FL0001`–`FL0004`) flagging non-deterministic escapes (`new Thread`, `Parallel.*`, `Thread.Sleep`, P/Invoke).
- `src/Faultline.Tool` — Global CLI tool (`dotnet tool install -g Faultline.Tool`) with `audit`, `inspect`, and `rewrite`.
- `samples/` — End-to-end distributed-systems samples (`Faultline.Samples.LeaderElection`, `Faultline.Samples.WriteAheadLog`).
- `tests/Faultline.Tests` — Unit, determinism, IL-rewriting, network, filesystem, analyzer, and sample verification tests.

## Capabilities

- **Deterministic discrete-event core** — `SimWorld`, `SimEngine`, `SimHost`, `SimClock` (`TimeProvider`), `Xoshiro256**` `SimRandom`, deterministic `TaskScheduler` + `SynchronizationContext`, `SimTrace`, and deadlock/timeout detection.
- **Transparent IL rewriting** — `Faultline.Rewriter` (`AsmResolver.DotNet`) + MSBuild `AfterBuild` integration for `DateTime`, `DateTimeOffset`, `Stopwatch`, `Environment.TickCount64`, `TimeProvider.System`, `Task.Delay`, `Task.Run`, `ThreadPool.QueueUserWorkItem`, `CancellationTokenSource.CancelAfter`, `Random.Shared`, `new Random()`, `Guid.NewGuid()`, `Guid.CreateVersion7()`, `HttpClient`, and `SocketsHttpHandler`.
- **Virtual network & durable storage** — In-memory `SimNetwork` (latency, jitter, packet drop, symmetric/asymmetric partitions), FIFO `SimStream` & `SimListener`, single-threaded `SimHttpMessageHandler`, host `Crash()` (TCP RST) / `Restart()`, and `SimFileSystem` (`fsync`, crash-loss, torn writes).
- **Testing & safety analyzers** — `SimRunner` (`Explore`/`Replay`/`AssertDeterministic`), xUnit `[SimSeeds]`, and Roslyn analyzers `FL0001`–`FL0004`.

See the prioritized [Roadmap](https://github.com/bradwestness/Faultline/blob/main/ROADMAP.md) for what's coming **Now / Next / Later**, and [CHANGELOG.md](https://github.com/bradwestness/Faultline/blob/main/CHANGELOG.md) for shipped history.

## Quick Example (Milestone 1)

```csharp
using Faultline;

var world = new SimWorld(new SimWorldOptions { Seed = 42 });

world.Run(async sim =>
{
    var hostA = sim.AddHost("node-a", async host =>
    {
        await host.DelayAsync(TimeSpan.FromSeconds(5));
        // Runs in virtual time with deterministic host.Clock and host.Random
    });

    await sim.DelayAsync(TimeSpan.FromSeconds(10));
});
```

## Building & Testing

```bash
dotnet test
```
