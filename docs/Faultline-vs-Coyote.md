# Faultline vs. Microsoft Coyote

If you have tested concurrent C# code before, the first question you will probably ask is: **how is Faultline different from [Microsoft Coyote](https://github.com/microsoft/coyote), and when should I use Faultline instead?**

Both projects use post-build IL rewriting to make non-deterministic .NET bugs reproducible, but they come from **different lineages** and solve **different primary problems**:

- **Microsoft Coyote** is a **Controlled Concurrency Testing (CCT)** framework evolved from Microsoft Research's P#. It focuses on systematically interleaving in-process threads, locks, tasks, and optional `Microsoft.Coyote.Actors` state machines to uncover race conditions and deadlocks.
- **Faultline** is a **Deterministic Simulation Testing (DST)** framework inspired by FoundationDB and Rust's [MadSim](https://github.com/madsim-rs/madsim). It simulates an entire **distributed environment**—multiple virtual hosts, independent skewed and drifting clocks, virtual TCP/UDP/HTTP/Kestrel networks, durable storage crash faults, and host crash/restart lifecycles—inside a single-threaded discrete-event loop driven by a `ulong` seed.

## At a Glance

| Dimension | Faultline (DST) | Microsoft Coyote (CCT) |
|---|---|---|
| **Primary focus** | Distributed systems & full-environment simulation (clusters, partitions, clock drift, storage crash recovery, time-sensitive `async` workflows) | In-process concurrency testing (thread/task races, lock deadlocks, actor/state-machine verification) |
| **Execution model** | **Single-threaded discrete-event loop** (`SimEngine` + `SimSynchronizationContext` + `SimTaskScheduler`) with opt-in `Sim.Yield()` preemption injection | **Controlled multi-threaded orchestration** (serializes real OS threads one at a time) + `Task` / Actor runtime |
| **Time & clocks** | **First-class virtual time** (`SimClock` / `TimeProvider` with per-host `Offset` & `DriftPpm`); `DateTime`, `Stopwatch`, `Task.Delay`, `PeriodicTimer`, `System.Threading.Timer`, `Task.WaitAsync`, and `CancelAfter` advance instantaneously along a coherent timeline | **Logical / ignored durations**; `Task.Delay` durations are ignored and treated as nondeterministic scheduling points rather than advancing a multi-host virtual clock |
| **Network & HTTP** | **Built-in virtual stack** via transparent IL interception: `SimNetwork` (latency, jitter, drop, dup, reorder, bandwidth, symmetric/asymmetric partitions), `TcpClient`/`TcpListener`/`Socket`, `UdpClient` (unicast & multicast), `HttpClient`/`SocketsHttpHandler`/`HttpClientHandler` (HTTP/1.1 & bidirectional HTTP/2 / gRPC), and Kestrel (`Faultline.AspNetCore`) | **Bring-your-own abstractions**; no built-in virtual TCP/UDP/HTTP/Kestrel network stack |
| **Storage & crash recovery** | **Built-in `SimFileSystem`** intercepting `File.*` & `FileStream` with buffered vs. `fsync`, crash-loss, torn writes, disk-full, and latency faults, plus generation-pinned `host.Crash()` / `Restart()` | **Bring-your-own abstractions**; no built-in crash-recoverable virtual filesystem |
| **Fault injection & schedule search** | Bounded-preemption search, PCT priority-change scheduling, DPOR + sleep-set reduction, adaptive Hybrid portfolio, composable `SimChaosProfiles`, delta-debugging shrinking (`ShrinkFaultSchedule`), liveness/quiescence assertions, and exhaustive per-await `SweepCancellation` / `SweepException` | Schedule-space search (PCT, Q-learning, prioritization, portfolio), nondeterministic choices, and actor liveness monitors |
| **Production footprint** | **Zero production dependency** (`AsmResolver.DotNet` MSBuild `buildTransitive` rewriting in test builds only) | Binary rewriting (`coyote rewrite`, Mono.Cecil) keeps task-based code unmodified; the Actor/StateMachine model requires authoring against `Microsoft.Coyote.Actors` |
| **Test runner & .NET targets** | Standard `dotnet test` (xUnit v2/v3, NUnit, MSTest, TUnit) + `dotnet fl` CLI; built for **.NET 10 & .NET 11** (including `.NET 11` Runtime Async `runtime-async=on`) | `coyote test` CLI / `TestingEngine`; upstream `microsoft/coyote` historically targets up to **.NET 8** (newer TFMs rely on community forks) |

## What Differentiates Faultline

### 1. First-Class Virtual Time & Per-Host Clock Drift

