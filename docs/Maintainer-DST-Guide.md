# Maintainer's Guide to Deterministic Simulation Testing (DST)

This guide walks open-source .NET library authors and maintainers through running a **zero-touch deterministic simulation testing (DST)** sweep against their own repository using Faultline—without adding a runtime dependency on Faultline, modifying production code, or introducing `#if TEST` hacks.

The workflow below is the exact process used across Faultline's [[OSS Determinism Sweep|OSS-Determinism-Sweep]] case studies (FusionCache, Azure Cosmos DB SDK, Confluent Kafka .NET SDK, Azure Service Bus SDK, and Npgsql), where real race conditions, timeout overflows, lost wakeups, protocol desyncs, and cancellation leaks consistently surface in **milliseconds**.

---

## Overview: The 5-Stage Workflow

1. **Static Audit & Interception Recon** — Scan source and compiled assemblies to see what Faultline intercepts and spot hard non-determinism escapes up front.
2. **High-Risk Subsystem Scouting** — Rank the stateful async, concurrency, pooling, timer, and transport code most likely to hide subtle bugs.
3. **Out-of-Tree DST Harness** — Create a throwaway (or dedicated test) project that references your unmodified library, rewrites its IL post-build, and proves deterministic replay with a smoke test.
4. **Adversarial Probes** — Run targeted virtual-time replays, CHESS bounded-preemption schedule exploration (`ExploreSchedules`), cancellation sweeps, and exception sweeps.
5. **Root-Cause Verification & Upstream Fix** — Verify every hit against real BCL semantics and existing unit tests, then distill it into a minimal, Faultline-free regression test that fails without the fix and passes with it.

---

## Stage 1: Static Audit & Interception Recon

Install `Faultline.Tool` and run `dotnet fl audit` against `src/` plus `dotnet fl inspect` against your compiled `Release` DLL (see [[CLI Tool|CLI-Tool]] for full flags and [[Analyzers|Analyzers]] for rule definitions):

```bash
dotnet tool install -g Faultline.Tool
dotnet fl audit src/MyLibrary --format json > fl-audit.json
dotnet build src/MyLibrary/MyLibrary.csproj -c Release
dotnet fl inspect src/MyLibrary/bin/Release/net10.0/MyLibrary.dll
```

