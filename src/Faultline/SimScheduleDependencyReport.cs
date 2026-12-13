using System.Collections.Immutable;

namespace Faultline;

/// <summary>
/// Immutable dependency and partial-order analysis report captured during a simulation run when
/// <see cref="SimWorldOptions.TrackScheduleDependencies"/> is enabled.
/// Used by dynamic partial-order reduction (DPOR) and sleep-set pruning to identify commutative
/// interleavings that can be skipped safely.
/// </summary>
public sealed class SimScheduleDependencyReport
{
    internal readonly record struct DecisionRecord(
        int DecisionIndex,
        int StepIndex,
        int EnclosingStepIndex,
        int ChosenIndex,
        bool IsSyncPreemption,
        ImmutableArray<SimScheduleCandidate> Candidates);

    private readonly ImmutableArray<SimScheduleStepSummary> _steps;
    private readonly ImmutableArray<DecisionRecord> _decisions;

    internal SimScheduleDependencyReport(
        ImmutableArray<SimScheduleStepSummary> steps,
        ImmutableArray<DecisionRecord> decisions)
    {
        _steps = steps;
        _decisions = decisions;
    }

    public int StepCount => _steps.Length;

    public int DecisionCount => _decisions.Length;

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="decisionIndex"/> was a synchronous
    /// <see cref="Sim.Yield"/> preemption point.
    /// </summary>
    public bool IsSyncPreemptionDecision(int decisionIndex)
        => decisionIndex >= 0 && decisionIndex < _decisions.Length && _decisions[decisionIndex].IsSyncPreemption;

    /// <summary>
    /// Returns the deterministic logical lane identifier for candidate <paramref name="choiceIndex"/>
    /// at <paramref name="decisionIndex"/>, or <c>0</c> if out of range.
    /// </summary>
    public int GetCandidateLaneId(int decisionIndex, int choiceIndex)
    {
        if (decisionIndex < 0 || decisionIndex >= _decisions.Length)
        {
            return 0;
        }

        var candidates = _decisions[decisionIndex].Candidates;
        return choiceIndex >= 0 && choiceIndex < candidates.Length
            ? candidates[choiceIndex].LaneId
            : 0;
    }

