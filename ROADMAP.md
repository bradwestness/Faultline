# Faultline Roadmap

This is a living, prioritized roadmap organized into **Now / Next / Later** by impact. Completed work moves off this roadmap and into [`CHANGELOG.md`](CHANGELOG.md).

## Now

- **Post-`1.0.0` stability & ecosystem feedback** — Track and address real-world adoption findings, additional BCL interception requests, and performance optimizations without breaking the `1.x` public API.

## Next

- **Probabilistic Concurrency Testing (PCT) & Schedule-Space Reduction** — Complement bounded-preemption search (`SimRunner.ExploreSchedules`) with PCT priority-change depth scheduling and dynamic partial-order reduction (DPOR) heuristics for larger concurrent state spaces where exhaustive preemption enumeration hits `MaxSchedules`.

## Later

- **CLI Schedule Exploration & Replay (`dotnet fl explore-schedules` / `--schedule`)** — Surface `SimScheduleId` replay directly in `Faultline.Tool` alongside `--seed`.
