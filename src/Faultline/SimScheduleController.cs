using System.Collections.Immutable;
using System.Globalization;

namespace Faultline;

/// <summary>
/// Drives deterministic scheduling choices for a scripted <see cref="SimScheduleId"/> on <see cref="SimEngine"/>
/// (both preemption-bounded and PCT priority-change depth schedules), records every observed branching
/// decision point with lane/host metadata, and maintains a rolling execution fingerprint for DPOR pruning.
/// </summary>
internal sealed class SimScheduleController
{
    private const ulong FnvOffsetBasis = 14695981039346656037UL;
    private const ulong FnvPrime = 1099511628211UL;

    private readonly SimEngine _engine;
    private readonly SimScheduleId _schedule;
    private readonly SimPctScheduler? _pctScheduler;
    private readonly List<SimScheduleDecisionPoint> _observedPoints = [];
    private int _nextDecisionIndex;
    private int _nextOverrideCursor;
    private ulong _executionFingerprint = FnvOffsetBasis;

    public SimScheduleController(SimEngine engine, SimScheduleId schedule)
    {
        _engine = engine;
        _schedule = schedule;
        if (schedule.Kind == SimScheduleKind.Pct)
        {
            _pctScheduler = new SimPctScheduler(engine, schedule.Seed, schedule.PctBugDepth, schedule.PctStepEstimate);
        }
    }

    public SimScheduleId Schedule => _schedule;

    public IReadOnlyList<SimScheduleDecisionPoint> ObservedPoints => _observedPoints;

    public ulong ExecutionFingerprint => _executionFingerprint;

    public void RecordStart()
    {
        _engine.RecordTrace(hostName: null, "schedule", $"schedule={_schedule.Format()}");
    }

    public int ChooseReady(List<SimEngine.ReadyItem> readyQueue)
    {
        var activeLaneId = SimContext.CurrentLaneId;
        var activeHostId = SimContext.CurrentHost?.HostId ?? 0;
        var choiceCount = readyQueue.Count;
        var decisionIndex = _nextDecisionIndex++;

        var chosen = _pctScheduler is not null
            ? _pctScheduler.ChooseReadyIndex(readyQueue, activeLaneId)
            : ChooseBoundedOverride(decisionIndex, choiceCount, isSyncPreemption: false);

        RecordDecisionPoint(decisionIndex, choiceCount, isSyncPreemption: false, activeLaneId, activeHostId, readyQueue, chosen);
        return chosen;
    }

    public int ChooseSyncPreemption(int activeLaneId, List<SimEngine.ReadyItem> readyQueue)
    {
        var activeHostId = SimContext.CurrentHost?.HostId ?? 0;
        var choiceCount = readyQueue.Count + 1;
        var decisionIndex = _nextDecisionIndex++;

        var chosen = _pctScheduler is not null
            ? _pctScheduler.ChooseSyncPreemption(activeLaneId, readyQueue)
            : ChooseBoundedOverride(decisionIndex, choiceCount, isSyncPreemption: true);

        RecordDecisionPoint(decisionIndex, choiceCount, isSyncPreemption: true, activeLaneId, activeHostId, readyQueue, chosen);
        return chosen;
    }

    private int ChooseBoundedOverride(int decisionIndex, int choiceCount, bool isSyncPreemption)
    {
        var chosen = 0;
        while (_nextOverrideCursor < _schedule.Preemptions.Count
            && _schedule.Preemptions[_nextOverrideCursor].DecisionIndex < decisionIndex)
        {
            _nextOverrideCursor++;
        }

        if (_nextOverrideCursor < _schedule.Preemptions.Count
            && _schedule.Preemptions[_nextOverrideCursor].DecisionIndex == decisionIndex)
        {
            var requested = _schedule.Preemptions[_nextOverrideCursor].ChoiceIndex;
            _nextOverrideCursor++;
            if (requested > 0 && requested < choiceCount)
            {
                chosen = requested;
                var kind = isSyncPreemption ? "sync-yield" : "ready-queue";
                _engine.RecordTrace(
                    SimContext.CurrentHost?.Name,
                    "preempt",
                    string.Create(CultureInfo.InvariantCulture, $"decision #{decisionIndex} [{kind}]: chose {chosen}/{choiceCount}"));
            }
        }

        return chosen;
    }

    private void RecordDecisionPoint(
        int decisionIndex,
        int choiceCount,
        bool isSyncPreemption,
        int activeLaneId,
        int activeHostId,
        List<SimEngine.ReadyItem> readyQueue,
        int chosen)
    {
        var laneIds = ImmutableArray.CreateBuilder<int>(readyQueue.Count);
        var hostIds = ImmutableArray.CreateBuilder<int>(readyQueue.Count);
        for (var i = 0; i < readyQueue.Count; i++)
        {
            laneIds.Add(readyQueue[i].LaneId);
            hostIds.Add(readyQueue[i].Host?.HostId ?? 0);
        }

        int chosenLaneId;
        int chosenHostId;
        if (isSyncPreemption)
        {
            if (chosen == 0)
            {
                chosenLaneId = activeLaneId;
                chosenHostId = activeHostId;
            }
            else
            {
                var item = readyQueue[chosen - 1];
                chosenLaneId = item.LaneId;
                chosenHostId = item.Host?.HostId ?? 0;
            }
        }
        else
        {
            var item = readyQueue[chosen];
            chosenLaneId = item.LaneId;
            chosenHostId = item.Host?.HostId ?? 0;
        }

        MixFingerprint(isSyncPreemption ? 1UL : 0UL);
        MixFingerprint(unchecked((ulong)activeLaneId));
        MixFingerprint(unchecked((ulong)activeHostId));
        MixFingerprint(unchecked((ulong)chosenLaneId));
        MixFingerprint(unchecked((ulong)chosenHostId));
        MixFingerprint(unchecked((ulong)choiceCount));

        _observedPoints.Add(new SimScheduleDecisionPoint(
            decisionIndex,
            choiceCount,
            isSyncPreemption,
            activeLaneId,
            activeHostId,
            laneIds.MoveToImmutable(),
            hostIds.MoveToImmutable(),
            _executionFingerprint));
    }

    private void MixFingerprint(ulong value)
    {
        _executionFingerprint ^= value;
        _executionFingerprint *= FnvPrime;
    }
}
