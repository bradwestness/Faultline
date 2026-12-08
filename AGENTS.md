# AGENTS.md — Faultline

Guidance for AI agents and contributors working in this repository.

## Project Overview

**Faultline** is a deterministic simulation testing (DST) library for .NET 10+, inspired by Rust's [MadSim](https://github.com/madsim-rs/madsim) and FoundationDB's simulation engine. It runs concurrent and distributed C# `async`/`await` systems inside a single-threaded, seed-driven discrete-event simulator with virtual time, seeded task interleaving, in-memory virtual networks, and transparent `AsmResolver`-based IL rewriting.

## Repository Layout

- `src/Faultline/` — Core simulation runtime (`Faultline` NuGet package). **Zero third-party dependencies** (BCL only). Contains `SimWorld`, `SimEngine`, `SimHost`, `SimClock`, `SimRandom`, `SimScheduler`, `SimContext`, `SimTrace`, `Network/` (`SimNetwork`, `SimStream`, `SimListener`, `SimUdpSocket`, `SimHttpMessageHandler`), `Storage/` (`SimFileSystem`), and `Interception/` hooks.
- `src/Faultline.AspNetCore/` — ASP.NET Core / Kestrel virtual transport (`SimConnectionListenerFactory`, `SimConnectionListener`, `SimConnectionContext`, `AddFaultlineTransport`). Depends **only** on `Faultline` and `Microsoft.AspNetCore.App` (`FrameworkReference`).
- `src/Faultline.Rewriter/` — `AsmResolver.DotNet`-based IL rewriter CLI & library (`Faultline.Rewriter` NuGet package). Depends **only** on `AsmResolver.DotNet`.
- `src/Faultline.Testing/` — Multi-seed simulation runner (`SimRunner`), `SimRunFailureException`, and xUnit `[SimSeeds]` data attribute (`Faultline.Testing` NuGet package).
- `src/Faultline.Analyzers/` — `netstandard2.0` Roslyn analyzers (`FL0001`–`FL0004`) flagging non-deterministic escapes (`new Thread`, `Parallel.*`/PLINQ, `Thread.Sleep`, P/Invoke). Packaged as a `DevelopmentDependency` (`Faultline.Analyzers` NuGet package).
- `src/Faultline.Tool/` — Global .NET CLI tool (`Faultline.Tool`, command `dotnet-fl` / `dotnet fl`) providing `audit`, `inspect`, `rewrite`, `fuzz`, and `replay`.
- `src/Directory.Build.props` — Enables `Ferrous.Analyzers` (`PrivateAssets="all"`) across all production packages in `src/`.
- `build/Faultline.targets` — MSBuild `AfterTargets="Build"` hook that runs `Faultline.Rewriter` on configured test output assemblies.
- `samples/` — End-to-end distributed-systems samples (`Faultline.Samples.LeaderElection`, `Faultline.Samples.WriteAheadLog`) verified under `tests/Faultline.Tests/`.
- `tests/Faultline.TestSubject/` — Zero-Faultline-dependency sample library used to verify transparent IL rewriting end-to-end. **Never add a reference to `Faultline` in this project.**
- `tests/Faultline.Tests/` — xUnit test suite covering `SimRandom`, `SimWorld`, `SimNetwork`, `Faultline.Rewriter`, `Faultline.Testing`, `SimTrace`, and `Faultline.Analyzers`.
- `docs/` — **User-facing documentation** automatically synced to the GitHub Wiki via `.github/workflows/publish-wiki.yml`.
- `site/` — Static landing page deployed to `https://faultline.westness.cc` via `.github/workflows/publish-docs.yml`.
- `assets/` — Brand assets (`logo.png` 512×512, `icon.png` 128×128 embedded in NuGet packages).
- `Directory.Build.props`, `Directory.Build.targets`, `Directory.Packages.props`, `.editorconfig`, `global.json` — Shared `.NET 10` / `.NET 11` (`runtime-async=on` on `net11.0`) build settings, strict analyzers, formatting rules, and Central Package Management.

## Engineering Invariants

1. **Zero production footprint:** Production applications must never require a runtime dependency on `Faultline`. All BCL interception happens post-build in test output directories, and every hook transparently falls back to the real BCL when `SimContext.IsSimulating` is `false`.
2. **Minimal dependencies in `src/`:**
   - `Faultline`: BCL only (zero NuGet dependencies).
   - `Faultline.Rewriter`: `AsmResolver.DotNet` only.
   - `Faultline.Testing`: `Faultline` + `xunit.extensibility.core`.
   - `Faultline.Analyzers`: `Microsoft.CodeAnalysis.CSharp` (`PrivateAssets="all"`).
3. **Strict determinism:**
   - Same `ulong` seed must produce bit-for-bit identical schedules, timestamps, random values, network ordering, and traces across OSes and .NET patch releases.
   - Never call `System.Random`, `DateTime.UtcNow`, or `ThreadPool` directly inside `SimEngine`, `SimNetwork`, or `SimStream`.
   - Always complete simulated `TaskCompletionSource` instances via `SimEngine.CompleteDeterministically(...)` so BCL combinators (`Task.WhenAll`) and `ConfigureAwait(false)` continuations stay on the single-threaded simulation loop.
4. **Strict build quality & anti-god-class guardrails:**
   - `TreatWarningsAsErrors`, `Nullable`, `AnalysisLevel=latest-recommended`, `EnforceCodeStyleInBuild`, `IDE0055`, and Central Package Management (`Directory.Packages.props`) are enforced solution-wide.
   - Roslyn code metrics (`CA1502`, `CA1505`, `CA1506`) are enforced as build errors on `src/**/*.cs` with thresholds in `src/CodeMetricsConfig.txt`.
   - Keep **one primary public type per file** and enforce the **500-line ceiling** on production source files via `./scripts/check-file-sizes.sh` (with ratcheted legacy caps in `scripts/file-size-baseline.txt`)—decompose by responsibility into distinct collaborating types rather than splitting a god class across `partial class` files.
