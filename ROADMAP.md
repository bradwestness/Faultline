# Faultline Roadmap

This is a living, prioritized roadmap organized into **Now / Next / Later** by impact. Completed work moves off this roadmap and into [`CHANGELOG.md`](CHANGELOG.md).

## Now

- **Virtual `FileStream` & `System.Threading.Timer` interception** — Extend `SimFileSystem` / `Faultline.Rewriter` to cover `FileStream` (40 hits across DotNext/LiteDB) and `System.Threading.Timer` (13 hits across NATS.Net/LiteDB).
- **Raw `TcpClient` / `TcpListener` / `Socket` virtualization** — Intercept non-HTTP TCP client/server APIs for messaging and custom binary protocols.

## Next

- **Seed shrinking & minimal repro timelines** — Automatically bisect/minimize failing multi-host fault schedules to produce the shortest human-readable failure trace.
- **HTTP/2 & gRPC-dotnet streaming over `SimNetwork`** — Full bidirectional HTTP/2 framing support over `SimStream` for unmodified `Grpc.Net.Client` + `Grpc.AspNetCore` clusters.

## Later

- **NuGet `v1.0.0` GA release** — Stable public API freeze across all packages (`Faultline`, `Faultline.AspNetCore`, `Faultline.Rewriter`, `Faultline.Testing`, `Faultline.Analyzers`, `Faultline.Tool`) once full MadSim parity is reached.
