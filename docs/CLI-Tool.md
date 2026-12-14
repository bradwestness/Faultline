# CLI Tool (`Faultline.Tool`)

Install the global .NET tool (invoked as `dotnet fl`):

```bash
dotnet tool install --global Faultline.Tool
```

## Commands

### `dotnet fl audit <path> [--format text|json] [--assemblies <bin-dir>] [--sarif <path>] [--baseline <path>] [--rules <ids>] [--warn-only]`

Scans a C# file or directory (skipping `bin/` and `obj/`) with `Faultline.Analyzers` (`FL0001`–`FL0011`) to report non-deterministic escapes, sync-over-async deadlocks, and Native AOT / dynamic-code hazards—without adding any NuGet packages to the target codebase. Supports SARIF 2.1.0 output (`--sarif`), multiset-accurate SARIF baseline diffing (`--baseline`), rule ID/prefix filtering (`--rules FL0001,FL0010`), non-failing reporting (`--warn-only`), and optional vendor DLL scanning (`--assemblies <bin-dir>`). Returns exit code `0` if clean/warn-only, `1` if active findings are reported, or `2` on invalid arguments.

```bash
dotnet fl audit ./src
dotnet fl audit ./src --format json --sarif faultline.sarif
dotnet fl audit ./src --baseline .faultline/baseline.sarif --rules FL0001,FL0003,FL0010
dotnet fl audit ./src --assemblies ./tests/MyApp.Tests/bin/Release/net10.0
```

### `dotnet fl inspect <assembly.dll> [--uncovered] [--format text|json]`

Performs a read-only dry-run IL scan of a compiled `.NET` assembly, reporting its async compilation mode (`RuntimeAsync`, `StateMachine`, `[mixed-mode]`, and custom `[AsyncMethodBuilder]` count), `IsAotCompatible`/`IsTrimmable` metadata, and every BCL call site that `Faultline.Rewriter` would intercept. Pass `--uncovered` to also report unrewritten escape-candidate BCL calls grouped by signature, and `--format json` for structured CI consumption.

```bash
dotnet fl inspect ./bin/Release/net10.0/MyService.dll
dotnet fl inspect ./bin/Release/net10.0/MyService.dll --uncovered --format json
```

### `dotnet fl rewrite --faultline <Faultline.dll> [--dir <dir>] [--assemblies <a;b>] [--file <dll>] [--preempt] [--preempt-types <TypeA;Ns.*>] [--rewrite-seeded-random] [--check-runtime-async <TestAssembly.dll>]`

Runs `Faultline.Rewriter` standalone for custom build or CI pipelines.

### `dotnet fl fuzz <test-project> [--seeds N] [--start S|auto] [--filter F] [--fault-case C] [--format text|json]`

Explores `N` sequential seeds by invoking `dotnet test` with `FAULTLINE_SEED` (and optional `FAULTLINE_FAULT_CASE`) set, stopping on the first failure and printing the exact replay command. Pass `--start auto` for a deterministic daily rotating seed window (`YYYYMMDD * 1000`) and `--format json` for structured CI reporting.

### `dotnet fl replay <test-project> (--seed <seed> | --schedule <id>) [--fault-case C] [--filter F]`

Replays a single failing seed (`FAULTLINE_SEED=<seed>`) or scripted schedule (`FAULTLINE_SCHEDULE=<id>`, supporting both bounded-preemption `s1:p1@3=1` and PCT `s42:pct3@120` schedules) with optional `--fault-case <name>` (`FAULTLINE_FAULT_CASE`) and `FAULTLINE_TRACE=1` enabled.
