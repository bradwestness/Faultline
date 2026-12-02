<p align="center">
  <img src="https://raw.githubusercontent.com/bradwestness/Faultline/main/assets/logo.png" alt="Faultline Logo" width="128" />
</p>

<h1 align="center">Faultline</h1>

<p align="center">
  <strong>Deterministic simulation testing (DST) for .NET 10 &amp; .NET 11</strong><br />
  <em>&ldquo;They tell me the fault line runs right through here.&rdquo;</em><br />
  <a href="https://faultline.westness.cc">Website</a> &middot;
  <a href="https://faultline.westness.cc/api/">API Docs</a> &middot;
  <a href="https://github.com/bradwestness/Faultline/wiki">Wiki</a> &middot;
  <a href="https://github.com/bradwestness/Faultline/blob/main/ROADMAP.md">Roadmap</a> &middot;
  <a href="https://github.com/bradwestness/Faultline/blob/main/CHANGELOG.md">Changelog</a>
</p>

You don't know when a partition, clock skew, or crash will hit in production—you just know it's gonna be. Inspired by Rust's [MadSim](https://github.com/madsim-rs/madsim) and FoundationDB's simulation engine, Faultline runs concurrent and distributed C# `async`/`await` systems inside a **single-threaded, seed-driven discrete-event simulator**—giving you virtual time, deterministic task interleaving, simulated networks, durable storage crash faults, and exact seed-based bug replay.

## Goals

- **Zero production footprint** — Production projects never reference Faultline; IL interception runs only in test builds.
- **Bit-for-bit deterministic replay** — Every failure prints a `ulong` seed that reproduces the exact same interleaving, timestamps, and random numbers on any machine.
- **Fast virtual time** — Multi-minute timeouts, clock drift, and election intervals execute in microseconds.
- **Multi-host in one process** — Run a full cluster of virtual hosts with independent clocks, network partitions, latency, durable filesystems, and crash/restart semantics.

## Packages & Solution Structure

- `src/Faultline` — Core deterministic simulation runtime (`SimWorld`, `SimEngine`, `SimHost`, `SimClock`, `SimRandom`, `SimScheduler`, `SimNetwork`, `SimStream`, `SimUdpSocket`, `SimFileSystem`, `SimTrace`, and interception hooks). Zero third-party dependencies.
- `src/Faultline.AspNetCore` — Kestrel virtual transport (`SimConnectionListenerFactory`, `AddFaultlineTransport`) for running ASP.NET Core servers over `SimNetwork`.
- `src/Faultline.Rewriter` — MSBuild-integrated IL rewriter (`AsmResolver.DotNet`) with bundled `buildTransitive` targets to transparently redirect BCL time, randomness, scheduling, networking, and file I/O calls in test builds.
- `src/Faultline.Testing` — Multi-seed simulation runner (`SimRunner`) and xUnit `[SimSeeds]` data attribute.
- `src/Faultline.Analyzers` — Roslyn analyzers (`FL0001`–`FL0007`) flagging non-deterministic escapes (`new Thread`, `Parallel.*`, `Thread.Sleep`, P/Invoke, `unsafe`, `GC.Collect`/finalizers, `ConfigureAwait(false)`).
- `src/Faultline.Tool` — Global CLI tool (`dotnet tool install -g Faultline.Tool`) with `audit`, `inspect`, and `rewrite`.
- `samples/` — End-to-end distributed-systems samples (`Faultline.Samples.LeaderElection`, `Faultline.Samples.WriteAheadLog`).
- `tests/Faultline.Tests` — Unit, determinism, IL-rewriting, network, filesystem, Kestrel transport, analyzer, CLI, and sample verification tests across `net10.0` and `net11.0` (with `.NET 11` Runtime Async).

## Capabilities

- **Deterministic discrete-event core** — `SimWorld`, `SimEngine`, `SimHost`, `SimClock` (`TimeProvider` with per-host `Offset` & `DriftPpm`), `Xoshiro256**` `SimRandom`, deterministic `TaskScheduler` + `SynchronizationContext`, `SimTrace`, and deadlock/timeout detection.
- **Transparent IL rewriting** — `Faultline.Rewriter` (`AsmResolver.DotNet`) + `buildTransitive` MSBuild integration for `DateTime`, `DateTimeOffset`, `Stopwatch`, `Environment.TickCount`/`TickCount64`, `TimeProvider.System`, `PeriodicTimer`, `Task.Delay`, `CancellationTokenSource` constructor & `CancelAfter`, `Task.Run`, `ThreadPool.QueueUserWorkItem`, `Random.Shared`, `new Random()`, `Guid.NewGuid()`, `Guid.CreateVersion7()`, `RandomNumberGenerator.Fill`/`GetBytes`, `HttpClient`, `SocketsHttpHandler`, and `System.IO.File`.
- **Virtual network, Kestrel & durable storage** — In-memory `SimNetwork` (latency, jitter, packet drop, duplication, out-of-order datagrams, bandwidth throttling, symmetric/asymmetric partitions), FIFO `SimStream` & `SimListener`, `SimUdpSocket`, single-threaded `SimHttpMessageHandler`, `Faultline.AspNetCore` Kestrel transport, host `Crash()` (TCP RST) / `Restart()`, and `SimFileSystem` (`fsync`, crash-loss, torn writes).
- **Testing, CLI & safety analyzers** — `SimRunner` (`Explore`/`Replay`/`AssertDeterministic`), xUnit `[SimSeeds]`, `Faultline.Tool` (`audit`, `inspect`, `rewrite`), and Roslyn analyzers `FL0001`–`FL0007`.

See the prioritized [Roadmap](https://github.com/bradwestness/Faultline/blob/main/ROADMAP.md) for what's coming **Now / Next / Later**, and [CHANGELOG.md](https://github.com/bradwestness/Faultline/blob/main/CHANGELOG.md) for shipped history.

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
