# Faultline Roadmap

This is a living, prioritized roadmap organized into **Now / Next / Later** by impact. Completed work moves off this roadmap and into [`CHANGELOG.md`](CHANGELOG.md).

## Now

- **Post-`2.0.0` stability & ecosystem feedback** — Track and address real-world adoption findings, additional BCL interception requests, and performance optimizations without breaking public APIs.

## Next

- **GitHub Marketplace release for `action.yml`** — Publish the `Faultline DST` composite action to the GitHub Marketplace with moving major tags (e.g., `@v2`) synced to `Faultline.Tool` NuGet releases.
- **Coverage-Guided Schedule Prioritization** — Explore trace-coverage-guided schedule prioritization (using edge/event-transition feedback across `SimTrace` / `SimScheduler`) to focus long-horizon multi-host fault-matrix and PCT campaigns on unexplored protocol states.

## Later

- **Roslyn IDE Code Fixes (`Faultline.CodeFixes`)** — Ship quick-fixes for common analyzer findings (converting `Thread.Sleep` → `await Task.Delay`, removing `TaskCreationOptions.RunContinuationsAsynchronously` in `FL0008`, converting sync-over-async `FL0010` to `await`, and opting publish targets out of rewriting on `FL0012`).
