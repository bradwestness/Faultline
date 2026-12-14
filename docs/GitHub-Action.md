# GitHub Action (`bradwestness/Faultline`)

Run Faultline in any GitHub Actions workflow with **zero `.csproj` changes** for static determinism/AOT auditing (with SARIF 2.1.0 + GitHub Code Scanning), scheduled or PR multi-seed fuzzing with automatic traced replay, and compiled-assembly IL inspection.

## 1. Zero-Config Static Audit & Code Scanning (`mode: audit`)

```yaml
name: Faultline Audit
on: [push, pull_request]

permissions:
  contents: read
  security-events: write

jobs:
  audit:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v7
      - uses: actions/setup-dotnet@v6
        with:
          dotnet-version: '10.0.x'

      - uses: bradwestness/Faultline@main
        with:
          mode: audit
          path: ./src
          sarif-file: faultline.sarif
          upload-sarif: 'true'
          # Optional incremental adoption baseline:
          # baseline: .faultline/baseline.sarif
          # Optional rule filter (IDs or prefixes):
          # rules: FL0001,FL0003,FL0010
```

When `baseline` is supplied, Faultline matches findings via multiset-accurate content fingerprints (`faultline/v1`) and only fails the PR on **newly introduced** escapes while reporting `new-count`, `baselined-count`, and `resolved-count` in the Markdown job summary and step outputs.

## 2. Nightly / PR Deterministic Fuzzing + Auto-Replay (`mode: fuzz`)

```yaml
name: Faultline Nightly Fuzz
on:
  schedule:
    - cron: '0 4 * * *'
  workflow_dispatch:

jobs:
  fuzz:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v7
      - uses: actions/setup-dotnet@v6
        with:
          dotnet-version: '10.0.x'

      - name: Build test project
        run: dotnet build tests/MyApp.SimTests/MyApp.SimTests.csproj -c Release

      - id: fuzz
        uses: bradwestness/Faultline@main
        with:
          mode: fuzz
          path: tests/MyApp.SimTests/MyApp.SimTests.csproj
          seeds: '200'
          start-seed: auto # Daily rotating deterministic seed window
          replay-on-failure: 'true'
          trace-file: faultline-replay-trace.log

      - if: failure() && steps.fuzz.outputs.trace-file != ''
        uses: actions/upload-artifact@v4
        with:
          name: faultline-replay-trace-seed-${{ steps.fuzz.outputs.failing-seed }}
          path: ${{ steps.fuzz.outputs.trace-file }}
```

If any seed fails, the action automatically re-runs `dotnet fl replay --seed <S>` with `FAULTLINE_TRACE=1`, saves the full trace log to `trace-file`, and prints the exact one-line local reproduction command and trace tail directly in the GitHub Actions job summary. Pass `fault-case` to target a specific `ExploreFaultMatrix` case (`FAULTLINE_FAULT_CASE`).

## 3. Compiled Assembly IL Inspection (`mode: inspect`)

```yaml
- uses: bradwestness/Faultline@main
  with:
    mode: inspect
    path: src/MyService/bin/Release/net10.0/MyService.dll
    uncovered: 'true'
```

Reports async compilation mode (`RuntimeAsync`, `StateMachine`, `[mixed-mode]`, custom `[AsyncMethodBuilder]` count), `IsAotCompatible` / `IsTrimmable` metadata, interceptable BCL call sites, and uncovered escape candidates in the job summary.

## Key Inputs & Outputs

| Input | Default | Description |
|---|---|---|
| `mode` | `audit` | `audit`, `fuzz`, or `inspect` |
| `path` | `.` | Source path (`audit`), test `.csproj` (`fuzz`), or `.dll` (`inspect`) |
| `assemblies` | *(empty)* | Optional `bin/` directory to scan referenced/vendor DLLs during `audit` |
| `sarif-file` | `faultline.sarif` | Output SARIF 2.1.0 path (`audit`) |
| `upload-sarif` | `true` | Upload SARIF to GitHub Code Scanning (`audit`) |
| `baseline` | *(empty)* | SARIF baseline path for incremental adoption (`audit`) |
| `rules` | *(empty)* | Comma-separated rule IDs or prefixes (`audit`, e.g. `FL0001,FL0010`) |
| `warn-only` | `false` | Report findings without failing the step (`audit`) |
| `seeds` / `start-seed` | `25` / `1` | Seed count & starting seed (`ulong` or `auto`) in `fuzz` mode |
| `filter` / `fault-case` | *(empty)* | Optional `dotnet test --filter` and `FAULTLINE_FAULT_CASE` in `fuzz` mode |
| `replay-on-failure` / `trace-file` | `true` / `faultline-replay-trace.log` | Auto-replay failing seed with `FAULTLINE_TRACE=1` (`fuzz`) |
| `uncovered` | `true` | Include uncovered escape-candidate calls (`inspect`) |
| `write-summary` / `annotations` | `true` / `auto` | Control `$GITHUB_STEP_SUMMARY` and PR workflow annotations |
| `fail-on-error` | `true` | Fail the step when Faultline reports failures or new findings |

Outputs: `passed`, `exit-code`, `mode`, `sarif-file`, `total`, `warnings`, `notes`, `new-count`, `baselined-count`, `resolved-count`, `failing-seed`, `replay-command`, `trace-file`, `interceptable-count`, `uncovered-count`.
