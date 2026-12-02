namespace Faultline.Interception;

/// <summary>
/// Interception targets for BCL randomness and GUID generation APIs.
/// </summary>
public static class SimRandomHooks
{
    public static Guid NewGuid()
    {
        if (SimContext.CurrentHost is { } host)
        {
            return host.Random.NextGuid();
        }

        if (SimContext.CurrentEngine is { } engine)
        {
            return engine.Random.NextGuid();
        }

        return Guid.NewGuid();
    }

    public static int NextInt()
        => GetActiveRandom() is { } rng ? rng.NextInt() : Random.Shared.Next();

    public static int NextInt(int maxValue)
        => GetActiveRandom() is { } rng ? rng.NextInt(maxValue) : Random.Shared.Next(maxValue);

    public static int NextInt(int minValue, int maxValue)
        => GetActiveRandom() is { } rng ? rng.NextInt(minValue, maxValue) : Random.Shared.Next(minValue, maxValue);

    public static double NextDouble()
        => GetActiveRandom() is { } rng ? rng.NextDouble() : Random.Shared.NextDouble();

    public static void NextBytes(Span<byte> buffer)
    {
        if (GetActiveRandom() is { } rng)
        {
            rng.NextBytes(buffer);
            return;
        }

        Random.Shared.NextBytes(buffer);
    }

    private static SimRandom? GetActiveRandom()
        => SimContext.CurrentHost?.Random ?? SimContext.CurrentEngine?.Random;
}
