# Faultline Roadmap

This is a living, prioritized roadmap organized into **Now / Next / Later** by impact. Completed work moves off this roadmap and into [`CHANGELOG.md`](CHANGELOG.md).

## Now

- **Packet reordering & duplication faults** — Extend `SimNetwork` with configurable packet duplication, out-of-order datagram delivery (`SimUdpSocket`), and bandwidth throttling.
- **ASP.NET Core / Kestrel virtual transport** — Provide a `SimConnectionListenerFactory` (`IConnectionListenerFactory`) so real ASP.NET Core Minimal APIs and gRPC services run unmodified over `SimNetwork` in-process.

## Next

- **Structured trace export** — Export `SimTrace` timelines to JSON / Chrome Trace Event Format (`chrome://tracing` / Perfetto) and expose `faultline trace` in `Faultline.Tool`.
- **Multi-seed fuzz runner in `Faultline.Tool`** — Add `faultline fuzz <test-project> --seeds N` and `faultline replay <test-project> --seed <seed>` to parallelize seed exploration across CPU cores.

## Later

- **Seed shrinking & minimal repro timelines** — Automatically bisect/minimize failing multi-host fault schedules to produce the shortest human-readable failure trace.
- **`System.IO.File` IL interception** — Optionally redirect `File.ReadAllBytesAsync` / `File.WriteAllBytesAsync` / `FileStream` calls in unmodified production assemblies straight into `SimHost.FileSystem`.
