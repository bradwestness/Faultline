using System.Collections.Immutable;

namespace Faultline;

/// <summary>
/// Immutable summary of a single executed simulation step's observed scheduling dependencies
/// (lane, host, synchronous preemption usage, resource reads/writes, and woken lanes),
/// used by dynamic partial-order reduction (DPOR) and sleep-set pruning.
/// </summary>
public sealed class SimScheduleStepSummary
{
    private readonly ImmutableArray<SimResourceAccess> _resources;
    private readonly ImmutableArray<int> _wokenLanes;

    internal SimScheduleStepSummary(
        int stepIndex,
        int laneId,
        int hostId,
        long virtualTimeTicks,
        bool hasSyncPreemption,
        int enqueuedWorkCount,
        bool isTimerStep,
        ImmutableArray<SimResourceAccess> resources,
        ImmutableArray<int> wokenLanes)
    {
        StepIndex = stepIndex;
        LaneId = laneId;
        HostId = hostId;
        VirtualTimeTicks = virtualTimeTicks;
        HasSyncPreemption = hasSyncPreemption;
        EnqueuedWorkCount = enqueuedWorkCount;
        IsTimerStep = isTimerStep;
        _resources = resources;
        _wokenLanes = wokenLanes;
    }

    public int StepIndex { get; }

    public int LaneId { get; }

    public int HostId { get; }

    public long VirtualTimeTicks { get; }

    public bool HasSyncPreemption { get; }

    public bool EnqueuedWork => EnqueuedWorkCount > 0;

    internal int EnqueuedWorkCount { get; }

    internal bool IsTimerStep { get; }

    internal ImmutableArray<SimResourceAccess> Resources => _resources;

    internal ImmutableArray<int> WokenLanes => _wokenLanes;

    /// <summary>
    /// Returns <see langword="true"/> when this step and <paramref name="other"/> may conflict
    /// and therefore do not commute under partial-order reduction.
    /// </summary>
    public bool ConflictsWith(SimScheduleStepSummary other, bool treatSameHostAsDependent)
    {
        ArgumentNullException.ThrowIfNull(other);

        if (LaneId == other.LaneId)
        {
            return true;
        }

        if (HasSyncPreemption || other.HasSyncPreemption)
        {
            return true;
        }

        if (treatSameHostAsDependent && HostId == other.HostId)
        {
            return true;
        }

        if (HasWakeupConflict(other))
        {
            return true;
        }

        if (HasHostLifecycleConflict(other))
        {
            return true;
        }

        return HasResourceConflict(other);
    }

    private bool HasHostLifecycleConflict(SimScheduleStepSummary other)
    {
        if (HostId > 0 && other.WritesResource(SimResourceKeys.ForHostLifecycle(HostId)))
        {
            return true;
        }

        return other.HostId > 0 && WritesResource(SimResourceKeys.ForHostLifecycle(other.HostId));
    }

    private bool WritesResource(long key)
    {
        for (var i = 0; i < _resources.Length; i++)
        {
            if (_resources[i].Key == key && _resources[i].IsWrite)
            {
                return true;
            }
        }

        return false;
    }

    private bool HasWakeupConflict(SimScheduleStepSummary other)
    {
        for (var i = 0; i < _wokenLanes.Length; i++)
        {
            var woken = _wokenLanes[i];
            if (woken == other.LaneId || other._wokenLanes.Contains(woken))
            {
                return true;
            }
        }

        return other._wokenLanes.Contains(LaneId);
    }

    private bool HasResourceConflict(SimScheduleStepSummary other)
    {
        if (_resources.IsEmpty || other._resources.IsEmpty)
        {
            return false;
        }

        for (var i = 0; i < _resources.Length; i++)
        {
            var a = _resources[i];
            for (var j = 0; j < other._resources.Length; j++)
            {
                var b = other._resources[j];
                if (a.Key == b.Key && (a.IsWrite || b.IsWrite))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
