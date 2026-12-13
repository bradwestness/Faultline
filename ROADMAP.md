# Faultline Roadmap

This is a living, prioritized roadmap organized into **Now / Next / Later** by impact. Completed work moves off this roadmap and into [`CHANGELOG.md`](CHANGELOG.md).

## Now

- **Post-`2.0.0` stability & ecosystem feedback** — Track and address real-world adoption findings, additional BCL interception requests, and performance optimizations without breaking public APIs.

## Next

- **CLI Fault-Matrix Runner & Coverage-Guided Fuzzing** — Surface `ExploreFaultMatrix` filtering (`--fault-case` / `--schedule`) in `Faultline.Tool` and explore trace-coverage-guided schedule prioritization for long-horizon distributed-protocol campaigns.

## Later

- **Roslyn IDE Code Fixes (`Faultline.CodeFixes`)** — Ship quick-fixes for common analyzer findings (converting `Thread.Sleep` → `await Task.Delay`, removing `TaskCreationOptions.RunContinuationsAsynchronously` in `FL0008`, converting sync-over-async `FL0010` to `await`, and opting publish targets out of rewriting on `FL0012`).
