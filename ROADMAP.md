# Faultline Roadmap

This is a living, prioritized roadmap organized into **Now / Next / Later** by impact. Completed work moves off this roadmap and into [`CHANGELOG.md`](CHANGELOG.md).

## Now

- **Virtual DNS & raw TCP interception** — Intercept `Dns.GetHostAddressesAsync` / `Dns.GetHostEntryAsync` against `SimNetwork` host names and virtualize `TcpClient`/`TcpListener` for non-HTTP TCP protocols.
- **Environment-driven replay & parallel fuzz runner (`Faultline.Tool`)** — Support `FAULTLINE_SEED` / `FAULTLINE_TRACE` environment overrides plus `faultline fuzz <test-project> --seeds N` and `faultline replay <test-project> --seed <seed>` for multi-core seed exploration.
- **Structured trace export** — Export `SimTrace` timelines to JSON / Chrome Trace Event Format (`chrome://tracing` / Perfetto) and expose `faultline trace` in `Faultline.Tool`.

## Next

- **Seed shrinking & minimal repro timelines** — Automatically bisect/minimize failing multi-host fault schedules to produce the shortest human-readable failure trace.
- **HTTP/2 & gRPC-dotnet streaming over `SimNetwork`** — Full bidirectional HTTP/2 framing support over `SimStream` for unmodified `Grpc.Net.Client` + `Grpc.AspNetCore` clusters.

## Later

- **NuGet `v1.0.0` GA release** — Stable public API freeze across all packages (`Faultline`, `Faultline.AspNetCore`, `Faultline.Rewriter`, `Faultline.Testing`, `Faultline.Analyzers`, `Faultline.Tool`) once full MadSim parity is reached.
