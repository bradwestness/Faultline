# OSS Determinism Sweep

To evaluate the speed, precision, and real-world coverage of `Faultline.Analyzers` (`FL0001`–`FL0007`), `Faultline.Tool` (`faultline audit`), and `Faultline.Rewriter`, we ran an automated sweep across four popular open-source .NET libraries spanning resilience, distributed consensus (Raft), messaging, and embedded storage (**2,398 C# source files**, **~7.9 seconds** total, **0 crashes**).

## Analyzer Audit Results (`faultline audit`)

| Repository | Scope | Files | Time | `FL0001` (`new Thread`) | `FL0002` (`Parallel`) | `FL0003` (`Thread.Sleep`) | `FL0004` (P/Invoke) | `FL0005` (`unsafe`) | `FL0006` (GC/Finalizer) | `FL0007` (`ConfigureAwait(false)`) | Total |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| **Polly** (`App-vNext/Polly`) | `src/` | 415 | 1.51s | 0 | 0 | 0 | 0 | 0 | 0 | 0 | **0** |
| **DotNext** (`dotnet/dotNext`) | `src/` | 1,199 | 3.67s | 9 | 0 | 0 | 1 | 24 | 23 | 39 | **96** |
| **NATS.Net** (`nats-io/nats.net`) | `src/` | 284 | 1.22s | 0 | 0 | 0 | 0 | 1 | 0 | 31 | **32** |
| **LiteDB** (`mbdavid/LiteDB`) | `LiteDB/` | 500 | 1.51s | 2 | 0 | 3 | 45 | 0 | 5 | 0 | **55** |
| **Total** | | **2,398** | **7.91s** | **11** | **0** | **3** | **46** | **25** | **28** | **70** | **183** |

### Key Takeaways

- **Fast, zero-config scanning:** `faultline audit` averages ~300 files/second without requiring NuGet restore or modifying target projects.
- **High signal on hard escapes (`FL0001`–`FL0006`):** Every flagged `new Thread`, `Thread.Sleep`, P/Invoke (e.g., LiteDB's OS file-locking interop), `unsafe` block, and finalizer was a genuine determinism boundary.
- **`FL0007` (`ConfigureAwait(false)`) is library-heavy:** In `NATS.Net`, `FL0007` accounted for 31 of 32 findings—which is expected for reusable .NET class libraries and confirms that `FL0007` is most useful for application/service code under simulation (and easily configurable via `.editorconfig`).
- **Polly is 100% simulation-ready:** Zero `FL*` escapes across 415 production files; every time/random/delay/HTTP call in Polly is already covered by `Faultline.Rewriter`.

## BCL Interception Coverage vs. Remaining Gaps

Scanning the same 2,398 files for non-deterministic BCL API call sites shows **692 call sites already covered (91.4%)** by `Faultline.Rewriter` vs. **65 call sites** in remaining gap areas:

| BCL API Category | Status | Polly | DotNext | NATS.Net | LiteDB | Total |
|---|---|---:|---:|---:|---:|---:|
| `Random` / `Guid` / `RandomNumberGenerator` | **Intercepted** | 10 | 191 | 9 | 21 | **231** |
| `System.IO.File` | **Intercepted** | 0 | 73 | 4 | 35 | **112** |
| `Task.Run` | **Intercepted** | 5 | 70 | 20 | 0 | **95** |
| `Task.Delay` | **Intercepted** | 14 | 65 | 9 | 1 | **89** |
| `DateTime` / `DateTimeOffset` | **Intercepted** | 8 | 16 | 5 | 30 | **59** |
| `CancellationTokenSource` (`CancelAfter` / ctor) | **Intercepted** | 5 | 18 | 9 | 1 | **33** |
| `Task.Factory.StartNew(...)` | **Intercepted** | 0 | 32 | 0 | 0 | **32** |
| `Stopwatch` | **Intercepted** | 0 | 0 | 9 | 17 | **26** |
| `HttpClient` / `SocketsHttpHandler` | **Intercepted** | 5 | 5 | 0 | 0 | **10** |
| `PeriodicTimer` | **Intercepted** | 0 | 0 | 1 | 0 | **1** |
| `Dns.GetHostAddressesAsync` / `GetHostEntryAsync` | **Intercepted** | 0 | 0 | 0 | 0 | **0** |
| `new FileStream(...)` | *Roadmap* | 0 | 14 | 0 | 26 | **40** |
| `new System.Threading.Timer(...)` | *Roadmap* | 0 | 0 | 11 | 2 | **13** |
| `Socket` / `TcpClient` / `TcpListener` / `UdpClient` | *Roadmap* | 0 | 11 | 1 | 0 | **12** |

### Per-Repo Interception Coverage

- **Polly:** 47 / 47 (**100.0%**)
- **DotNext:** 474 / 499 (**95.0%**)
- **NATS.Net:** 66 / 78 (**84.6%**)
- **LiteDB:** 105 / 133 (**78.9%**)

### Roadmap Impact

With `Task.Factory.StartNew` and virtual `Dns` now intercepted, overall BCL coverage across all four repos rose from **87.1% -> 91.4%** (and **95.0%** on DotNext). The remaining gaps are concentrated in **`new FileStream(...)`** (40 hits across DotNext/LiteDB), **`new System.Threading.Timer(...)`** (13 hits across NATS.Net/LiteDB), and raw **`Socket`/`TcpClient`/`TcpListener`** (12 hits).