What to check in the output:
- **Hard non-determinism escapes (`FL0001`–`FL0004`, `FL0006`):** `new Thread`, `Parallel.*`, `Thread.Sleep`, P/Invoke, and finalizers bypass the single-threaded simulator; note them before probing those code paths. (`FL0007` `ConfigureAwait(false)` is handled automatically by `Faultline.Rewriter`.)
- **Unintercepted BCL calls:** Compare `fl inspect`'s intercepted call sites against your library's actual clock, timer, PRNG, HTTP, and socket usages. If a library caches `new Random(seed)` in a `[ThreadStatic]` field, enable `<FaultlineRewriteSeededRandom>true</FaultlineRewriteSeededRandom>`.
- **Optional static pre-pass:** Running [Ferrous's Maintainer Hardening Guide](https://github.com/bradwestness/Ferrous/wiki/Maintainer-Hardening-Guide) (`dotnet fe check --warn-only --sarif`) first quickly surfaces suspect `Dispose()` orderings, leaked handles, and dropped `CancellationToken`s to feed directly into Stage 2.

---

## Stage 2: Scout High-Risk Subsystems

Don't test CRUD helpers or pure data mappers. Focus on the **8 bug classes** that repeatedly break under deterministic interleaving and virtual time:

| Bug Class | Where to Look / What to Grep | Classic Failure Mode |
|---|---|---|
| **1. Lifecycle & Disposal Races** | `Dispose()` / `DisposeAsync()` disposing `SemaphoreSlim`, `CancellationTokenSource`, or `Timer` | `finally { _sem.Release(); }` or in-flight `Task.Run` reading `_cts.Token` throws `ObjectDisposedException` when `Dispose()` runs mid-`await`. |
| **2. Lost Wakeups & Single-Flight Races** | `TaskCompletionSource`, `ConcurrentDictionary.GetOrAdd`, custom caches/queues | Resetting a `TaskCompletionSource` after `IsEmpty` without re-checking; unconditional `TryRemove(key, out _)` in a `catch` block evicting a healthy retry. |
| **3. Timeout & Clock Arithmetic** | `CancelAfter(deadline - DateTimeOffset.UtcNow)`, `Math.Max(timeout, 0)`, `(int)ticks`, `timeout == 0` | `DateTimeOffset.MaxValue` overflows `CancellationTokenSource`'s `49.71`-day `MaxSupportedTimeout`; clamping remaining timeout to `0` turns `Socket.ReceiveTimeout` into *infinite*; `if (timeout > 0)` ignores `0` ("infinite"). |
| **4. Dropped `CancellationToken`s** | `Task.Delay(`, `WaitAsync()`, helper methods calling `GetTokenAsync(..., CancellationToken.None)` | Backoff delays, semaphore waits, or auth token fetches ignore the caller's token and hang past cancellation. |
| **5. Wire-Protocol Desync** | Custom TCP/AMQP/Postgres/Redis framing, keepalive loops, `catch` blocks on reads | Throwing on an unexpected frame or timeout without breaking/poisoning the connection, returning a desynchronized socket to the pool. |
| **6. Shared Mutable State** | Singleton/pooled serializers, retry policies, failover trackers, caches | Mutable instance field written outside a lock or across concurrent topics/callers corrupts state or drops increments. |
| **7. Background Timers & `async void`** | `new Timer(cb, this, ...)`, `async void` timer callbacks, periodic refresh loops | `Timer` never disposed in `Dispose()` (pinning the object in the global `TimerQueue`); `async void` continuation outliving `Timer.DisposeAsync()`. |
| **8. Shutdown & Backpressure Hangs** | Batchers, timer wheels, channel writers, `Drain()`/`CloseAsync()` | Canceling a flush timer on `Dispose()` without failing buffered callers' `TaskCompletionSource`s—awaited calls hang forever. |

### Pick the Cleanest Virtual I/O Seam

Before writing the harness, identify how your library performs I/O:

- **HTTP-based SDKs** (REST, Cosmos Gateway, Schema Registry, Azure Admin APIs): Inject a fake `HttpMessageHandler` (or let Faultline's `SocketsHttpHandler` / `HttpClient` hooks route requests over `SimNetwork` to an in-process stub). Use `await Task.Delay(...)` inside the fake handler to simulate slow responses, 429s, 503s, or stalls in virtual time.
- **Raw `Socket` / `NetworkStream` / `TcpClient` drivers** (PostgreSQL, Redis, AMQP, custom RPC): Listen on a virtual `SimHost` (`host.Listen(port)`) and write a compact in-memory wire-protocol responder (100–200 lines is usually enough for handshake + query/command + keepalive + fault injection). Faultline intercepts `Dns`, `Socket`, `Socket` options, `NetworkStream`, and `TcpClient` so zero real OS sockets are opened.
- **Pure in-memory concurrency/caching/resilience libraries**: Invoke the types directly inside `SimRunner` with zero transport glue.

---

## Stage 3: Build an Out-of-Tree DST Harness

Create a separate test project outside your repository (e.g., `/tmp/my-dst-harness/`) so your repo stays completely untouched during exploration.

### 3.1 Minimal Harness `.csproj`

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <IsPackable>false</IsPackable>

    <!-- Enable Faultline IL rewriting on the test output directory -->
    <FaultlineRewriteEnabled>true</FaultlineRewriteEnabled>
    <!-- Inject deterministic preemption points (including post-unlock yields) -->
    <FaultlineInjectPreemptionPoints>true</FaultlineInjectPreemptionPoints>
    <!-- Route new Random(int) through the simulation PRNG -->
    <FaultlineRewriteSeededRandom>true</FaultlineRewriteSeededRandom>
    <!-- Rewrite both the harness and your unmodified library DLL -->
    <FaultlineRewriteAssemblies>MyDstHarness.dll;MyLibrary.dll</FaultlineRewriteAssemblies>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Faultline" Version="1.8.0" />
    <PackageReference Include="Faultline.Testing" Version="1.8.0" />
    <PackageReference Include="Faultline.Rewriter" Version="1.8.0" PrivateAssets="all" />
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
    <PackageReference Include="xunit" Version="2.9.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />
  </ItemGroup>

  <ItemGroup>
    <!-- Point directly at your unmodified library project -->
    <ProjectReference Include="/path/to/repo/src/MyLibrary/MyLibrary.csproj" />
  </ItemGroup>
</Project>
```

> **Rewriting gotcha:** If a specific internal type (such as a low-level unmanaged interop wrapper or `ref struct` helper) should not receive preemption yields, exclude it with `<FaultlineExcludeTypes>MyLibrary.Internal.NativeWrapper</FaultlineExcludeTypes>` rather than disabling preemption globally.

### 3.2 Start with a Determinism Smoke Test

Before hunting bugs, prove your harness and virtual server are **100% deterministic** using `SimRunner.AssertDeterministic`:

```csharp
[Fact]
public void Smoke_EndToEnd_IsDeterministic()
{
    var result = SimRunner.AssertDeterministic(
        seed: 42,
        runs: 3,
        scenario: async sim =>
        {
            var serverHost = sim.AddHost("server");
            var clientHost = sim.AddHost("client");
            using var srvCts = new CancellationTokenSource();
            _ = serverHost.RunTaskAsync(() => fakeServer.RunAsync(serverHost, 5432, srvCts.Token));

            var output = await clientHost.RunTaskAsync(async () =>
            {
                // Run a normal open -> request -> reuse -> close flow
                return await RunHappyPathAsync();
            });

            srvCts.Cancel();
            // Including sim.CurrentTime.Ticks catches hidden real-clock or PRNG leaks!
            return (output, sim.CurrentTime.Ticks);
        },
        baseOptions: new SimWorldOptions { MaxSimDuration = TimeSpan.FromMinutes(1) });

    Assert.Equal(expected, result.output);
}
```

If `AssertDeterministic` fails on run 2 or 3, fix the leak first (usually a static cache holding state across runs, a `[ThreadStatic]` `new Random(int)`, or an unintercepted clock/I/O call).

---

## Stage 4: Run Targeted Adversarial Probes

Match the Faultline runner mode to the bug class you're probing:

| Target Bug Class | Faultline API | Why It Works |
|---|---|---|
| **Timeout math, keepalives, retries, dropped `CancellationToken`, protocol errors** | `SimRunner.Replay(seed, ...)` | Virtual time lets a 60-second idle timeout or 49-day `CancelAfter` test finish in `< 5 ms`. Measure `sim.CurrentTime - start` directly to prove cancellation overshoot! |
| **Concurrent `Dispose()` races, lost wakeups, check-then-act, use-after-unlock** | `SimRunner.ExploreSchedules(..., new SimScheduleExplorationOptions { MaxPreemptions = 1 or 2, MaxSchedules = 50 })` | CHESS iterative preemption-bounded search explores distinct task interleavings (including right after `Monitor.Exit` / `SemaphoreSlim.Release`) and outputs the exact `Schedule=s1:p1@5=1` minimal counterexample. |
| **Cancellation mid-operation** | `SimRunner.SweepCancellation(seed, scenario, verifyCleanup)` | Automatically cancels `ct` at every `await` point `N = 1, 2, ...` and verifies no deadlocks, leaked locks, or stranded state remain. |
| **Transient I/O faults mid-operation** | `SimRunner.SweepException(seed, scenario, factory, verifyCleanup)` | Injects an exception at every `await` point to catch poisoned pools, leaked buffers, or skipped cleanup. |
| **Multi-worker / failover / chaos stress** | `SimRunner.Explore(seeds: 1..100, ...)` | Runs randomized latencies, partitions, crashes, and concurrent callers across 100 deterministic seeds in a few seconds. |

### Example: Catching a `Dispose()` Race in `< 10 ms`

```csharp
[Fact]
public void Probe_DisposeVsInFlightOperation_ExploreSchedules()
{
    SimRunner.ExploreSchedules(
        scenario: async sim =>
        {
            var host = sim.AddHost("client");
            await host.RunTaskAsync(async () =>
            {
                var client = CreateClientWithSlowTransport(delay: TimeSpan.FromSeconds(5));
                var opTask = client.ExecuteAsync();
                var disposeTask = Task.Run(() => client.Dispose());

                await Task.WhenAll(
                    opTask.ContinueWith(_ => { }), // or assert clean cancellation, never ObjectDisposedException
                    disposeTask);
            });
        },
        options: new SimScheduleExplorationOptions { MaxPreemptions = 2, MaxSchedules = 50 });
}
```

When Faultline finds a failing interleaving, it throws `SimScheduleFailureException` with the exact reproduction token:

```text
Faultline schedule exploration failed on Schedule=s1:p1@5=1 (Explored=12, Steps=12).
Reproduce with: SimRunner.ReplaySchedule("s1:p1@5=1", ...)
Failure: ObjectDisposedException: The CancellationTokenSource has been disposed.
```

You can then pin that exact schedule with `SimRunner.ReplaySchedule("s1:p1@5=1", ...)` while debugging the root cause.

### Example: Proving a Dropped `CancellationToken` with Virtual Time

```csharp
[Fact]
public void Probe_RetryBackoffHonorsCancellationToken()
{
    SimRunner.Replay(
        seed: 1,
        scenario: async sim =>
        {
            var start = sim.CurrentTime;
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => client.SendWithRetryAsync(cts.Token));

            var elapsed = sim.CurrentTime - start;
            // If retry backoff forgot to pass cts.Token to Task.Delay(1000), elapsed will be ~1000ms instead of ~50ms!
            Assert.True(elapsed < TimeSpan.FromMilliseconds(200),
                $"Cancellation overshot by {elapsed.TotalMilliseconds}ms");
        });
}
```

---

## Stage 5: Verify Confirmed Bugs & Distill Clean Fixes

Before opening an issue or PR (or committing a fix to your own repo), run every probe failure through this **5-point verification checklist**:

1. **Trace the exact root cause in production code (`file:line`).**
   Never file a bug from a symptom alone. Confirm why the interleaving or boundary value causes the failure line by line.
2. **Check existing unit tests for intentional design.**
   Run the repository's existing test fixture for the class you touched. More than once, a "suspicious" behavior turns out to be explicitly asserted by an existing test (for example, `ServiceBusRetryPolicyTests.ResetsServerBusyAfterCancellation` intentionally ties shared `ServerBusy` reset to caller cancellation).
3. **Rule out simulator artifacts / verify real BCL parity.**
   Double-check any boundary exception against the real .NET runtime outside Faultline (for example, `Timer.Change` after `Dispose()` returns `false` in .NET 8+, whereas `CancellationTokenSource.CancelAfter` throws `ArgumentOutOfRangeException` above `0xfffffffe` ms).
4. **Write a minimal, Faultline-free regression test and verify fail-without-fix / pass-with-fix.**
   Convert the Faultline finding into a fast, deterministic test in the library's **own** test suite (using `TaskCompletionSource` gates for race windows, or explicit boundary inputs for timeout/overflow bugs):
   - Apply the test **without** the production fix → confirm it **fails** with the exact bug.
   - Apply the minimal production fix → confirm the new test **passes** and the entire relevant existing test suite stays green.
5. **Check open issues and PRs before reporting.**
   If you're sweeping a third-party OSS repo, search open issues and PRs by symbol name so you never file duplicates.

---

## Optional: Keeping DST Permanently in CI

Once your out-of-tree probes have paid off, you can promote the harness into a dedicated `tests/MyLibrary.SimulationTests/` project in your repository:

- Production packages **still have zero dependency on Faultline** (only the simulation test project references `Faultline`, `Faultline.Testing`, and `Faultline.Rewriter`).
- Add `[SimSeeds(1, 2, 3, 4, 5)]` or `SimRunner.ExploreSchedules(...)` regression tests for every concurrency bug you fix so the exact interleaving can never regress silently in CI.
- Run `dotnet test tests/MyLibrary.SimulationTests` in milliseconds on every PR—no flaky `Thread.Sleep` timing windows, no real sockets, and bit-for-bit reproducible failures from any failing seed or schedule ID.

---

## Further Reading

- [[Getting Started|Getting-Started]] — Core `SimWorld`, `SimHost`, `SimNetwork`, and `SimRunner` APIs.
- [[IL Rewriter|IL-Rewriter]] — Full list of intercepted BCL APIs and preemption-injection options.
- [[OSS Determinism Sweep|OSS-Determinism-Sweep]] — Real-world findings and case studies produced using this exact workflow.
- [[Faultline vs. Coyote|Faultline-vs-Coyote]] — Comparing Faultline's single-threaded discrete-event simulation with Microsoft Coyote.