In **Faultline**, time is a simulated physical dimension. Each `SimHost` has its own `SimClock` with configurable `Offset` and `DriftPpm`. When unmodified code awaits `Task.Delay(TimeSpan.FromSeconds(30))`, reads `DateTime.UtcNow`, measures latency with `Stopwatch`, runs a `PeriodicTimer`, or races `Task.WaitAsync(timeout)`, Faultline advances its discrete-event priority queue instantaneously in virtual time. A 2-day cache expiration test or a 15-minute Raft election-timeout storm under +200 ppm clock drift executes in milliseconds with bit-for-bit reproducible timestamps.

In **Coyote**, `Task.Delay` durations are ignored and treated purely as scheduling points, and `DateTime`/`Stopwatch` are treated as uncontrolled non-determinism rather than per-host drifting clocks.

### 2. Built-In Virtual Network, Kestrel & Crash-Recoverable Storage

**Faultline** lets you drop real, unmodified networked and storage-backed .NET services straight into a multi-host cluster without introducing mock interfaces in production code. `Faultline.Rewriter` transparently intercepts `HttpClient`, `SocketsHttpHandler`, `HttpClientHandler`, `Socket`, `TcpClient`, `TcpListener`, `UdpClient` (including multicast), `Dns`, `File.*`, `FileStream`, `Random`, and `Guid`, and `Faultline.AspNetCore` runs real Kestrel servers directly over `SimNetwork`.

Crashing a host (`host.Crash()`) increments its lifecycle generation, immediately drops all queued continuations and pending timers for that host, closes sockets with TCP RST, and discards unflushed `SimFileSystem` writes—modeling real partial failures out of the box.

### 3. DST-Native Chaos Profiles, Shrinking & Per-Await Fault Sweeps

Beyond seeded interleaving and schedule exploration (`SimRunner.ExploreSchedules` supporting bounded-preemption search, PCT priority-change scheduling, DPOR + sleep-set reduction, and adaptive Hybrid search), Faultline ships testing primitives built specifically for distributed and resilient async code:

- **Composable chaos (`SimChaosProfiles` / `SimFaultSchedule`)** for rolling restarts, asymmetric split-brain partitions, clock-skew storms, disk-full bursts, and `fsync` stalls.
- **Automatic fault-schedule shrinking (`SimRunner.ShrinkFaultSchedule`)** using delta debugging (`ddmin`) to boil a noisy multi-host failure down to the smallest reproducing fault timeline.
- **Exhaustive per-await sweeps (`SimRunner.SweepCancellation` / `SimRunner.SweepException`)** that inject cancellation or exceptions at every single `await` point `N = 1..M` to expose leaked locks, undisposed leases, and unobserved host faults.
- **Liveness & quiescence assertions (`AssertProgressAsync` / `WaitForQuiescenceAsync`)** that catch lost wakeups and stalled state machines even when background heartbeat timers remain active.

### 4. Modern `.NET 10` & `.NET 11` Runtime Support Inside Standard `dotnet test`

Faultline multi-targets **`net10.0`** and **`net11.0`**—including full parity with `.NET 11` **Runtime Async** (`runtime-async=on`) and first-class `TimeProvider` and `Guid.CreateVersion7()` interception. Tests run directly under standard `dotnet test` across xUnit v2/v3, NUnit, MSTest, or TUnit (`Faultline.Testing.Core`), with zero third-party runtime dependencies in `Faultline` and zero references required in production projects.

## When to Reach for Faultline Instead

Reach for **Faultline** whenever:

- **Your bugs live at the intersection of concurrency, time, networks, or storage** — consensus/leader election, distributed caches (TTL, eager refresh, stampede protection, backplanes), retry/circuit-breaker pipelines, HTTP/2 & gRPC or Kestrel services, UDP gossip, or write-ahead logs.
- **Real virtual time and failure modes matter** — clock skew/drift, asymmetric network partitions, packet loss/reordering, TCP resets on host crash, disk-full bursts, or missing `fsync` / torn writes.
- **You want unmodified BCL I/O and time code** (`HttpClient`, `Socket`, `FileStream`, `TimeProvider`, `DateTime.UtcNow`, `Task.Delay`) to run deterministically with zero production dependencies and standard `dotnet test` integration.
- **You want exhaustive cleanup verification and minimal repros** via `SweepCancellation`, `SweepException`, `ShrinkFaultSchedule`, and single-seed replay.
- **You are building on `.NET 10` or `.NET 11`** (including Runtime Async) and want an actively maintained, zero-dependency core simulator.

*(By contrast, Faultline intentionally targets cooperative `async`/`await` code rather than orchestrating blocking OS threads like `new Thread` or heavy `Monitor.Wait`/`Pulse` contention—which Faultline's Roslyn analyzers `FL0001`–`FL0004` flag—and does not impose an actor framework.)*
