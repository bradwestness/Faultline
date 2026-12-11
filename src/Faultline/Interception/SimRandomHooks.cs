#pragma warning disable FE0415 // Intentional bit-packing for UUIDv7 and float narrowing for Random.NextSingle
using System.Security.Cryptography;

namespace Faultline.Interception;

/// <summary>
/// Interception targets for BCL randomness and GUID generation APIs.
/// </summary>
public static class SimRandomHooks
{
    private static readonly Random SharedAdapter = new AmbientSimRandom();

    /// <summary>
    /// Replacement for <see cref="Random.Shared"/>. Routes to the active simulation PRNG when
    /// inside a simulation, or falls back to <see cref="Random.Shared"/> outside.
    /// </summary>
    public static Random GetSharedRandom() => SharedAdapter;

    /// <summary>
    /// Replacement for parameterless <c>new Random()</c>. Forks a deterministic <see cref="SimRandom"/>
    /// when inside a simulation, or creates a real <see cref="Random"/> outside.
    /// </summary>
    public static Random CreateRandom()
    {
        if (GetActiveRandom() is { } rng)
        {
            return new BoundSimRandom(rng.Fork());
        }

        return new Random();
    }

    /// <summary>
    /// Opt-in replacement for <c>new Random(int seed)</c> (enabled via <c>RewriteOptions.RewriteSeededRandom</c>
    /// or <c>&lt;FaultlineRewriteSeededRandom&gt;true&lt;/FaultlineRewriteSeededRandom&gt;</c>).
    /// Dynamically routes to the active simulation PRNG inside a simulation so <c>[ThreadStatic]</c> or
    /// <c>static</c>-cached <see cref="Random"/> instances never leak state across simulation runs,
    /// while preserving exact <c>new Random(seed)</c> behavior outside a simulation.
    /// </summary>
    public static Random CreateRandom(int seed) => new SeededAmbientSimRandom(seed);

    public static Guid NewGuid()
    {
        if (GetActiveRandom() is { } rng)
        {
            return rng.NextGuid();
        }

        return Guid.NewGuid();
    }

    public static Guid CreateVersion7()
        => CreateVersion7(SimTimeHooks.GetDateTimeOffsetUtcNow());

