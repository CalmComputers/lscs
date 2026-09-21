using System.Text;

namespace Lightspeed.PuzzleSet;

/// <summary>xoshiro256**, seeded through SplitMix64. Ours rather than
/// System.Random because a seed is a promise: the same seed is the
/// same puzzle on every machine and after every update, and a seeded
/// System.Random is stable only in practice. Changing anything here
/// changes every seeded game, so every puzzle's version would have to
/// move with it.</summary>
public sealed class Rng
{
    private ulong _s0, _s1, _s2, _s3;

    public Rng(ulong seed)
    {
        _s0 = SplitMix(ref seed);
        _s1 = SplitMix(ref seed);
        _s2 = SplitMix(ref seed);
        _s3 = SplitMix(ref seed);
    }

    /// <summary>One SplitMix64 step: advances the state and returns the
    /// mixed output.</summary>
    internal static ulong SplitMix(ref ulong state)
    {
        var z = state += 0x9E3779B97F4A7C15;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
        return z ^ (z >> 31);
    }

    public ulong NextUInt64()
    {
        var result = ulong.RotateLeft(_s1 * 5, 7) * 9;
        var t = _s1 << 17;
        _s2 ^= _s0;
        _s3 ^= _s1;
        _s1 ^= _s2;
        _s0 ^= _s3;
        _s2 ^= t;
        _s3 = ulong.RotateLeft(_s3, 45);
        return result;
    }

    /// <summary>Uniform in [0, 1), from the top 53 bits.</summary>
    public double NextDouble() => (NextUInt64() >> 11) * (1.0 / (1UL << 53));

    /// <summary>Uniform in [0, bound), without modulo bias.</summary>
    public int Next(int bound)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bound);
        var range = (ulong)bound;
        var limit = ulong.MaxValue - ulong.MaxValue % range;
        ulong draw;
        do
            draw = NextUInt64();
        while (draw >= limit);
        return (int)(draw % range);
    }

    /// <summary>Uniform in [low, high], both ends included.</summary>
    public int Next(int low, int high) => low + Next(high - low + 1);
}

/// <summary>A game's randomness: one generator per purpose, each
/// derived from the seed, a name, and an index. A puzzle draws round
/// 7's content from <c>Get("round", 7)</c> whatever the player did in
/// rounds 1 to 6, so two players on one seed meet the same puzzle
/// however differently they play it.</summary>
public sealed class Streams
{
    private readonly ulong _seed;

    /// <summary>The seed as the player may type it back: whatever they
    /// entered, or the number drawn when they entered nothing.</summary>
    public string SeedText { get; }

    public Streams(string seedText)
    {
        SeedText = seedText;
        _seed = Hash(seedText);
    }

    /// <summary>A seed for a game started with the box left blank: six
    /// digits, short enough to say and to type.</summary>
    public static string DrawSeedText() =>
        Random.Shared.Next(100_000, 1_000_000).ToString();

    public Rng Get(string name, int index = 0)
    {
        var state = _seed + Hash(name);
        state = Rng.SplitMix(ref state) + (ulong)index;
        return new Rng(Rng.SplitMix(ref state));
    }

    /// <summary>FNV-1a over the UTF-8 of the trimmed, lowercased text,
    /// so "Banana " and "banana" are one seed.</summary>
    internal static ulong Hash(string text)
    {
        var hash = 0xCBF29CE484222325;
        foreach (var b in Encoding.UTF8.GetBytes(text.Trim().ToLowerInvariant()))
        {
            hash ^= b;
            hash *= 0x100000001B3;
        }
        return hash;
    }
}
