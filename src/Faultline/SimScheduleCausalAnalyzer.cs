using System.Collections.Immutable;

namespace Faultline;

/// <summary>
/// Performs partial-order causal future and exclusive-enablement analysis over recorded
/// simulation steps for <see cref="SimScheduleDependencyReport"/>.
/// </summary>
internal static class SimScheduleCausalAnalyzer
{
    public static bool HasDuplicateCandidateLane(ImmutableArray<SimScheduleCandidate> candidates, int laneId)
    {
        var count = 0;
        for (var i = 0; i < candidates.Length; i++)
        {
            if (candidates[i].LaneId == laneId && ++count > 1)
            {
                return true;
            }
        }

        return false;
    }

    public static List<int> CollectCausalFutureSteps(
        ImmutableArray<SimScheduleStepSummary> steps,
        int seedStepIndex,
        bool treatSameHostAsDependent)
    {
        var seedStep = steps[seedStepIndex];
        var seedTicks = seedStep.VirtualTimeTicks;
        var futureSteps = new List<int> { seedStepIndex };
        var futureLanes = new HashSet<int> { seedStep.LaneId };
        AddWokenLanes(futureLanes, seedStep);

        for (var m = seedStepIndex + 1; m < steps.Length; m++)
        {
            var step = steps[m];
            if (step.VirtualTimeTicks != seedTicks)
            {
                break;
            }

            if (futureLanes.Contains(step.LaneId)
                || ConflictsWithAnyStep(steps, step, futureSteps, treatSameHostAsDependent))
            {
                futureSteps.Add(m);
                futureLanes.Add(step.LaneId);
                AddWokenLanes(futureLanes, step);
            }
        }

        return futureSteps;
    }

    public static bool HasConflictRequiringBacktrackHere(
        ImmutableArray<SimScheduleStepSummary> steps,
        ImmutableArray<SimScheduleDependencyReport.DecisionRecord> decisions,
        SimScheduleDependencyReport.DecisionRecord decision,
        int endStepExclusive,
        int candidateLaneId,
        List<int> futureSteps,
        bool treatSameHostAsDependent)
    {
        var startStep = decision.StepIndex;
        var dependentOnStart = ComputeDependentOnStart(steps, startStep, endStepExclusive, treatSameHostAsDependent);

        for (var offset = 0; offset < dependentOnStart.Length; offset++)
        {
            var b = startStep + offset;
            if (!dependentOnStart[offset] && HasLaterDecisionWithCandidate(decisions, decision.DecisionIndex, b, candidateLaneId))
            {
                continue;
            }

            if (HasReversibleConflictWithBetween(steps, decision, b, endStepExclusive, futureSteps, treatSameHostAsDependent))
            {
                return true;
            }
        }

        return false;
    }

    private static bool[] ComputeDependentOnStart(
        ImmutableArray<SimScheduleStepSummary> steps,
        int startStep,
        int endStepExclusive,
        bool treatSameHostAsDependent)
    {
        var intervalLength = endStepExclusive - startStep;
        var dependentOnStart = new bool[intervalLength];
        dependentOnStart[0] = true;

        for (var offset = 1; offset < intervalLength; offset++)
        {
            var step = steps[startStep + offset];
            for (var prev = 0; prev < offset; prev++)
            {
                if (dependentOnStart[prev] && step.ConflictsWith(steps[startStep + prev], treatSameHostAsDependent))
                {
                    dependentOnStart[offset] = true;
                    break;
                }
            }
        }

        return dependentOnStart;
    }

    private static bool HasReversibleConflictWithBetween(
        ImmutableArray<SimScheduleStepSummary> steps,
        SimScheduleDependencyReport.DecisionRecord decision,
        int betweenStepIndex,
        int endStepExclusive,
        List<int> futureSteps,
        bool treatSameHostAsDependent)
    {
        var between = steps[betweenStepIndex];
        List<int>? deferredConflictIndices = null;

        for (var f = 0; f < futureSteps.Count; f++)
        {
            var futureStepIndex = futureSteps[f];
            if (!between.ConflictsWith(steps[futureStepIndex], treatSameHostAsDependent))
            {
                continue;
            }

            if (futureStepIndex == endStepExclusive)
            {
                return true;
            }

            deferredConflictIndices ??= [];
            deferredConflictIndices.Add(futureStepIndex);
        }

        if (deferredConflictIndices is not null
            && HasNonExclusiveFutureConflict(steps, decision, betweenStepIndex, deferredConflictIndices))
        {
            return true;
        }

        if (between.EnqueuedWork && steps[endStepExclusive].EnqueuedWorkCount >= 2)
        {
            return HasCrossTickFollowUpConflict(steps, betweenStepIndex, endStepExclusive, treatSameHostAsDependent);
        }

        return false;
    }

