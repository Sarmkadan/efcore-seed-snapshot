using System.Text;

namespace EfCoreSeedSnapshot;

/// <summary>
/// Small, fast, seedable pseudo-random generator (SplitMix64). Output depends only on the seed,
/// never on the runtime or platform, which keeps anonymized snapshots byte-for-byte reproducible.
/// </summary>
public sealed class DeterministicRandom
{
    private ulong _state;

    /// <summary>
    /// Creates a generator from a raw 64-bit seed.
    /// </summary>
    public DeterministicRandom(ulong seed)
    {
        _state = seed;
    }

    /// <summary>
    /// Creates a generator whose seed is derived from a numeric seed and a list of string parts
    /// (FNV-1a over the UTF-8 bytes), so the same inputs always produce the same sequence.
    /// </summary>
    public static DeterministicRandom For(int seed, params string?[] parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        const ulong offset = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        var hash = offset ^ (uint)seed;
        foreach (var part in parts)
        {
            var bytes = Encoding.UTF8.GetBytes(part ?? "\0null");
            foreach (var b in bytes)
            {
                hash ^= b;
                hash *= prime;
            }

            hash ^= 0x1F;
            hash *= prime;
        }

        return new DeterministicRandom(hash);
    }

    /// <summary>
    /// Returns the next 64-bit value.
    /// </summary>
    public ulong NextUInt64()
    {
        _state += 0x9E3779B97F4A7C15UL;
        var z = _state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    /// <summary>
    /// Returns a value in <c>[0, maxExclusive)</c>.
    /// </summary>
    public int Next(int maxExclusive)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxExclusive);
        return (int)(NextUInt64() % (ulong)maxExclusive);
    }

    /// <summary>
    /// Picks one element of a non-empty list.
    /// </summary>
    public T Pick<T>(IReadOnlyList<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items[Next(items.Count)];
    }
}
