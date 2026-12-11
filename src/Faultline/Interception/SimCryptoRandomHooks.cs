using System.Security.Cryptography;

namespace Faultline.Interception;

/// <summary>
/// Interception targets for static <see cref="RandomNumberGenerator"/> convenience methods
/// (<see cref="RandomNumberGenerator.GetInt32(int)"/>, <see cref="RandomNumberGenerator.GetItems{T}(ReadOnlySpan{T}, Span{T})"/>,
/// <see cref="RandomNumberGenerator.GetHexString(int, bool)"/>, <see cref="RandomNumberGenerator.GetString"/>,
/// and <see cref="RandomNumberGenerator.Shuffle{T}"/>).
/// </summary>
public static class SimCryptoRandomHooks
{
    private const string UpperHexChars = "0123456789ABCDEF";
    private const string LowerHexChars = "0123456789abcdef";

    public static int GetInt32(int toExclusive)
    {
        if (SimRandomHooks.GetActiveRandom() is { } rng)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(toExclusive);
            return rng.NextInt(0, toExclusive);
        }

        return RandomNumberGenerator.GetInt32(toExclusive);
    }

    public static int GetInt32(int fromInclusive, int toExclusive)
    {
        if (SimRandomHooks.GetActiveRandom() is { } rng)
        {
            if (fromInclusive >= toExclusive)
            {
                throw new ArgumentException("Range of random number does not contain at least one possibility.", nameof(fromInclusive));
            }

            return rng.NextInt(fromInclusive, toExclusive);
        }

        return RandomNumberGenerator.GetInt32(fromInclusive, toExclusive);
    }

    public static void GetItems<T>(ReadOnlySpan<T> choices, Span<T> destination)
    {
        if (SimRandomHooks.GetActiveRandom() is { } rng)
        {
            if (choices.IsEmpty)
            {
                throw new ArgumentException("Choices cannot be empty.", nameof(choices));
            }

            for (var i = 0; i < destination.Length; i++)
            {
                destination[i] = choices[rng.NextInt(0, choices.Length)];
            }

            return;
        }

        RandomNumberGenerator.GetItems(choices, destination);
    }

    public static T[] GetItems<T>(ReadOnlySpan<T> choices, int length)
    {
        if (SimRandomHooks.GetActiveRandom() is { } rng)
        {
            if (choices.IsEmpty)
            {
                throw new ArgumentException("Choices cannot be empty.", nameof(choices));
            }

            ArgumentOutOfRangeException.ThrowIfNegative(length);
            var result = new T[length];
            for (var i = 0; i < result.Length; i++)
            {
                result[i] = choices[rng.NextInt(0, choices.Length)];
            }

            return result;
        }

        return RandomNumberGenerator.GetItems(choices, length);
    }

    public static void GetHexString(Span<char> destination, bool lowercase = false)
    {
        if (SimRandomHooks.GetActiveRandom() is { } rng)
        {
            var alphabet = lowercase ? LowerHexChars : UpperHexChars;
            for (var i = 0; i < destination.Length; i++)
            {
                destination[i] = alphabet[rng.NextInt(0, 16)];
            }

            return;
        }

        RandomNumberGenerator.GetHexString(destination, lowercase);
    }

    public static string GetHexString(int stringLength, bool lowercase = false)
    {
        if (SimRandomHooks.GetActiveRandom() is { } rng)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(stringLength);
            if (stringLength == 0)
            {
                return string.Empty;
            }

            var alphabet = lowercase ? LowerHexChars : UpperHexChars;
            return string.Create(stringLength, (rng, alphabet), static (span, state) =>
            {
                for (var i = 0; i < span.Length; i++)
                {
                    span[i] = state.alphabet[state.rng.NextInt(0, 16)];
                }
            });
        }

        return RandomNumberGenerator.GetHexString(stringLength, lowercase);
    }

    public static string GetString(ReadOnlySpan<char> choices, int length)
    {
        if (SimRandomHooks.GetActiveRandom() is { } rng)
        {
            if (choices.IsEmpty)
            {
                throw new ArgumentException("Choices cannot be empty.", nameof(choices));
            }

            ArgumentOutOfRangeException.ThrowIfNegative(length);
            if (length == 0)
            {
                return string.Empty;
            }

            var buffer = new char[length];
            for (var i = 0; i < buffer.Length; i++)
            {
                buffer[i] = choices[rng.NextInt(0, choices.Length)];
            }

            return new string(buffer);
        }

        return RandomNumberGenerator.GetString(choices, length);
    }

    public static void Shuffle<T>(Span<T> values)
    {
        if (SimRandomHooks.GetActiveRandom() is { } rng)
        {
            for (var i = values.Length - 1; i > 0; i--)
            {
                var j = rng.NextInt(0, i + 1);
                (values[i], values[j]) = (values[j], values[i]);
            }

            return;
        }

        RandomNumberGenerator.Shuffle(values);
    }
}
