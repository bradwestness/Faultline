# Faultline

**Deterministic simulation testing (DST) for .NET**, inspired by Rust's [MadSim](https://github.com/madsim-rs/madsim) and FoundationDB's simulation engine.

Faultline executes concurrent and distributed C# `async`/`await` code inside a **single-threaded, seed-driven discrete-event simulator**, giving you instant virtual time, seeded random task interleaving, multi-host clusters in one process, and bit-for-bit bug replay from a single `ulong` seed.

## Why Faultline?

- **Zero production footprint** — Production assemblies never reference Faultline; IL rewriting runs only on test builds.
- **Bit-for-bit deterministic replay** — Every `SimDeadlockException` and `SimTimeoutException` carries the exact reproduction `Seed`.
- **Instant virtual time** — Multi-minute `Task.Delay`s, timeouts, and timers execute in microseconds.
- **Multi-host simulation** — Spin up multiple virtual hosts with independent clock offsets, forked PRNGs, and `Crash()` / `Restart()` lifecycles.

## Documentation

- [[Getting Started|Getting-Started]] — Run your first deterministic simulation.
- [[Schedule Exploration & PCT|Schedule-Exploration-and-PCT]] — DST vs. bounded-preemption search (DPOR) vs. Probabilistic Concurrency Testing (PCT) vs. Hybrid: when to use each, bug classes caught, and runnable samples.
- [[Maintainer DST Guide|Maintainer-DST-Guide]] — Step-by-step playbook for OSS authors & maintainers to run zero-touch DST sweeps on their own libraries.
- [[GitHub Action|GitHub-Action]] — Drop-in CI auditing (SARIF + Code Scanning + baselines), nightly seed fuzzing with auto-replay traces, and IL inspection.
- [[IL Rewriter|IL-Rewriter]] — How `Faultline.Rewriter` transparently intercepts BCL calls via `AsmResolver.DotNet`.
- [[OSS Determinism Sweep|OSS-Determinism-Sweep]] — Real-world audit and DST bug-hunting case studies across major .NET libraries.
- [[Faultline vs. Coyote|Faultline-vs-Coyote]] — How Faultline's deterministic simulation testing differs from Microsoft Coyote, and when to reach for Faultline instead.
- [[Architecture|Architecture]] — Discrete-event loop, `SimTaskScheduler`, `SimSynchronizationContext`, and `AsyncLocal<SimHost>`.