    private static bool HasCrossTickFollowUpConflict(
        ImmutableArray<SimScheduleStepSummary> steps,
        int betweenStepIndex,
        int candidateStepIndex,
        bool treatSameHostAsDependent)
    {
        var betweenFollowUp = CollectCrossTickFollowUpSteps(steps, betweenStepIndex, treatSameHostAsDependent);
        if (betweenFollowUp.Count == 0)
        {
            return false;
        }

        var candidateFollowUp = CollectCrossTickFollowUpSteps(steps, candidateStepIndex, treatSameHostAsDependent);
        if (candidateFollowUp.Count == 0)
        {
            return false;
        }

        for (var i = 0; i < betweenFollowUp.Count; i++)
        {
            var betweenStep = steps[betweenFollowUp[i]];
            for (var j = 0; j < candidateFollowUp.Count; j++)
            {
                if (betweenStep.ConflictsWith(steps[candidateFollowUp[j]], treatSameHostAsDependent))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static List<int> CollectCrossTickFollowUpSteps(
        ImmutableArray<SimScheduleStepSummary> steps,
        int seedStepIndex,
        bool treatSameHostAsDependent)
    {
        var seedStep = steps[seedStepIndex];
        var followUpSteps = new List<int>();
        var followUpLanes = new HashSet<int>();
        if (seedStep.LaneId > 0)
        {
            followUpLanes.Add(seedStep.LaneId);
        }

        AddWokenLanes(followUpLanes, seedStep);

        for (var m = seedStepIndex + 1; m < steps.Length; m++)
        {
            var step = steps[m];
            if (followUpLanes.Contains(step.LaneId)
                || (followUpSteps.Count > 0 && ConflictsWithAnyStep(steps, step, followUpSteps, treatSameHostAsDependent)))
            {
                followUpSteps.Add(m);
                if (step.LaneId > 0)
                {
                    followUpLanes.Add(step.LaneId);
                }

                AddWokenLanes(followUpLanes, step);
            }
        }

        return followUpSteps;
    }

    private static bool HasNonExclusiveFutureConflict(
        ImmutableArray<SimScheduleStepSummary> steps,
        SimScheduleDependencyReport.DecisionRecord decision,
        int betweenStepIndex,
        List<int> conflictStepIndices)
    {
        var between = steps[betweenStepIndex];
        var externallyEnabled = BuildExternallyEnabledLanes(steps, decision, betweenStepIndex, between.LaneId);
        var exclusiveByBetween = new HashSet<int>();

        if (between.LaneId > 0 && between.EnqueuedWork && !externallyEnabled.Contains(between.LaneId))
        {
            exclusiveByBetween.Add(between.LaneId);
        }

        AddExclusiveWokenLanes(exclusiveByBetween, externallyEnabled, between);

        var nextConflictPos = 0;
        var lastConflictStep = conflictStepIndices[^1];
        for (var k = betweenStepIndex + 1; k <= lastConflictStep; k++)
        {
            var step = steps[k];
            var sameTick = step.VirtualTimeTicks == between.VirtualTimeTicks;
            var stepIsExclusive = sameTick
                && !step.IsTimerStep
                && step.LaneId > 0
                && exclusiveByBetween.Contains(step.LaneId)
                && !externallyEnabled.Contains(step.LaneId);

            if (k == conflictStepIndices[nextConflictPos])
            {
                if (!stepIsExclusive)
                {
                    return true;
                }

                nextConflictPos++;
                if (nextConflictPos >= conflictStepIndices.Count)
                {
                    return false;
                }
            }

            if (!sameTick)
            {
                exclusiveByBetween.Clear();
                continue;
            }

            if (stepIsExclusive)
            {
                AddExclusiveWokenLanes(exclusiveByBetween, externallyEnabled, step);
            }
            else
            {
                MarkExternalStepOutputs(exclusiveByBetween, externallyEnabled, step);
            }
        }

        return false;
    }

    private static HashSet<int> BuildExternallyEnabledLanes(
        ImmutableArray<SimScheduleStepSummary> steps,
        SimScheduleDependencyReport.DecisionRecord decision,
        int betweenStepIndex,
        int betweenLaneId)
    {
        var externallyEnabled = new HashSet<int>();
        var candidates = decision.Candidates;
        var betweenIsDuplicated = betweenLaneId > 0 && HasDuplicateCandidateLane(candidates, betweenLaneId);

        for (var i = 0; i < candidates.Length; i++)
        {
            var laneId = candidates[i].LaneId;
            if (laneId > 0 && (laneId != betweenLaneId || betweenIsDuplicated))
            {
                externallyEnabled.Add(laneId);
            }
        }

        for (var p = decision.StepIndex; p < betweenStepIndex; p++)
        {
            var prior = steps[p];
            if (prior.EnqueuedWork && prior.LaneId > 0)
            {
                externallyEnabled.Add(prior.LaneId);
            }

            var woken = prior.WokenLanes;
            for (var i = 0; i < woken.Length; i++)
            {
                if (woken[i] > 0)
                {
                    externallyEnabled.Add(woken[i]);
                }
            }
        }

        return externallyEnabled;
    }

    private static void AddExclusiveWokenLanes(
        HashSet<int> exclusiveByBetween,
        HashSet<int> externallyEnabled,
        SimScheduleStepSummary step)
    {
        var woken = step.WokenLanes;
        for (var i = 0; i < woken.Length; i++)
        {
            var laneId = woken[i];
            if (laneId > 0 && !externallyEnabled.Contains(laneId))
            {
                exclusiveByBetween.Add(laneId);
            }
        }
    }

    private static void MarkExternalStepOutputs(
        HashSet<int> exclusiveByBetween,
        HashSet<int> externallyEnabled,
        SimScheduleStepSummary step)
    {
        if (step.EnqueuedWork && step.LaneId > 0)
        {
            exclusiveByBetween.Remove(step.LaneId);
            externallyEnabled.Add(step.LaneId);
        }

        var woken = step.WokenLanes;
        for (var i = 0; i < woken.Length; i++)
        {
            var laneId = woken[i];
            if (laneId > 0)
            {
                exclusiveByBetween.Remove(laneId);
                externallyEnabled.Add(laneId);
            }
        }
    }

    private static bool ConflictsWithAnyStep(
        ImmutableArray<SimScheduleStepSummary> steps,
        SimScheduleStepSummary step,
        List<int> stepIndices,
        bool treatSameHostAsDependent)
    {
        for (var i = 0; i < stepIndices.Count; i++)
        {
            if (step.ConflictsWith(steps[stepIndices[i]], treatSameHostAsDependent))
            {
                return true;
            }
        }

        return false;
    }

    private static void AddWokenLanes(HashSet<int> lanes, SimScheduleStepSummary step)
    {
        var woken = step.WokenLanes;
        for (var i = 0; i < woken.Length; i++)
        {
            lanes.Add(woken[i]);
        }
    }

    private static bool HasLaterDecisionWithCandidate(
        ImmutableArray<SimScheduleDependencyReport.DecisionRecord> decisions,
        int afterDecisionIndex,
        int stepIndex,
        int candidateLaneId)
    {
        for (var d = afterDecisionIndex + 1; d < decisions.Length; d++)
        {
            var dec = decisions[d];
            if (dec.StepIndex != stepIndex)
            {
                if (dec.StepIndex > stepIndex)
                {
                    break;
                }

                continue;
            }

            for (var c = 1; c < dec.Candidates.Length; c++)
            {
                if (dec.Candidates[c].LaneId == candidateLaneId)
                {
                    return true;
                }
            }
        }

        return false;
    }
}
