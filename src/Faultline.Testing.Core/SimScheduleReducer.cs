namespace Faultline.Testing;

/// <summary>
/// DPOR-style schedule-space reduction heuristics for bounded-preemption exploration:
/// (1) same-lane / duplicate-lane-alternative pruning,
/// (2) commuting disjoint-host/lane symmetry canonicalization, and
/// (3) post-prefix execution-fingerprint subtree deduplication.
/// </summary>
internal sealed class SimScheduleReducer
{
    private readonly HashSet<(int Depth, ulong Fingerprint)> _seenSubtrees = [];

    public int PrunedCount { get; private set; }

    public bool ShouldExpandSubtree(int depth, ulong executionFingerprint)
    {
        if (executionFingerprint == 0)
        {
            return true;
        }

        if (_seenSubtrees.Add((depth, executionFingerprint)))
        {
            return true;
        }

        PrunedCount++;
        return false;
    }

    public void EnqueueReducedChildren(
        SimScheduleId parent,
        IReadOnlyList<SimScheduleDecisionPoint> observed,
        Queue<SimScheduleId> nextFrontier)
    {
        var minDecisionIndex = parent.PreemptionCount > 0
            ? parent.Preemptions[^1].DecisionIndex + 1
            : 0;

        SimScheduleDecisionPoint? lastPreemptionPoint = null;
        var lastDefaultLane = -1;
        var lastDefaultHost = 0;
        var lastChosenLane = -1;
        var lastChosenHost = 0;

        if (parent.PreemptionCount > 0)
        {
            var lastDecision = parent.Preemptions[^1];
            for (var i = 0; i < observed.Count; i++)
            {
                if (observed[i].DecisionIndex == lastDecision.DecisionIndex)
                {
                    lastPreemptionPoint = observed[i];
                    (lastDefaultLane, lastDefaultHost) = ResolveChoiceIdentity(observed[i], choiceIndex: 0);
                    (lastChosenLane, lastChosenHost) = ResolveChoiceIdentity(observed[i], lastDecision.ChoiceIndex);
                    break;
                }
            }
        }

        for (var i = 0; i < observed.Count; i++)
        {
            var dp = observed[i];
            if (dp.DecisionIndex < minDecisionIndex || dp.ChoiceCount <= 1)
            {
                continue;
            }

            var hasLaneMetadata = !dp.ChoiceLaneIds.IsDefaultOrEmpty;
            var (defaultLane, defaultHost) = hasLaneMetadata
                ? ResolveChoiceIdentity(dp, choiceIndex: 0)
                : (-1, 0);

            HashSet<(int Lane, int Host)>? seenAlternatives = null;
            for (var choice = 1; choice < dp.ChoiceCount; choice++)
            {
                if (hasLaneMetadata)
                {
                    var (candidateLane, candidateHost) = ResolveChoiceIdentity(dp, choice);

                    // Rule 1a: Prune switching to the same (lane, host) as the default choice (e.g. self-yield on Sim.Yield).
                    if (candidateLane == defaultLane && candidateHost == defaultHost)
                    {
                        PrunedCount++;
                        continue;
                    }

                    // Rule 1b: Prune duplicate ready items belonging to an already-queued alternative (lane, host).
                    seenAlternatives ??= [];
                    if (!seenAlternatives.Add((candidateLane, candidateHost)))
                    {
                        PrunedCount++;
                        continue;
                    }

                    // Rule 2: Commuting disjoint-host/lane symmetry breaking across consecutive preemptions.
                    if (lastPreemptionPoint is { } prev
                        && ShouldPruneCommutingPair(
                            prev.DecisionIndex,
                            lastDefaultLane,
                            lastDefaultHost,
                            lastChosenLane,
                            lastChosenHost,
                            dp.DecisionIndex,
                            defaultLane,
                            defaultHost,
                            candidateLane,
                            candidateHost,
                            observed))
                    {
                        PrunedCount++;
                        continue;
                    }
                }

                nextFrontier.Enqueue(parent.WithAdditionalPreemption(dp.DecisionIndex, choice));
            }
        }
    }

    private static bool ShouldPruneCommutingPair(
        int prevDecisionIndex,
        int prevDefaultLane,
        int prevDefaultHost,
        int prevChosenLane,
        int prevChosenHost,
        int currDecisionIndex,
        int currDefaultLane,
        int currDefaultHost,
        int currChosenLane,
        int currChosenHost,
        IReadOnlyList<SimScheduleDecisionPoint> observed)
    {
        if (!AreDisjointNonZeroPairs(prevDefaultHost, prevChosenHost, currDefaultHost, currChosenHost))
        {
            return false;
        }

        if (!AreDisjointPairs(prevDefaultLane, prevChosenLane, currDefaultLane, currChosenLane))
        {
            return false;
        }

        if (HasInterveningCoupling(prevDecisionIndex, prevDefaultHost, prevChosenHost, currDecisionIndex, currDefaultHost, currChosenHost, observed))
        {
            return false;
        }

        // Canonicalize independent host pairs so (A, B) is explored once instead of both (A, B) and (B, A).
        var prevKey = Math.Min(prevDefaultHost, prevChosenHost);
        var currKey = Math.Min(currDefaultHost, currChosenHost);
        return prevKey > currKey;
    }

    private static bool AreDisjointNonZeroPairs(int a1, int a2, int b1, int b2)
        => a1 > 0 && a2 > 0 && b1 > 0 && b2 > 0 && AreDisjointPairs(a1, a2, b1, b2);

    private static bool AreDisjointPairs(int a1, int a2, int b1, int b2)
        => a1 != b1 && a1 != b2 && a2 != b1 && a2 != b2;

    private static bool HasInterveningCoupling(
        int prevDecisionIndex,
        int prevHostA,
        int prevHostB,
        int currDecisionIndex,
        int currHostA,
        int currHostB,
        IReadOnlyList<SimScheduleDecisionPoint> observed)
    {
        for (var i = 0; i < observed.Count; i++)
        {
            var mid = observed[i];
            if (mid.DecisionIndex <= prevDecisionIndex || mid.DecisionIndex >= currDecisionIndex)
            {
                continue;
            }

            // A sync preemption actively occurring between one host of prev and one host of curr couples them.
            if (mid.IsSyncPreemption && mid.ActiveHostId > 0)
            {
                var activeInPrev = mid.ActiveHostId == prevHostA || mid.ActiveHostId == prevHostB;
                var activeInCurr = mid.ActiveHostId == currHostA || mid.ActiveHostId == currHostB;
                if (activeInPrev && activeInCurr)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static (int LaneId, int HostId) ResolveChoiceIdentity(SimScheduleDecisionPoint dp, int choiceIndex)
    {
        if (dp.IsSyncPreemption)
        {
            if (choiceIndex == 0)
            {
                return (dp.ActiveLaneId, dp.ActiveHostId);
            }

            var idx = choiceIndex - 1;
            return idx < dp.ChoiceLaneIds.Length
                ? (dp.ChoiceLaneIds[idx], dp.ChoiceHostIds[idx])
                : (-1, 0);
        }

        return choiceIndex < dp.ChoiceLaneIds.Length
            ? (dp.ChoiceLaneIds[choiceIndex], dp.ChoiceHostIds[choiceIndex])
            : (-1, 0);
    }
}
