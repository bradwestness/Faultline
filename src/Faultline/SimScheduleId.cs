using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace Faultline;

/// <summary>
/// Discriminates scripted schedule formats supported by <see cref="SimScheduleId"/>.
/// </summary>
public enum SimScheduleKind
{
    /// <summary>
    /// Preemption-bounded schedule (<c>s&lt;seed&gt;:p&lt;count&gt;[@&lt;decision&gt;=&lt;choice&gt;,...]</c>).
    /// </summary>
    BoundedPreemption,

    /// <summary>
    /// Probabilistic Concurrency Testing priority-change depth schedule (<c>s&lt;seed&gt;:pct&lt;depth&gt;@&lt;steps&gt;</c>).
    /// </summary>
    Pct,
}

/// <summary>
/// A single non-default scheduling override within a <see cref="SimScheduleId"/>:
/// at the 0-based <paramref name="DecisionIndex"/> scheduling decision point, choose
/// the 1-based non-default alternative <paramref name="ChoiceIndex"/>.
/// </summary>
public readonly record struct SimScheduleDecision(int DecisionIndex, int ChoiceIndex);

/// <summary>
/// Metadata describing a scheduling choice point observed during a scripted simulation run.
/// </summary>
public readonly record struct SimScheduleDecisionPoint(
    int DecisionIndex,
    int ChoiceCount,
    bool IsSyncPreemption,
    int ActiveLaneId = 0,
    int ActiveHostId = 0,
    ImmutableArray<int> ChoiceLaneIds = default,
    ImmutableArray<int> ChoiceHostIds = default,
    ulong StateFingerprint = 0);

/// <summary>
/// Compact, deterministic, parseable identifier for a scripted simulation schedule
/// (e.g. <c>s1:p0</c>, <c>s1:p2@3=1,7=2</c>, or <c>s42:pct3@120</c>) used by schedule exploration and replay.
/// </summary>
public sealed class SimScheduleId : IEquatable<SimScheduleId>
{
    private readonly ImmutableArray<SimScheduleDecision> _preemptions;

    public SimScheduleId(ulong seed, IEnumerable<SimScheduleDecision>? preemptions = null)
    {
        Seed = seed;
        Kind = SimScheduleKind.BoundedPreemption;
        if (preemptions is null)
        {
            _preemptions = [];
            return;
        }

        var builder = ImmutableArray.CreateBuilder<SimScheduleDecision>();
        var lastIndex = -1;
        foreach (var decision in preemptions)
        {
            if (decision.DecisionIndex < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(preemptions), "DecisionIndex must be non-negative.");
            }

            if (decision.ChoiceIndex <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(preemptions), "ChoiceIndex must be positive (non-default alternative).");
            }

            if (decision.DecisionIndex <= lastIndex)
            {
                throw new ArgumentException("Preemption decisions must be strictly ordered by DecisionIndex.", nameof(preemptions));
            }