    /// <summary>
    /// Returns the executed <see cref="SimScheduleStepSummary"/> at <paramref name="decisionIndex"/>,
    /// or <see langword="null"/> if the decision did not execute a step.
    /// </summary>
    public SimScheduleStepSummary? GetExecutedStepSummary(int decisionIndex)
    {
        if (decisionIndex < 0 || decisionIndex >= _decisions.Length)
        {
            return null;
        }

        var stepIndex = _decisions[decisionIndex].StepIndex;
        return stepIndex >= 0 && stepIndex < _steps.Length
            ? _steps[stepIndex]
            : null;
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="laneId"/> appears at most once
    /// among the candidates at <paramref name="decisionIndex"/>, so sleep-set keying by lane
    /// cannot conflate distinct concurrent continuations sharing the same lane.
    /// </summary>
    public bool HasUniqueCandidateLane(int decisionIndex, int laneId)
    {
        if (laneId <= 0 || decisionIndex < 0 || decisionIndex >= _decisions.Length)
        {
            return false;
        }

        return !SimScheduleCausalAnalyzer.HasDuplicateCandidateLane(_decisions[decisionIndex].Candidates, laneId);
    }

    /// <summary>
    /// Determines whether taking alternative <paramref name="choiceIndex"/> at
    /// <paramref name="decisionIndex"/> can yield a non-equivalent interleaving (not provably
    /// commutative with the steps executed before the candidate ran, and not suppressed by
    /// <paramref name="sleepLanes"/>).
    /// </summary>
    public bool ShouldExploreBranch(
        int decisionIndex,
        int choiceIndex,
        bool treatSameHostAsDependent,
        IReadOnlyDictionary<int, SimScheduleStepSummary>? sleepLanes = null)
    {
        if (decisionIndex < 0 || decisionIndex >= _decisions.Length)
        {
            return true;
        }

        var decision = _decisions[decisionIndex];
        if (choiceIndex <= 0 || choiceIndex >= decision.Candidates.Length)
        {
            return false;
        }

        var candidate = decision.Candidates[choiceIndex];
        if (candidate.LaneId <= 0 || SimScheduleCausalAnalyzer.HasDuplicateCandidateLane(decision.Candidates, candidate.LaneId))
        {
            return true;
        }

        if (decision.IsSyncPreemption)
        {
            return true;
        }

        if (sleepLanes is not null && sleepLanes.ContainsKey(candidate.LaneId))
        {
            return false;
        }

        if (decision.StepIndex < 0 || decision.StepIndex >= _steps.Length)
        {
            return true;
        }

        var chosenCandidate = decision.Candidates[decision.ChosenIndex];
        if (candidate.LaneId == chosenCandidate.LaneId)
        {
            return true;
        }

        var candidateStepIndex = FindFirstStepForLane(decision.StepIndex + 1, candidate.LaneId);
        if (candidateStepIndex < 0)
        {
            return true;
        }

        if (_steps[candidateStepIndex].VirtualTimeTicks != _steps[decision.StepIndex].VirtualTimeTicks)
        {
            return true;
        }

        var causalFuture = SimScheduleCausalAnalyzer.CollectCausalFutureSteps(_steps, candidateStepIndex, treatSameHostAsDependent);
        return SimScheduleCausalAnalyzer.HasConflictRequiringBacktrackHere(
            _steps,
            _decisions,
            decision,
            candidateStepIndex,
            candidate.LaneId,
            causalFuture,
            treatSameHostAsDependent);
    }

    /// <summary>
    /// Advances a sleep set across all simulation steps executed between
    /// <paramref name="fromDecisionIndex"/> (inclusive) and <paramref name="toDecisionIndex"/>
    /// (exclusive), removing any sleeping lane that executed or conflicted with an executed step.
    /// </summary>
    public Dictionary<int, SimScheduleStepSummary>? AdvanceSleepSet(
        int fromDecisionIndex,
        int toDecisionIndex,
        IReadOnlyDictionary<int, SimScheduleStepSummary>? activeSleep,
        bool treatSameHostAsDependent)
    {
        if (activeSleep is null || activeSleep.Count == 0)
        {
            return null;
        }

        var (rangeStart, rangeEndExclusive) = ComputeSleepScanRange(fromDecisionIndex, toDecisionIndex);

        Dictionary<int, SimScheduleStepSummary>? remaining = null;
        foreach (var (laneId, summary) in activeSleep)
        {
            if (!IsWokenByInterval(laneId, summary, rangeStart, rangeEndExclusive, treatSameHostAsDependent))
            {
                remaining ??= [];
                remaining[laneId] = summary;
            }
        }

        return remaining;
    }

    private (int RangeStart, int RangeEndExclusive) ComputeSleepScanRange(int fromDecisionIndex, int toDecisionIndex)
    {
        var fromStep = ResolveStepIndex(fromDecisionIndex, fallback: 0);
        var fromEnclosing = ResolveEnclosingStepIndex(fromDecisionIndex);
        var toStep = toDecisionIndex < _decisions.Length
            ? ResolveStepIndex(toDecisionIndex, fallback: _steps.Length)
            : _steps.Length;

        var toIsNonPreemptedSyncYield = toDecisionIndex >= 0
            && toDecisionIndex < _decisions.Length
            && _decisions[toDecisionIndex].IsSyncPreemption
            && _decisions[toDecisionIndex].ChosenIndex == 0;

        var effectiveStart = fromEnclosing >= 0 ? Math.Min(fromStep, fromEnclosing) : fromStep;
        var effectiveEndExclusive = toIsNonPreemptedSyncYield ? toStep + 1 : toStep;

        if (effectiveEndExclusive > effectiveStart && toStep >= fromStep)
        {
            return (Math.Max(0, effectiveStart), Math.Min(_steps.Length, effectiveEndExclusive));
        }

        // Repeated mid-step sync yields (toStep == fromStep) or return from nested
        // sync preemption (toStep < fromStep): scan the inclusive span covering enclosing steps.
        var rangeStart = Math.Max(0, Math.Min(effectiveStart, toStep));
        var rangeEndExclusive = Math.Min(_steps.Length, Math.Max(fromStep, toStep) + 1);
        return (rangeStart, rangeEndExclusive);
    }

    private int ResolveStepIndex(int decisionIndex, int fallback)
    {
        if (decisionIndex < 0 || decisionIndex >= _decisions.Length)
        {
            return fallback;
        }

        var step = _decisions[decisionIndex].StepIndex;
        return step >= 0 ? step : fallback;
    }

    private int ResolveEnclosingStepIndex(int decisionIndex)
        => decisionIndex >= 0 && decisionIndex < _decisions.Length
            ? _decisions[decisionIndex].EnclosingStepIndex
            : -1;

    private int FindFirstStepForLane(int startIndex, int laneId)
    {
        for (var i = startIndex; i < _steps.Length; i++)
        {
            if (_steps[i].LaneId == laneId)
            {
                return i;
            }
        }

        return -1;
    }

    private bool IsWokenByInterval(
        int sleepingLaneId,
        SimScheduleStepSummary sleepingSummary,
        int startStep,
        int endStepExclusive,
        bool treatSameHostAsDependent)
    {
        for (var s = startStep; s < endStepExclusive; s++)
        {
            var executed = _steps[s];
            if (executed.LaneId == sleepingLaneId
                || (sleepingSummary.EnqueuedWork && executed.EnqueuedWork)
                || executed.ConflictsWith(sleepingSummary, treatSameHostAsDependent))
            {
                return true;
            }
        }

        return false;
    }
}
