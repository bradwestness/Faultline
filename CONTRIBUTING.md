# Contributing to Faultline

Thank you for your interest in contributing to **Faultline** (`Faultline`, `Faultline.Rewriter`, `Faultline.Testing`, and `Faultline.Analyzers`).

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (defined in `global.json`)

## Repository Principles

Please keep these core invariants in mind when submitting changes:

1. **Zero production footprint:**
   - Production applications must never need a runtime dependency on `Faultline`—all interception happens in test builds.
   - `Faultline` itself has zero third-party dependencies (BCL only).
   - `Faultline.Rewriter` depends only on `AsmResolver.DotNet`.
2. **Strict determinism:**
   - Every simulation run with the same `ulong` seed must produce bit-for-bit identical schedules, timestamps, random values, and outcomes across OSes and .NET patch releases.
   - Never use `System.Random`, `DateTime.UtcNow`, or real `ThreadPool` scheduling inside the simulation engine itself.
3. **Strict build hygiene:**
   - `TreatWarningsAsErrors`, `AnalysisLevel=latest-recommended`, `EnforceCodeStyleInBuild`, `IDE0055`, maintainability/complexity guardrails (`CA1502`, `CA1505`, `CA1506`), and Central Package Management (`Directory.Packages.props`) are enabled solution-wide.
4. **Test everything deterministically:**
   - Every new simulation primitive or rewrite rule should include both a deterministic replay test (same seed -> identical trace) and an exploration/interleaving or fallback test.

## Local Development Workflow

```bash
# Restore and build (Release)
dotnet build -c Release

# Run all tests (automatically runs the IL rewriter on Faultline.TestSubject)
dotnet test -c Release

# Verify code formatting (enforced in CI)
dotnet format --verify-no-changes
```

## Documentation & Changelog

- Keep links in [`README.md`](README.md) as **absolute URLs** (`https://github.com/bradwestness/Faultline/...`) so they render cleanly on NuGet.org.
- For notable user-facing changes, add an entry under `## [Unreleased]` in [`CHANGELOG.md`](CHANGELOG.md) following [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## Pull Requests

1. Fork the repository and create a branch from `main`.
2. Make focused, well-tested changes.
3. Run `dotnet format --verify-no-changes`, `dotnet build -c Release`, and `dotnet test -c Release`.
4. Open a pull request describing the motivation, design trade-offs, and test coverage.
