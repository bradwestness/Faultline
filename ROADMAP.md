# Faultline Roadmap

This is a living, prioritized roadmap organized into **Now / Next / Later** by impact. Completed work moves off this roadmap and into [`CHANGELOG.md`](CHANGELOG.md).

## Now

- **Post-`1.0.0` stability & ecosystem feedback** — Track and address real-world adoption findings, additional BCL interception requests, and performance optimizations without breaking the `1.x` public API.

## Next

- **CLI Schedule Exploration & Replay (`dotnet fl explore-schedules` / `--schedule`)** — Surface `SimScheduleId` replay (including PCT `:r` schedules) and schedule-exploration strategy flags directly in `Faultline.Tool` alongside `--seed`.

## Later

- **Q-Learning / Coverage-Guided Schedule Fuzzing** — Guide schedule exploration across multi-host distributed protocols using trace-coverage feedback and rare-branch prioritization to complement bounded-preemption, DPOR, and PCT.
