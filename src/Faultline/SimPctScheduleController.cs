using System.Globalization;

namespace Faultline;

/// <summary>
/// Probabilistic Concurrency Testing (PCT) priority-change depth scheduler (Burckhardt et al., ASPLOS 2010).
/// Assigns each logical task lane a unique deterministic initial priority and lowers the active lane's
/// priority at <c>PriorityChangeDepth - 1</c> randomly chosen decision points. Records every non-default
/// choice so any discovered failure is immediately replayable as a standard <see cref="SimScheduleId"/>.
/// </summary>
internal sealed class SimPctScheduleController : ISimScheduleController
{
    private readonly SimEngine _engine;
    private readonly SimPctOptions _options;
    private readonly SimRandom _pctRandom;
    private readonly Dictionary<int, int> _changePoints;
    private readonly Dictionary<int, long> _lanePriorities = [];
    private readonly HashSet<long> _usedPriorities = [];
    private readonly List<SimScheduleDecisionPoint> _observedPoints = [];
    private readonly List<SimScheduleDecision> _recordedDecisions = [];
    private readonly long _minInitialPriority;
    private int _nextDecisionIndex;

    public SimPctScheduleController(SimEngine engine, SimPctOptions options)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(options.PriorityChangeDepth, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.EstimatedDecisionPoints, 1);

        _engine = engine;
        _options = options;
        _pctRandom = new SimRandom(options.ScheduleSeed);

        var changeCount = Math.Min(options.PriorityChangeDepth - 1, options.EstimatedDecisionPoints);
        _minInitialPriority = changeCount + 1L;
        _changePoints = SampleChangePoints(changeCount, options.EstimatedDecisionPoints, _pctRandom);
    }

    public SimScheduleId? ActiveSchedule => null;

    public SimScheduleId ExecutedSchedule => new(_engine.Seed, _recordedDecisions, allowRepeatedSyncPreemptions: true);

    public bool AllowRepeatedSyncPreemptions => true;

    public IReadOnlyList<SimScheduleDecisionPoint> ObservedPoints => _observedPoints;

    public void RecordStart()
    {
        _engine.RecordTrace(
            hostName: null,
            "schedule",
            string.Create(
                CultureInfo.InvariantCulture,
                $"pct depth={_options.PriorityChangeDepth} est={_options.EstimatedDecisionPoints} pctSeed={_options.ScheduleSeed}"));
    }

    public int Choose(
        ReadOnlySpan<SimScheduleCandidate> candidates,
        bool isSyncPreemption,
        int currentLaneId,
        string? detail = null)
    {
        var choiceCount = candidates.Length;
        var decisionIndex = _nextDecisionIndex++;
        _observedPoints.Add(new SimScheduleDecisionPoint(decisionIndex, choiceCount, isSyncPreemption));

        EnsurePriorities(candidates, currentLaneId);

        if (_changePoints.TryGetValue(decisionIndex, out var loweredPriority))
        {
            ApplyPriorityChange(decisionIndex, candidates, loweredPriority);
        }

        var chosen = SelectHighestPriorityIndex(candidates);
        if (chosen > 0)
        {
            _recordedDecisions.Add(new SimScheduleDecision(decisionIndex, chosen));
            var kind = isSyncPreemption ? "sync-yield" : "ready-queue";
            var suffix = string.IsNullOrEmpty(detail) ? string.Empty : $" ({detail})";
            _engine.RecordTrace(
                SimContext.CurrentHost?.Name,
                "preempt",
                string.Create(CultureInfo.InvariantCulture, $"decision #{decisionIndex} [{kind}, pct]: chose {chosen}/{choiceCount}{suffix}"));
        }

        return chosen;
    }

    private void EnsurePriorities(ReadOnlySpan<SimScheduleCandidate> candidates, int currentLaneId)
    {
        if (currentLaneId > 0)
        {
            GetOrAssignPriority(currentLaneId);
        }

        for (var i = 0; i < candidates.Length; i++)
        {
            var laneId = candidates[i].LaneId;
            if (laneId > 0)
            {
                GetOrAssignPriority(laneId);
            }
        }
    }

    private void ApplyPriorityChange(
        int decisionIndex,
        ReadOnlySpan<SimScheduleCandidate> candidates,
        int loweredPriority)
    {
        var targetLane = candidates[SelectHighestPriorityIndex(candidates)].LaneId;
        if (targetLane <= 0)
        {
            return;
        }

        _lanePriorities[targetLane] = loweredPriority;
        _engine.RecordTrace(
            SimContext.CurrentHost?.Name,
            "pct",
            string.Create(CultureInfo.InvariantCulture, $"decision #{decisionIndex}: lowered lane #{targetLane} priority to {loweredPriority}"));
    }

    private int SelectHighestPriorityIndex(ReadOnlySpan<SimScheduleCandidate> candidates)
    {
        var bestIndex = 0;
        var bestPriority = GetPriorityOrZero(candidates[0].LaneId);

        for (var i = 1; i < candidates.Length; i++)
        {
            var priority = GetPriorityOrZero(candidates[i].LaneId);
            if (priority > bestPriority)
            {
                bestPriority = priority;
                bestIndex = i;
            }
        }

        return bestIndex;
    }

    private long GetPriorityOrZero(int laneId)
        => laneId > 0 ? GetOrAssignPriority(laneId) : 0L;

    private long GetOrAssignPriority(int laneId)
    {
        if (_lanePriorities.TryGetValue(laneId, out var existing))
        {
            return existing;
        }

        long priority;
        do
        {
            priority = _minInitialPriority + (_pctRandom.NextInt64() >> 1);
        }
        while (!_usedPriorities.Add(priority));

        _lanePriorities[laneId] = priority;
        return priority;
    }

    private static Dictionary<int, int> SampleChangePoints(int changeCount, int estimatedDecisions, SimRandom rng)
    {
        var points = new Dictionary<int, int>(changeCount);
        if (changeCount <= 0)
        {
            return points;
        }

        if (changeCount <= estimatedDecisions / 2)
        {
            for (var i = 0; i < changeCount; i++)
            {
                int index;
                do
                {
                    index = rng.NextInt(estimatedDecisions);
                }
                while (points.ContainsKey(index));

                points[index] = i + 1;
            }

            return points;
        }

        var pool = new int[estimatedDecisions];
        for (var i = 0; i < pool.Length; i++)
        {
            pool[i] = i;
        }

        for (var i = 0; i < changeCount; i++)
        {
            var swapIdx = rng.NextInt(i, pool.Length);
            (pool[i], pool[swapIdx]) = (pool[swapIdx], pool[i]);
            points[pool[i]] = i + 1;
        }

        return points;
    }
}
