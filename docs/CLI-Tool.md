# CLI Tool (`Faultline.Tool`)

Install the global .NET tool (invoked as `dotnet faultline`):

```bash
dotnet tool install --global Faultline.Tool
```

## Commands

### `dotnet faultline audit <path> [--format text|json]`

Scans a C# file or directory (skipping `bin/` and `obj/`) with `Faultline.Analyzers` (`FL0001`–`FL0007`) to report non-deterministic escapes—without adding any NuGet packages to the target codebase. Returns exit code `0` if clean, `1` if findings are reported.

```bash
dotnet faultline audit ./src
dotnet faultline audit ./src --format json
```

### `dotnet faultline inspect <assembly.dll>`

Performs a read-only dry-run IL scan of a compiled `.NET` assembly and lists every BCL call site that `Faultline.Rewriter` would intercept.

```bash
dotnet faultline inspect ./bin/Release/net10.0/MyService.dll
```

### `dotnet faultline rewrite --faultline <Faultline.dll> [--dir <dir>] [--assemblies <a;b>] [--file <dll>]`

Runs `Faultline.Rewriter` standalone for custom build or CI pipelines.

### `dotnet faultline fuzz <test-project> [--seeds N] [--start S] [--filter F]`

Explores `N` sequential seeds by invoking `dotnet test` with `FAULTLINE_SEED` set, stopping on the first failure and printing the exact replay command.

### `dotnet faultline replay <test-project> --seed <seed> [--filter F]`

Replays a single failing seed with `FAULTLINE_SEED=<seed>` and `FAULTLINE_TRACE=1` enabled.
