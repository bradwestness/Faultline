namespace Faultline.Testing;

/// <summary>
/// Test-framework-agnostic deterministic seed sequence helpers for parameterized tests
/// (e.g., xUnit v3 <c>[MemberData]</c>, NUnit <c>[TestCaseSource]</c>, MSTest <c>[DynamicData]</c>, or TUnit).
/// </summary>
public static class SimSeeds
{
    public static IEnumerable<ulong> Range(int count = 10, ulong start = 1)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);

        return RangeIterator(count, start);
    }

    public static IEnumerable<object[]> Rows(int count = 10, ulong start = 1)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);

        return RowsIterator(count, start);
    }

    public static IEnumerable<object[]> Rows(params ulong[] seeds)
    {
        ArgumentNullException.ThrowIfNull(seeds);

        return ExplicitRowsIterator(seeds);
    }

    private static IEnumerable<ulong> RangeIterator(int count, ulong start)
    {
        for (var i = 0; i < count; i++)
        {
            yield return start + checked((ulong)i);
        }
    }

    private static IEnumerable<object[]> RowsIterator(int count, ulong start)
    {
        for (var i = 0; i < count; i++)
        {
            yield return [start + checked((ulong)i)];
        }
    }

    private static IEnumerable<object[]> ExplicitRowsIterator(ulong[] seeds)
    {
        foreach (var seed in seeds)
        {
            yield return [seed];
        }
    }
}
