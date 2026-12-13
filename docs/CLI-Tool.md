# CLI Tool (`Faultline.Tool`)

Install the global .NET tool (invoked as `dotnet fl`):

```bash
dotnet tool install --global Faultline.Tool
```

## Commands

### `dotnet fl audit <path> [--format text|json] [--assemblies <bin-dir>]`

Scans a C# file or directory (skipping `bin/` and `obj/`) with `Faultline.Analyzers` (`FL0001`–`FL0011`) to report non-deterministic escapes, sync-over-async deadlocks, and Native AOT / dynamic-code hazards—without adding any NuGet packages to the target codebase. When `--assemblies <bin-dir>` is provided, also scans non-rewritten referenced/vendor DLLs (including `Microsoft.Extensions.*` libraries like `Microsoft.Extensions.Caching.Memory`) for wall-time calls and seeded `new Random(int)` constructors. Returns exit code `0` if clean, `1` if findings are reported.

```bash
dotnet fl audit ./src
dotnet fl audit ./src --format json
dotnet fl audit ./src --assemblies ./tests/MyApp.Tests/bin/Release/net10.0
```

### `dotnet fl inspect <assembly.dll> [--uncovered]`

Performs a read-only dry-run IL scan of a compiled `.NET` assembly, reporting its async compilation mode (`RuntimeAsync`, `StateMachine`, `[mixed-mode]`, and custom `[AsyncMethodBuilder]` count), `IsAotCompatible`/`IsTrimmable` metadata, and every BCL call site that `Faultline.Rewriter` would intercept. Pass `--uncovered` to also report unrewritten escape-candidate BCL calls (such as `Thread.Sleep`, `new Random(int)`, or uncovered overloads) grouped by signature before writing a simulation harness.

```bash
dotnet fl inspect ./bin/Release/net10.0/MyService.dll
dotnet fl inspect ./bin/Release/net10.0/MyService.dll --uncovered
```

### `dotnet fl rewrite --faultline <Faultline.dll> [--dir <dir>] [--assemblies <a;b>] [--file <dll>] [--preempt] [--preempt-types <TypeA;Ns.*>] [--rewrite-seeded-random] [--check-runtime-async <TestAssembly.dll>]`

Runs `Faultline.Rewriter` standalone for custom build or CI pipelines.

### `dotnet fl fuzz <test-project> [--seeds N] [--start S] [--filter F]`

Explores `N` sequential seeds by invoking `dotnet test` with `FAULTLINE_SEED` set, stopping on the first failure and printing the exact replay command.

### `dotnet fl replay <test-project> (--seed <seed> | --schedule <id>) [--filter F]`

Replays a single failing seed (`FAULTLINE_SEED=<seed>`) or scripted schedule (`FAULTLINE_SCHEDULE=<id>`, supporting both bounded-preemption `s1:p1@3=1` and PCT `s42:pct3@120` schedules) with `FAULTLINE_TRACE=1` enabled.