            lastIndex = decision.DecisionIndex;
            builder.Add(decision);
        }

        _preemptions = builder.ToImmutable();
    }

    private SimScheduleId(ulong seed, int pctBugDepth, int pctStepEstimate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pctBugDepth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pctStepEstimate);

        Seed = seed;
        Kind = SimScheduleKind.Pct;
        PctBugDepth = pctBugDepth;
        PctStepEstimate = pctStepEstimate;
        _preemptions = [];
    }

    public ulong Seed { get; }

    public SimScheduleKind Kind { get; }

    public int PctBugDepth { get; }

    public int PctStepEstimate { get; }

    public IReadOnlyList<SimScheduleDecision> Preemptions => _preemptions;

    public int PreemptionCount => _preemptions.Length;

    /// <summary>
    /// Creates a deterministic Probabilistic Concurrency Testing (PCT) schedule identifier
    /// formatted as <c>s&lt;seed&gt;:pct&lt;bugDepth&gt;@&lt;stepEstimate&gt;</c>.
    /// </summary>
    public static SimScheduleId ForPct(ulong seed, int bugDepth, int stepEstimate)
        => new(seed, bugDepth, stepEstimate);

    public SimScheduleId WithAdditionalPreemption(int decisionIndex, int choiceIndex)
    {
        if (Kind != SimScheduleKind.BoundedPreemption)
        {
            throw new InvalidOperationException("Cannot append bounded preemptions to a PCT schedule.");
        }

        return new(Seed, _preemptions.Add(new SimScheduleDecision(decisionIndex, choiceIndex)));
    }

    public string Format()
    {
        if (Kind == SimScheduleKind.Pct)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"s{Seed}:pct{PctBugDepth}@{PctStepEstimate}");
        }

        var sb = new StringBuilder();
        sb.Append('s')
          .Append(Seed.ToString(CultureInfo.InvariantCulture))
          .Append(":p")
          .Append(_preemptions.Length.ToString(CultureInfo.InvariantCulture));

        if (_preemptions.Length > 0)
        {
            sb.Append('@');
            for (var i = 0; i < _preemptions.Length; i++)
            {
                if (i > 0)
                {
                    sb.Append(',');
                }

                sb.Append(_preemptions[i].DecisionIndex.ToString(CultureInfo.InvariantCulture))
                  .Append('=')
                  .Append(_preemptions[i].ChoiceIndex.ToString(CultureInfo.InvariantCulture));
            }
        }

        return sb.ToString();
    }

    public static SimScheduleId Parse(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (!TryParse(value, out var parsed) || parsed is null)
        {
            throw new FormatException(
                $"Invalid Faultline schedule id '{value}'. Expected format 's<seed>:p<count>[@<decision>=<choice>,...]' or 's<seed>:pct<depth>@<steps>'.");
        }

        return parsed;
    }

    public static bool TryParse(string? value, out SimScheduleId? scheduleId)
    {
        scheduleId = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        if (!trimmed.StartsWith('s'))
        {
            return false;
        }

        var pctMarker = trimmed.IndexOf(":pct", StringComparison.Ordinal);
        if (pctMarker > 1)
        {
            return TryParsePct(trimmed, pctMarker, out scheduleId);
        }

        var colon = trimmed.IndexOf(":p", StringComparison.Ordinal);
        if (colon <= 1 || !ulong.TryParse(trimmed.AsSpan(1, colon - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seed))
        {
            return false;
        }

        var rest = trimmed[(colon + 2)..];
        var at = rest.IndexOf('@');
        var countSpan = at >= 0 ? rest.AsSpan(0, at) : rest.AsSpan();
        if (!int.TryParse(countSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out var expectedCount) || expectedCount < 0)
        {
            return false;
        }

        if (at < 0)
        {
            if (expectedCount != 0)
            {
                return false;
            }

            scheduleId = new SimScheduleId(seed);
            return true;
        }

        var pairsPart = rest[(at + 1)..];
        if (string.IsNullOrWhiteSpace(pairsPart))
        {
            return false;
        }

        var parts = pairsPart.Split(',');
        if (parts.Length != expectedCount)
        {
            return false;
        }

        var list = new List<SimScheduleDecision>(parts.Length);
        var lastDecision = -1;
        foreach (var part in parts)
        {
            var eq = part.IndexOf('=');
            if (eq <= 0 || eq == part.Length - 1)
            {
                return false;
            }

            if (!int.TryParse(part.AsSpan(0, eq), NumberStyles.Integer, CultureInfo.InvariantCulture, out var decisionIndex)
                || !int.TryParse(part.AsSpan(eq + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var choiceIndex)
                || decisionIndex <= lastDecision
                || choiceIndex <= 0)
            {
                return false;
            }

            lastDecision = decisionIndex;
            list.Add(new SimScheduleDecision(decisionIndex, choiceIndex));
        }

        scheduleId = new SimScheduleId(seed, list);
        return true;
    }

    private static bool TryParsePct(string trimmed, int pctMarker, out SimScheduleId? scheduleId)
    {
        scheduleId = null;
        if (!ulong.TryParse(trimmed.AsSpan(1, pctMarker - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seed))
        {
            return false;
        }

        var rest = trimmed[(pctMarker + 4)..];
        var at = rest.IndexOf('@');
        if (at <= 0 || at == rest.Length - 1)
        {
            return false;
        }

        if (!int.TryParse(rest.AsSpan(0, at), NumberStyles.Integer, CultureInfo.InvariantCulture, out var bugDepth)
            || !int.TryParse(rest.AsSpan(at + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var stepEstimate)
            || bugDepth <= 0
            || stepEstimate <= 0)
        {
            return false;
        }

        scheduleId = new SimScheduleId(seed, bugDepth, stepEstimate);
        return true;
    }

    public bool Equals(SimScheduleId? other)
        => other is not null && string.Equals(Format(), other.Format(), StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is SimScheduleId other && Equals(other);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Format());

    public override string ToString() => Format();
}