    public static Guid CreateVersion7(DateTimeOffset timestamp)
    {
        if (GetActiveRandom() is { } rng)
        {
            Span<byte> bytes = stackalloc byte[16];
            rng.NextBytes(bytes);

            var unixMs = (ulong)timestamp.ToUnixTimeMilliseconds();
            bytes[0] = (byte)(unixMs >> 40);
            bytes[1] = (byte)(unixMs >> 32);
            bytes[2] = (byte)(unixMs >> 24);
            bytes[3] = (byte)(unixMs >> 16);
            bytes[4] = (byte)(unixMs >> 8);
            bytes[5] = (byte)unixMs;
            bytes[6] = (byte)((bytes[6] & 0x0F) | 0x70);
            bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
            return new Guid(bytes, bigEndian: true);
        }

        return Guid.CreateVersion7(timestamp);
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

    public static void FillCryptoBytes(Span<byte> data)
    {
        if (GetActiveRandom() is { } rng)
        {
            rng.NextBytes(data);
            return;
        }

        RandomNumberGenerator.Fill(data);
    }

    public static byte[] GetCryptoBytes(int count)
    {
        if (GetActiveRandom() is { } rng)
        {
            var bytes = new byte[count];
            rng.NextBytes(bytes);
            return bytes;
        }

        return RandomNumberGenerator.GetBytes(count);
    }

    public static void GetCryptoBytes(RandomNumberGenerator generator, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(generator);
        ArgumentNullException.ThrowIfNull(data);

        if (GetActiveRandom() is { } rng)
        {
            rng.NextBytes(data);
            return;
        }

        generator.GetBytes(data);
    }

    public static void GetCryptoBytes(RandomNumberGenerator generator, byte[] data, int offset, int count)
    {
        ArgumentNullException.ThrowIfNull(generator);
        ArgumentNullException.ThrowIfNull(data);

        if (GetActiveRandom() is { } rng)
        {
            rng.NextBytes(data.AsSpan(offset, count));
            return;
        }

        generator.GetBytes(data, offset, count);
    }

    public static void GetCryptoBytes(RandomNumberGenerator generator, Span<byte> data)
    {
        ArgumentNullException.ThrowIfNull(generator);

        if (GetActiveRandom() is { } rng)
        {
            rng.NextBytes(data);
            return;
        }

        generator.GetBytes(data);
    }

    public static void GetNonZeroCryptoBytes(RandomNumberGenerator generator, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(generator);
        ArgumentNullException.ThrowIfNull(data);

        if (GetActiveRandom() is { } rng)
        {
            FillNonZeroBytes(rng, data);
            return;
        }

        generator.GetNonZeroBytes(data);
    }

    public static void GetNonZeroCryptoBytes(RandomNumberGenerator generator, Span<byte> data)
    {
        ArgumentNullException.ThrowIfNull(generator);

        if (GetActiveRandom() is { } rng)
        {
            FillNonZeroBytes(rng, data);
            return;
        }

        generator.GetNonZeroBytes(data);
    }

    private static void FillNonZeroBytes(SimRandom rng, Span<byte> data)
    {
        rng.NextBytes(data);
        for (var i = 0; i < data.Length; i++)
        {
            if (data[i] == 0)
            {
                data[i] = (byte)rng.NextInt(1, 256);
            }
        }
    }

    internal static SimRandom? GetActiveRandom()
        => SimContext.CurrentHost?.Random ?? SimContext.CurrentEngine?.Random;

    private sealed class AmbientSimRandom : Random
    {
        public override int Next()
            => GetActiveRandom() is { } rng ? rng.NextInt() : Shared.Next();

        public override int Next(int maxValue)
            => GetActiveRandom() is { } rng ? rng.NextInt(maxValue) : Shared.Next(maxValue);

        public override int Next(int minValue, int maxValue)
            => GetActiveRandom() is { } rng ? rng.NextInt(minValue, maxValue) : Shared.Next(minValue, maxValue);

        public override long NextInt64()
            => GetActiveRandom() is { } rng ? rng.NextInt64() : Shared.NextInt64();

        public override double NextDouble()
            => GetActiveRandom() is { } rng ? rng.NextDouble() : Shared.NextDouble();

        public override float NextSingle()
            => (float)NextDouble();

        public override void NextBytes(byte[] buffer)
            => NextBytes(buffer.AsSpan());

        public override void NextBytes(Span<byte> buffer)
        {
            if (GetActiveRandom() is { } rng)
            {
                rng.NextBytes(buffer);
            }
            else
            {
                Shared.NextBytes(buffer);
            }
        }

        protected override double Sample() => NextDouble();
    }

    private sealed class BoundSimRandom(SimRandom rng) : Random
    {
        public override int Next() => rng.NextInt();

        public override int Next(int maxValue) => rng.NextInt(maxValue);

        public override int Next(int minValue, int maxValue) => rng.NextInt(minValue, maxValue);

        public override long NextInt64() => rng.NextInt64();

        public override double NextDouble() => rng.NextDouble();

        public override float NextSingle() => (float)rng.NextDouble();

        public override void NextBytes(byte[] buffer) => rng.NextBytes(buffer);

        public override void NextBytes(Span<byte> buffer) => rng.NextBytes(buffer);

        protected override double Sample() => rng.NextDouble();
    }

    private sealed class SeededAmbientSimRandom(int seed) : Random
    {
        private Random? _fallback;

        private Random Fallback => _fallback ??= new Random(seed);

        public override int Next()
            => GetActiveRandom() is { } rng ? rng.NextInt() : Fallback.Next();

        public override int Next(int maxValue)
            => GetActiveRandom() is { } rng ? rng.NextInt(maxValue) : Fallback.Next(maxValue);

        public override int Next(int minValue, int maxValue)
            => GetActiveRandom() is { } rng ? rng.NextInt(minValue, maxValue) : Fallback.Next(minValue, maxValue);

        public override long NextInt64()
            => GetActiveRandom() is { } rng ? rng.NextInt64() : Fallback.NextInt64();

        public override double NextDouble()
            => GetActiveRandom() is { } rng ? rng.NextDouble() : Fallback.NextDouble();

        public override float NextSingle()
            => GetActiveRandom() is { } rng ? (float)rng.NextDouble() : Fallback.NextSingle();

        public override void NextBytes(byte[] buffer)
            => NextBytes(buffer.AsSpan());

        public override void NextBytes(Span<byte> buffer)
        {
            if (GetActiveRandom() is { } rng)
            {
                rng.NextBytes(buffer);
            }
            else
            {
                Fallback.NextBytes(buffer);
            }
        }

        protected override double Sample() => NextDouble();
    }
}
