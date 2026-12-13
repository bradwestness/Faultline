using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace Faultline;

/// <summary>
/// A single non-default scheduling override within a <see cref="SimScheduleId"/>:
/// at the 0-based <paramref name="DecisionIndex"/> scheduling decision point, choose
/// the 1-based non-default alternative <paramref name="ChoiceIndex"/>.
/// </summary>
public readonly record struct SimScheduleDecision(int DecisionIndex, int ChoiceIndex);

/// <summary>
/// Metadata describing a scheduling choice point observed during a scripted simulation run.
/// </summary>
public readonly record struct SimScheduleDecisionPoint(int DecisionIndex, int ChoiceCount, bool IsSyncPreemption);

/// <summary>
/// Compact, deterministic, parseable identifier for a scripted simulation schedule
/// (e.g. <c>s1:p0</c> or <c>s1:p2@3=1,7=2</c>) used by bounded-preemption schedule exploration and replay.
/// </summary>
public sealed class SimScheduleId : IEquatable<SimScheduleId>
{
    private readonly ImmutableArray<SimScheduleDecision> _preemptions;

    public SimScheduleId(ulong seed, IEnumerable<SimScheduleDecision>? preemptions = null)
        : this(seed, preemptions, allowRepeatedSyncPreemptions: false)
    {
    }

    public SimScheduleId(
        ulong seed,
        IEnumerable<SimScheduleDecision>? preemptions,
        bool allowRepeatedSyncPreemptions)
    {
        Seed = seed;
        AllowRepeatedSyncPreemptions = allowRepeatedSyncPreemptions;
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

    public ulong Seed { get; }

    /// <summary>
    /// When <see langword="true"/>, a single synchronous <see cref="Sim.Yield"/> preemption point
    /// may preempt multiple consecutive ready items (used by PCT-recorded schedules and encoded with
    /// the <c>:r</c> flag). Defaults to <see langword="false"/> for 1.x schedule replay compatibility.
    /// </summary>
    public bool AllowRepeatedSyncPreemptions { get; }

    public IReadOnlyList<SimScheduleDecision> Preemptions => _preemptions;

    public int PreemptionCount => _preemptions.Length;

    public SimScheduleId WithAdditionalPreemption(int decisionIndex, int choiceIndex)
        => new(Seed, _preemptions.Add(new SimScheduleDecision(decisionIndex, choiceIndex)), AllowRepeatedSyncPreemptions);

    public string Format()
    {
        var sb = new StringBuilder();
        sb.Append('s')
          .Append(Seed.ToString(CultureInfo.InvariantCulture))
          .Append(":p")
          .Append(_preemptions.Length.ToString(CultureInfo.InvariantCulture));

        if (AllowRepeatedSyncPreemptions)
        {
            sb.Append(":r");
        }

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
            throw new FormatException($"Invalid Faultline schedule id '{value}'. Expected format 's<seed>:p<count>[@<decision>=<choice>,...]'.");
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

        var colon = trimmed.IndexOf(":p", StringComparison.Ordinal);
        if (colon <= 1 || !ulong.TryParse(trimmed.AsSpan(1, colon - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seed))
        {
            return false;
        }

        var rest = trimmed[(colon + 2)..];
        var at = rest.IndexOf('@');
        var headerSpan = at >= 0 ? rest.AsSpan(0, at) : rest.AsSpan();
        var allowRepeatedSync = false;
        if (headerSpan.EndsWith(":r", StringComparison.Ordinal))
        {
            allowRepeatedSync = true;
            headerSpan = headerSpan[..^2];
        }

        if (!int.TryParse(headerSpan, NumberStyles.Integer, CultureInfo.InvariantCulture, out var expectedCount) || expectedCount < 0)
        {
            return false;
        }

        if (at < 0)
        {
            if (expectedCount != 0)
            {
                return false;
            }

            scheduleId = new SimScheduleId(seed, preemptions: null, allowRepeatedSync);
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

        scheduleId = new SimScheduleId(seed, list, allowRepeatedSync);
        return true;
    }

    public bool Equals(SimScheduleId? other)
        => other is not null && string.Equals(Format(), other.Format(), StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is SimScheduleId other && Equals(other);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Format());

    public override string ToString() => Format();
}
