# Faultline Roadmap

This is a living, prioritized roadmap organized into **Now / Next / Later** by impact. Completed work moves off this roadmap and into [`CHANGELOG.md`](CHANGELOG.md).

## Now

- **Clock drift rates** — Support per-host ppm clock drift on `SimClock` (in addition to static offsets) to uncover lease-expiry and distributed lock bugs over long virtual runs.
- **Additional Roslyn determinism analyzers (`FL0005+`)** — Flag `unsafe` blocks, `GC.Collect` / finalizer side effects, and `ConfigureAwait(false)` pitfalls in simulated assemblies.
- **NuGet `v0.1.0` initial release** — Publish `Faultline`, `Faultline.Rewriter`, `Faultline.Testing`, and `Faultline.Analyzers` via OIDC Trusted Publishing and cut the first GitHub Release.

## Next

- **Packet reordering & duplication faults** — Extend `SimNetwork` with configurable packet duplication, out-of-order datagram delivery (`SimUdpSocket`), and bandwidth throttling.
- **ASP.NET Core / Kestrel virtual transport** — Provide a `SimConnectionListenerFactory` (`IConnectionListenerFactory`) so real ASP.NET Core Minimal APIs and gRPC services run unmodified over `SimNetwork` in-process.
- **Raise CI coverage floor to 90%** — Expand unit tests across `Faultline`, `Faultline.Rewriter`, and `Faultline.Testing` to bring every package to a 90% line-coverage floor.

## Later

- **Seed shrinking & minimal repro timelines** — Automatically bisect/minimize failing multi-host fault schedules to produce the shortest human-readable failure trace.
- **Structured trace export** — Export `SimTrace` timelines to JSON / Chrome Trace Event Format (`chrome://tracing` / Perfetto) for visual debugging of distributed races.
- **`System.IO.File` IL interception** — Optionally redirect `File.ReadAllBytesAsync` / `File.WriteAllBytesAsync` / `FileStream` calls in unmodified production assemblies straight into `SimHost.FileSystem`.