5. **Analyzer release tracking:** When adding or changing Roslyn analyzer rules in `src/Faultline.Analyzers/`, update `AnalyzerReleases.Unshipped.md` (and move entries to `AnalyzerReleases.Shipped.md` on release).
6. **90% line coverage floor:** CI enforces a minimum **90.0%** line coverage on each of `Faultline`, `Faultline.AspNetCore`, `Faultline.Rewriter`, `Faultline.Testing.Core`, `Faultline.Testing`, `Faultline.Analyzers`, and `Faultline.Tool`. Keep every package at or above 90% when adding features or fixes.

## Convergent Adversarial Review (`review-loop`)

Before committing or pushing any non-trivial new feature, scheduler/determinism change, IL rewriter update, async interception fix, or analyzer rule:

1. **Run the repository's `review-loop` skill** (`.agents/skills/review-loop/SKILL.md` via `run_workflow` using `.agents/skills/review-loop/scripts/review_loop.py`) scoped to the newly added or modified files (typically 2–18 files, `min_severity="high"`, `max_rounds=4`).
2. **Fix every verified `critical`/`high` finding** and add targeted deterministic regression tests before committing.
3. **Skip `review-loop` only for trivial changes** (docs-only edits, roadmap/changelog tweaks, single-line typo/copy fixes, or pure dependency bumps).

## Branch & Pull Request Workflow

All changes MUST land on `main` via short-lived, semantically named Pull Requests—never commit or push directly to `main`:

1. **Always create a semantically named branch off up-to-date `main`:** Use conventional semantic prefixes (`feat/<slug>`, `fix/<slug>`, `refactor/<slug>`, `perf/<slug>`, `chore/<slug>`, or `docs/<slug>`).
2. **Run `review-loop` & all local verification gates on the branch** before opening or updating the PR.
3. **Open a Pull Request against `main`** (`gh pr create`) with a concise summary and verification notes.
4. **Wait for all required CI checks** (`build-and-test` and `Test (net11.0, runtime-async=off)`) to pass, then **squash-merge** into `main` (`gh pr merge --squash`). GitHub automatically deletes the merged remote branch. Immediately switch back to `main`, run `git pull --ff-only && git fetch --prune`, and delete the merged local branch (`git branch -D <branch>`).

## Repository Hygiene — Keep Everything In Sync

After every notable feature, API change, milestone, or bug fix, keep all user-facing artifacts up to date in the same PR/commit:

1. **`CHANGELOG.md`** — Add a concise entry under `## [Unreleased]` following [Keep a Changelog](https://keepachangelog.com/en/1.1.0/). This is the single historical record of completed work.
2. **`ROADMAP.md`** — Keep the roadmap strictly forward-looking in **Now / Next / Later** order (prioritized by value/impact). **Remove** items once implemented (they belong in `CHANGELOG.md`, not as checked boxes in `ROADMAP.md`), add newly discovered enhancements, and re-prioritize as the library evolves.
3. **`docs/` (GitHub Wiki)** — Update relevant pages in `docs/` (and `docs/_Sidebar.md` if pages are added/renamed/removed). Remember `publish-wiki.yml` syncs `docs/` with `rsync --delete`.
4. **`README.md`** — Keep quick-start examples, package lists, and roadmap summary accurate. Always use **pure Markdown (no raw HTML)** and **absolute GitHub/website URLs** (never relative repo links) because `README.md` is embedded in NuGet packages and NuGet.org escapes raw HTML.
5. **`site/index.html` (`https://faultline.westness.cc`)** — Update the landing page pillars, example snippet, or install commands whenever headline capabilities change.
6. **`tests/Faultline.Tests/`** — Every new feature or bug fix must include deterministic replay tests (and E2E `Faultline.TestSubject` tests for new IL rewrite rules).

## Verification Commands

Before committing or pushing any change, run the full local CI gate:

```bash
./scripts/check-file-sizes.sh
dotnet restore
dotnet format --verify-no-changes --no-restore
dotnet build --configuration Release --no-restore
dotnet test --configuration Release --no-build
```

To verify NuGet packaging across all four packages:

```bash
dotnet pack src/Faultline/Faultline.csproj -c Release --no-build -o ./artifacts
dotnet pack src/Faultline.Rewriter/Faultline.Rewriter.csproj -c Release --no-build -o ./artifacts
dotnet pack src/Faultline.Testing/Faultline.Testing.csproj -c Release --no-build -o ./artifacts
dotnet pack src/Faultline.Analyzers/Faultline.Analyzers.csproj -c Release --no-build -o ./artifacts
```

*(Note on Fedora Silverblue/Bazzite where `/home` symlinks to `/var/home`: run `cd -P` to the canonical path before `dotnet restore` if MSBuild reports duplicate dgspec paths.)*

## Releases

- Automated via `.github/workflows/release.yml` using **NuGet.org OIDC Trusted Publishing** (`NUGET_USER` repository variable).
- Move `## [Unreleased]` entries in `CHANGELOG.md` under a dated `## [x.y.z] - YYYY-MM-DD` heading before tagging.
- Pushing a `v*` tag (e.g., `v0.1.0`) verifies formatting, builds, runs all tests, packs and pushes all four packages (`Faultline`, `Faultline.Rewriter`, `Faultline.Testing`, `Faultline.Analyzers`) in lockstep, and creates a GitHub Release with notes extracted from `CHANGELOG.md`.
