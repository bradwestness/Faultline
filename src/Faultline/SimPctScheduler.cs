using System.Globalization;

namespace Faultline;

/// <summary>
/// Probabilistic Concurrency Testing (PCT) priority-change depth scheduler (Burckhardt et al., ASPLOS 2010).
/// Assigns each concurrent task lane a random distinct initial priority and lowers the active lane's
/// priority at <c>bugDepth - 1</c> randomly sampled step change points, giving a provable lower bound
/// on exposing depth-<c>d</c> concurrency bugs without exhaustive preemption enumeration.
/// </summary>
internal sealed class SimPctScheduler
{
    private const ulong SeedDomainSeparator = 0x9E3779B97F4A7C15UL;

    private readonly SimEngine _engine;
    private readonly SimRandom _rng;
    private readonly Dictionary<int, int> _lanePriorities = [];
    private readonly HashSet<int> _assignedInitialPriorities = [];
    private readonly int[] _changePoints;
    private int _nextChangePointIndex;
    private int _nextDemotedPriority = -1;
    private int _observedSteps;

    public SimPctScheduler(SimEngine engine, ulong seed, int bugDepth, int stepEstimate)
    {
        _engine = engine;
        _rng = new SimRandom(seed ^ SeedDomainSeparator);

        var changeCount = Math.Max(0, bugDepth - 1);
        var maxStep = Math.Max(1, stepEstimate);
        _changePoints = new int[changeCount];
        for (var i = 0; i < changeCount; i++)
        {
            _changePoints[i] = _rng.NextInt(1, maxStep + 1);
        }

        Array.Sort(_changePoints);
    }

    public int ChooseReadyIndex(List<SimEngine.ReadyItem> readyQueue, int activeLaneId)
    {
        _observedSteps++;
        MaybeDemoteAtChangePoint(activeLaneId);

        var bestIndex = 0;
        var bestPriority = GetOrAssignPriority(readyQueue[0].LaneId);
        for (var i = 1; i < readyQueue.Count; i++)
        {
            var priority = GetOrAssignPriority(readyQueue[i].LaneId);
            if (priority > bestPriority)
            {
                bestPriority = priority;
                bestIndex = i;
            }
        }

        return bestIndex;
    }

    public int ChooseSyncPreemption(int activeLaneId, List<SimEngine.ReadyItem> readyQueue)
    {
        _observedSteps++;
        MaybeDemoteAtChangePoint(activeLaneId);

        var activePriority = GetOrAssignPriority(activeLaneId);
        var bestIndex = -1;
        var bestPriority = activePriority;

        for (var i = 0; i < readyQueue.Count; i++)
        {
            var candidateLane = readyQueue[i].LaneId;
            if (candidateLane == activeLaneId)
            {
                continue;
            }

            var priority = GetOrAssignPriority(candidateLane);
            if (priority > bestPriority)
            {
                bestPriority = priority;
                bestIndex = i;
            }
        }

        if (bestIndex >= 0)
        {
            _engine.RecordTrace(
                SimContext.CurrentHost?.Name,
                "pct",
                string.Create(CultureInfo.InvariantCulture, $"step #{_observedSteps} [sync-yield]: lane {activeLaneId} -> lane {readyQueue[bestIndex].LaneId} (prio {activePriority} < {bestPriority})"));
            return bestIndex + 1;
        }

        return 0;
    }

    private void MaybeDemoteAtChangePoint(int activeLaneId)
    {
        while (_nextChangePointIndex < _changePoints.Length
            && _changePoints[_nextChangePointIndex] <= _observedSteps)
        {
            _nextChangePointIndex++;
            var newPriority = _nextDemotedPriority--;
            _lanePriorities[activeLaneId] = newPriority;
            _engine.RecordTrace(
                SimContext.CurrentHost?.Name,
                "pct",
                string.Create(CultureInfo.InvariantCulture, $"step #{_observedSteps}: priority change demoted lane {activeLaneId} -> {newPriority}"));
        }
    }

    private int GetOrAssignPriority(int laneId)
    {
        if (_lanePriorities.TryGetValue(laneId, out var existing))
        {
            return existing;
        }

        int priority;
        do
        {
            priority = _rng.NextInt(1, int.MaxValue);
        }
        while (!_assignedInitialPriorities.Add(priority));

        _lanePriorities[laneId] = priority;
        return priority;
    }
}
