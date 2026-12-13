#pragma warning disable FE0415 // Bit-level PRNG arithmetic and bounded narrowing conversions are intentional
using System.Buffers.Binary;
using System.Numerics;

namespace Faultline;

/// <summary>
/// A deterministic, cross-platform pseudo-random number generator backed by Xoshiro256**
/// seeded via SplitMix64. Produces identical sequences across .NET versions and operating systems.
/// </summary>
public sealed class SimRandom
{
    private readonly SimEngine? _engine;
    private readonly long _resourceKey;
    private ulong _s0;
    private ulong _s1;
    private ulong _s2;
    private ulong _s3;

    public SimRandom(ulong seed)
        : this(seed, engine: null, resourceKey: 0)
    {
    }

    internal SimRandom(ulong seed, SimEngine? engine, long resourceKey)
    {
        _engine = engine;
        _resourceKey = resourceKey;
        Seed = seed;
        var state = seed;
        _s0 = SplitMix64(ref state);
        _s1 = SplitMix64(ref state);
        _s2 = SplitMix64(ref state);
        _s3 = SplitMix64(ref state);
    }

    public ulong Seed { get; }

    public ulong NextUInt64()
    {
        _engine?.RecordResourceAccess(_resourceKey, isWrite: true);

        var result = BitOperations.RotateLeft(_s1 * 5, 7) * 9;
        var t = _s1 << 17;

        _s2 ^= _s0;
        _s3 ^= _s1;
        _s1 ^= _s2;
        _s0 ^= _s3;

        _s2 ^= t;
        _s3 = BitOperations.RotateLeft(_s3, 45);

        return result;
    }

    public long NextInt64() => (long)(NextUInt64() & 0x7FFF_FFFF_FFFF_FFFFUL);

    public int NextInt() => (int)(NextUInt64() >> 33);

    public int NextInt(int maxExclusive)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxExclusive);
        return (int)NextUInt64Below((ulong)maxExclusive);
    }

    public int NextInt(int minInclusive, int maxExclusive)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(minInclusive, maxExclusive);
        var range = (ulong)((long)maxExclusive - minInclusive);
        return (int)(minInclusive + (long)NextUInt64Below(range));
    }

    /// <summary>
    /// Returns a uniform double in [0.0, 1.0).
    /// </summary>
    public double NextDouble() => (NextUInt64() >> 11) * (1.0 / (1UL << 53));

    public bool NextBool(double probability = 0.5)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(probability);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(probability, 1.0);
        if (probability <= 0.0)
        {
            return false;
        }

        if (probability >= 1.0)
        {
            return true;
        }

        return NextDouble() < probability;
    }

    public void NextBytes(Span<byte> buffer)
    {
        var offset = 0;
        while (offset + 8 <= buffer.Length)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(buffer.Slice(offset, 8), NextUInt64());
            offset += 8;
        }

        if (offset < buffer.Length)
        {
            Span<byte> tail = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(tail, NextUInt64());
            tail[..(buffer.Length - offset)].CopyTo(buffer[offset..]);
        }
    }

    public Guid NextGuid()
    {
        Span<byte> bytes = stackalloc byte[16];
        NextBytes(bytes);
        // Set RFC 4122 version 4 and variant bits for valid UUIDv4 formatting.
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x40);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }

    public TimeSpan NextTimeSpan(TimeSpan minInclusive, TimeSpan maxExclusive)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(minInclusive, maxExclusive);
        var range = (ulong)(maxExclusive.Ticks - minInclusive.Ticks);
        var offset = (long)NextUInt64Below(range);
        return TimeSpan.FromTicks(minInclusive.Ticks + offset);
    }

    public void Shuffle<T>(Span<T> items)
    {
        for (var i = items.Length - 1; i > 0; i--)
        {
            var j = NextInt(i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
    }

    /// <summary>
    /// Creates an independent deterministic child PRNG seeded from this generator.
    /// </summary>
    public SimRandom Fork() => new(NextUInt64());

    internal SimRandom Fork(SimEngine engine, long resourceKey) => new(NextUInt64(), engine, resourceKey);

    private ulong NextUInt64Below(ulong maxExclusive)
    {
        // Rejection sampling to avoid modulo bias.
        var threshold = (0UL - maxExclusive) % maxExclusive;
        while (true)
        {
            var value = NextUInt64();
            if (value >= threshold)
            {
                return value % maxExclusive;
            }
        }
    }

    private static ulong SplitMix64(ref ulong state)
    {
        var z = (state += 0x9E37_79B9_7F4A_7C15UL);
        z = (z ^ (z >> 30)) * 0xBF58_476D_1CE4_E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D0_49BB_1331_11EBUL;
        return z ^ (z >> 31);
    }
}
