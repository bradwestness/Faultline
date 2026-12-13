using System.Collections.Immutable;
using System.Runtime.CompilerServices;

namespace Faultline;

/// <summary>
/// Records per-step resource accesses, lane wakeups, and decision candidates during
/// a simulation run when <see cref="SimWorldOptions.TrackScheduleDependencies"/> is enabled.
/// </summary>
internal sealed class SimScheduleDependencyTracker
{
    private sealed class MutableStep(int stepIndex, int laneId, int hostId, long virtualTimeTicks)
    {
        public int StepIndex { get; } = stepIndex;

        public int LaneId { get; } = laneId;

        public int HostId { get; } = hostId;

        public long VirtualTimeTicks { get; } = virtualTimeTicks;

        public bool HasSyncPreemption { get; set; }

        public int EnqueuedWorkCount { get; set; }

        public bool IsTimerStep { get; init; }

        public List<SimResourceAccess>? Resources { get; set; }

        public List<int>? WokenLanes { get; set; }

        public void AddResource(long key, bool isWrite)
        {
            Resources ??= [];
            for (var i = 0; i < Resources.Count; i++)
            {
                if (Resources[i].Key == key)
                {
                    if (isWrite && !Resources[i].IsWrite)
                    {
                        Resources[i] = new SimResourceAccess(key, IsWrite: true);
                    }

                    return;
                }
            }

            Resources.Add(new SimResourceAccess(key, isWrite));
        }

        public void AddWokenLane(int laneId)
        {
            if (laneId <= 0 || laneId == LaneId)
            {
                return;
            }

            WokenLanes ??= [];
            if (!WokenLanes.Contains(laneId))
            {
                WokenLanes.Add(laneId);
            }
        }

        public SimScheduleStepSummary ToSummary()
            => new(
                StepIndex,
                LaneId,
                HostId,
                VirtualTimeTicks,
                HasSyncPreemption,
                EnqueuedWorkCount,
                IsTimerStep,
                Resources is null ? [] : [.. Resources],
                WokenLanes is null ? [] : [.. WokenLanes]);
    }

    internal sealed class MutableDecision(
        int decisionIndex,
        int chosenIndex,
        bool isSyncPreemption,
        int enclosingStepIndex,
        SimScheduleCandidate[] candidates)
    {
        public int DecisionIndex { get; } = decisionIndex;

        public int ChosenIndex { get; } = chosenIndex;

        public bool IsSyncPreemption { get; } = isSyncPreemption;

        public int EnclosingStepIndex { get; } = enclosingStepIndex;

        public SimScheduleCandidate[] Candidates { get; } = candidates;

        public int StepIndex { get; set; } = -1;
    }

    private readonly List<MutableStep> _steps = [];
    private readonly List<MutableDecision> _decisions = [];
    private readonly ConditionalWeakTable<object, StrongBox<long>> _objectIds = [];
    private long _nextResourceId;
    private int _activeStepIndex = -1;
    private int _outermostActiveStepIndex = -1;
    private int _pendingDecisionIndex = -1;

    public long AllocateResourceId() => ++_nextResourceId;

    public long GetOrAssignObjectResourceId(object instance)
    {
        if (_objectIds.TryGetValue(instance, out var existing))
        {
            return existing.Value;
        }

        var id = AllocateResourceId();
        _objectIds.Add(instance, new StrongBox<long>(id));
        return id;
    }

    public int BeginStep(int laneId, int hostId, long virtualTimeTicks, bool isSyncPreemptionStep, bool isTimerStep)
    {
        var previous = _activeStepIndex;
        var stepIndex = _steps.Count;
        var step = new MutableStep(stepIndex, laneId, hostId, virtualTimeTicks)
        {
            HasSyncPreemption = isSyncPreemptionStep,
            IsTimerStep = isTimerStep,
        };
        _steps.Add(step);
        _activeStepIndex = stepIndex;
        if (previous < 0)
        {
            _outermostActiveStepIndex = stepIndex;
        }

        if (_pendingDecisionIndex >= 0 && _pendingDecisionIndex < _decisions.Count)
        {
            _decisions[_pendingDecisionIndex].StepIndex = stepIndex;
            _pendingDecisionIndex = -1;
        }

        return previous;
    }

    public void EndStep(int previousStepIndex)
    {
        _activeStepIndex = previousStepIndex;
        if (_activeStepIndex < 0)
        {
            _outermostActiveStepIndex = -1;
        }
    }

    public void RecordDecision(
        int decisionIndex,
        int chosenIndex,
        bool isSyncPreemption,
        ReadOnlySpan<SimScheduleCandidate> candidates)
    {
        var entry = new MutableDecision(
            decisionIndex,
            chosenIndex,
            isSyncPreemption,
            _outermostActiveStepIndex,
            candidates.ToArray());
        if (isSyncPreemption)
        {
            if (_activeStepIndex >= 0)
            {
                _steps[_activeStepIndex].HasSyncPreemption = true;
                _steps[_activeStepIndex].AddResource(SimResourceKeys.SyncMemory, isWrite: true);
            }

            if (chosenIndex == 0)
            {
                entry.StepIndex = _activeStepIndex;
                _pendingDecisionIndex = -1;
            }
            else
            {
                _pendingDecisionIndex = _decisions.Count;
            }
        }
        else
        {
            _pendingDecisionIndex = _decisions.Count;
        }

        _decisions.Add(entry);
    }

    public void RecordSyncPreemptionTouch()
    {
        if (_activeStepIndex >= 0)
        {
            _steps[_activeStepIndex].HasSyncPreemption = true;
            _steps[_activeStepIndex].AddResource(SimResourceKeys.SyncMemory, isWrite: true);
        }
    }

    public void RecordResourceAccess(long key, bool isWrite)
    {
        if (_activeStepIndex >= 0)
        {
            _steps[_activeStepIndex].AddResource(key, isWrite);
        }
    }

    public void RecordWorkEnqueued()
    {
        if (_activeStepIndex >= 0)
        {
            _steps[_activeStepIndex].EnqueuedWorkCount++;
        }
    }

    public void RecordLaneWakeup(int targetLaneId)
    {
        if (_activeStepIndex >= 0)
        {
            _steps[_activeStepIndex].AddWokenLane(targetLaneId);
        }
    }

    public SimScheduleDependencyReport BuildReport()
    {
        var stepsBuilder = ImmutableArray.CreateBuilder<SimScheduleStepSummary>(_steps.Count);
        for (var i = 0; i < _steps.Count; i++)
        {
            stepsBuilder.Add(_steps[i].ToSummary());
        }

        var decisionsBuilder = ImmutableArray.CreateBuilder<SimScheduleDependencyReport.DecisionRecord>(_decisions.Count);
        for (var i = 0; i < _decisions.Count; i++)
        {
            var d = _decisions[i];
            decisionsBuilder.Add(new SimScheduleDependencyReport.DecisionRecord(
                d.DecisionIndex,
                d.StepIndex,
                d.EnclosingStepIndex,
                d.ChosenIndex,
                d.IsSyncPreemption,
                [.. d.Candidates]));
        }

        return new SimScheduleDependencyReport(stepsBuilder.MoveToImmutable(), decisionsBuilder.MoveToImmutable());
    }
}
