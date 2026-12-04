using System.Globalization;

namespace Faultline;

/// <summary>
/// Drives deterministic scheduling choices for a scripted <see cref="SimScheduleId"/> on <see cref="SimEngine"/>
/// and records every observed branching decision point for bounded-preemption search.
/// </summary>
internal sealed class SimScheduleController
{
    private readonly SimEngine _engine;
    private readonly SimScheduleId _schedule;
    private readonly List<SimScheduleDecisionPoint> _observedPoints = [];
    private int _nextDecisionIndex;
    private int _nextOverrideCursor;

    public SimScheduleController(SimEngine engine, SimScheduleId schedule)
    {
        _engine = engine;
        _schedule = schedule;
    }

    public SimScheduleId Schedule => _schedule;

    public IReadOnlyList<SimScheduleDecisionPoint> ObservedPoints => _observedPoints;

    public void RecordStart()
    {
        _engine.RecordTrace(hostName: null, "schedule", $"schedule={_schedule.Format()}");
    }

    public int Choose(int choiceCount, bool isSyncPreemption, string? detail = null)
    {
        var decisionIndex = _nextDecisionIndex++;
        _observedPoints.Add(new SimScheduleDecisionPoint(decisionIndex, choiceCount, isSyncPreemption));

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
                var suffix = string.IsNullOrEmpty(detail) ? string.Empty : $" ({detail})";
                _engine.RecordTrace(
                    SimContext.CurrentHost?.Name,
                    "preempt",
                    string.Create(CultureInfo.InvariantCulture, $"decision #{decisionIndex} [{kind}]: chose {chosen}/{choiceCount}{suffix}"));
            }
        }

        return chosen;
    }
}
