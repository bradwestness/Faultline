using System.Reflection;
using Xunit.Sdk;

namespace Faultline.Testing;

/// <summary>
/// xUnit <see cref="DataAttribute"/> that supplies deterministic <see cref="ulong"/> seeds
/// to a <c>[Theory]</c> simulation test—either a range of seeds for exploration or specific seeds for replay.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class SimSeedsAttribute : DataAttribute
{
    private readonly ulong[]? _explicitSeeds;

    public SimSeedsAttribute()
    {
    }

    public SimSeedsAttribute(params ulong[] seeds)
    {
        _explicitSeeds = seeds;
    }

    /// <summary>
    /// Number of sequential seeds to generate when no explicit seeds are provided.
    /// </summary>
    public int Count { get; set; } = 10;

    /// <summary>
    /// Starting seed for sequential generation.
    /// </summary>
    public ulong Start { get; set; } = 1;

    public override IEnumerable<object[]> GetData(MethodInfo testMethod)
    {
        if (_explicitSeeds is { Length: > 0 })
        {
            foreach (var seed in _explicitSeeds)
            {
                yield return [seed];
            }

            yield break;
        }

        for (var i = 0; i < Count; i++)
        {
            yield return [Start + checked((ulong)i)];
        }
    }
}
