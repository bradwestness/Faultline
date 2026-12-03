# Faultline Roadmap

This is a living, prioritized roadmap organized into **Now / Next / Later** by impact. Completed work moves off this roadmap and into [`CHANGELOG.md`](CHANGELOG.md).

## Now

- **HTTP/2 & gRPC-dotnet streaming over `SimNetwork`** — Full bidirectional HTTP/2 framing support over `SimStream` for unmodified `Grpc.Net.Client` + `Grpc.AspNetCore` clusters.

## Next

- **Deterministic `UdpClient` & multicast virtualization** — Intercept `System.Net.Sockets.UdpClient` over `SimUdpSocket` for gossip and discovery protocols.

## Later

- **NuGet `v1.0.0` GA release** — Stable public API freeze across all packages (`Faultline`, `Faultline.AspNetCore`, `Faultline.Rewriter`, `Faultline.Testing`, `Faultline.Analyzers`, `Faultline.Tool`) once full MadSim parity is reached.
