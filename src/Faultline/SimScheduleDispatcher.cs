namespace Faultline;

/// <summary>
/// Coordinates scripted/PCT scheduling decisions, optional DPOR dependency tracking,
/// and per-lane <see cref="SimSynchronizationContext"/> resolution for a <see cref="SimEngine"/>.
/// </summary>
internal sealed class SimScheduleDispatcher
{
    private readonly SimEngine _engine;
    private readonly SimSynchronizationContext _rootSyncContext;
    private readonly ISimScheduleController? _controller;
    private readonly SimScheduleDependencyTracker? _dependencyTracker;

    public SimScheduleDispatcher(SimEngine engine, SimWorldOptions options, SimSynchronizationContext rootSyncContext)
    {
        if (options.Schedule is not null && options.Pct is not null)
        {
            throw new ArgumentException("Cannot specify both Schedule and Pct on SimWorldOptions.", nameof(options));
        }

        _engine = engine;
        _rootSyncContext = rootSyncContext;
        _controller = options.Schedule is { } schedule
            ? new SimScheduleController(engine, schedule)
            : options.Pct is { } pct
                ? new SimPctScheduleController(engine, pct)
                : null;
        _dependencyTracker = options.TrackScheduleDependencies
            ? new SimScheduleDependencyTracker()
            : null;
    }

    public bool HasController => _controller is not null;

    public bool AllowRepeatedSyncPreemptions => _controller?.AllowRepeatedSyncPreemptions ?? false;

    public bool IsTrackingDependencies => _dependencyTracker is not null;

    private bool NeedsLaneTracking => _controller is not null || _dependencyTracker is not null;

    public SimSynchronizationContext RootSyncContext => _rootSyncContext;

    public SimScheduleId? ActiveSchedule => _controller?.ActiveSchedule;

    public SimScheduleId? ExecutedSchedule => _controller?.ExecutedSchedule;

    public IReadOnlyList<SimScheduleDecisionPoint> ObservedDecisionPoints
        => _controller?.ObservedPoints ?? [];

    public SimScheduleDependencyReport? BuildDependencyReport() => _dependencyTracker?.BuildReport();

    public void RecordStart() => _controller?.RecordStart();

    public long AllocateResourceId() => _dependencyTracker?.AllocateResourceId() ?? 0;

    public long GetOrAssignObjectResourceId(object instance)
        => _dependencyTracker?.GetOrAssignObjectResourceId(instance) ?? 0;

    public void RecordResourceAccess(long resourceKey, bool isWrite)
        => _dependencyTracker?.RecordResourceAccess(resourceKey, isWrite);

    public void RecordWorkEnqueued()
        => _dependencyTracker?.RecordWorkEnqueued();

    public void RecordLaneWakeup(int laneId)
        => _dependencyTracker?.RecordLaneWakeup(laneId);

    public void RecordSyncPreemptionTouch()
        => _dependencyTracker?.RecordSyncPreemptionTouch();

    public int BeginStep(int laneId, int hostId, long virtualTimeTicks, bool isSyncPreemptionStep, bool isTimerStep)
        => _dependencyTracker?.BeginStep(laneId, hostId, virtualTimeTicks, isSyncPreemptionStep, isTimerStep) ?? -1;

    public void EndStep(int previousStep)
        => _dependencyTracker?.EndStep(previousStep);

    public static SimSynchronizationContext? CaptureMatchingSyncContext(SimHost? host, int hostGeneration, int laneId)
        => SynchronizationContext.Current is SimSynchronizationContext current && current.Matches(host, hostGeneration, laneId)
            ? current
            : null;

    public SimSynchronizationContext? CreateLaneSyncContext(SimHost? host, int hostGeneration, int laneId)
    {
        if (!NeedsLaneTracking || laneId <= 0)
        {
            return null;
        }

        if (host is null && hostGeneration == 0 && laneId == 1)
        {
            return _rootSyncContext;
        }

        return new SimSynchronizationContext(_engine, host, hostGeneration, laneId, hasPinnedHost: true);
    }

    public SimSynchronizationContext ResolveLaneSyncContext(
        SimHost? host,
        int hostGeneration,
        int laneId,
        SimSynchronizationContext? cachedSyncContext)
    {
        if (!NeedsLaneTracking || laneId <= 0)
        {
            return host?.SyncContext ?? _rootSyncContext;
        }

        if (cachedSyncContext is not null && cachedSyncContext.Matches(host, hostGeneration, laneId))
        {
            return cachedSyncContext;
        }

        if (host is null && hostGeneration == 0 && laneId == 1)
        {
            return _rootSyncContext;
        }

        return new SimSynchronizationContext(_engine, host, hostGeneration, laneId, hasPinnedHost: true);
    }

    public int ChooseReadyIndex(List<SimReadyItem> readyQueue)
    {
        if (_controller is not { } controller)
        {
            return 0;
        }

        var count = readyQueue.Count;
        Span<SimScheduleCandidate> candidates = count <= 64
            ? stackalloc SimScheduleCandidate[count]
            : new SimScheduleCandidate[count];
        for (var i = 0; i < count; i++)
        {
            var ready = readyQueue[i];
            candidates[i] = new SimScheduleCandidate(ready.LaneId, ready.Host?.HostId ?? 0);
        }

        var chosen = controller.Choose(candidates, isSyncPreemption: false, SimContext.CurrentLaneId);
        _dependencyTracker?.RecordDecision(controller.ObservedPoints.Count - 1, chosen, isSyncPreemption: false, candidates);
        return chosen;
    }

    public int ChooseSyncPreemption(List<SimReadyItem> readyQueue)
    {
        if (_controller is not { } controller)
        {
            return 0;
        }

        var count = readyQueue.Count + 1;
        Span<SimScheduleCandidate> candidates = count <= 64
            ? stackalloc SimScheduleCandidate[count]
            : new SimScheduleCandidate[count];
        var currentLaneId = SimContext.CurrentLaneId;
        candidates[0] = new SimScheduleCandidate(currentLaneId, SimContext.CurrentHost?.HostId ?? 0);
        for (var i = 0; i < readyQueue.Count; i++)
        {
            var ready = readyQueue[i];
            candidates[i + 1] = new SimScheduleCandidate(ready.LaneId, ready.Host?.HostId ?? 0);
        }

        var chosen = controller.Choose(candidates, isSyncPreemption: true, currentLaneId);
        _dependencyTracker?.RecordDecision(controller.ObservedPoints.Count - 1, chosen, isSyncPreemption: true, candidates);
        return chosen;
    }
}
