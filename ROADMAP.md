# Faultline Roadmap

This is a living, prioritized roadmap organized into **Now / Next / Later** by impact. Completed work moves off this roadmap and into [`CHANGELOG.md`](CHANGELOG.md).

## Now

- **Bundled NuGet MSBuild packaging** — Ship `Faultline.Rewriter` and `buildTransitive/Faultline.targets` inside the NuGet package so consuming test projects get automatic IL rewriting from a single `dotnet add package Faultline` with zero manual `<Import>`.
- **Expanded BCL IL interception** — Add rewriter rules for `PeriodicTimer`, `System.Threading.Timer`, `TcpClient`, and `TcpListener` so more unmodified networking and timer code runs transparently under `SimWorld`.
- **CI coverage floor** — Enforce a line-coverage floor in `.github/workflows/ci.yml` across `Faultline`, `Faultline.Rewriter`, `Faultline.Testing`, and `Faultline.Analyzers`.

## Next

- **Clock drift rates** — Support per-host ppm clock drift on `SimClock` (in addition to static offsets) to uncover lease-expiry and distributed lock bugs over long virtual runs.
- **Packet reordering & duplication faults** — Extend `SimNetwork` with configurable packet duplication, out-of-order datagram delivery (`SimUdpSocket`), and bandwidth throttling.
- **Additional Roslyn determinism analyzers (`FL0005+`)** — Flag `unsafe` blocks, `GC.Collect` / finalizer side effects, `ConcurrentDictionary` non-deterministic iteration patterns, and `ConfigureAwait(false)` pitfalls in simulated assemblies.
- **NuGet `v0.1.0` initial release** — Publish `Faultline`, `Faultline.Rewriter`, `Faultline.Testing`, and `Faultline.Analyzers` via OIDC Trusted Publishing and cut the first GitHub Release.

## Later

- **Seed shrinking & minimal repro timelines** — Automatically bisect/minimize failing multi-host fault schedules to produce the shortest human-readable failure trace.
- **ASP.NET Core / Kestrel virtual transport** — Provide a `SimConnectionListenerFactory` (`IConnectionListenerFactory`) so real ASP.NET Core Minimal APIs and gRPC services run unmodified over `SimNetwork` in-process.
- **Structured trace export** — Export `SimTrace` timelines to JSON / Chrome Trace Event Format (`chrome://tracing` / Perfetto) for visual debugging of distributed races.
- **`System.IO.File` IL interception** — Optionally redirect `File.ReadAllBytesAsync` / `File.WriteAllBytesAsync` / `FileStream` calls in unmodified production assemblies straight into `SimHost.FileSystem`.
