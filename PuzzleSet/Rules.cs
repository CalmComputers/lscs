namespace Lightspeed.PuzzleSet;

/// <summary>
/// One hidden rule of Find The Rules: a set of whole numbers from 1
/// up, the name said when the round ends ("The rule was: multiples of
/// 7"), a cost - how hard it is to see, 1 upward, assigned by hand -
/// and the family it is drawn through. A round draws a family first
/// and a rule within it second, so a family of three (squares, primes,
/// cubes) is not drowned by a family of dozens of remainders, and a
/// wide family still adds its width to what the player cannot know
/// beforehand.
///
/// A rule comes in two forms. A predicate is scanned, up to
/// <see cref="ScanLimit"/>, which is plenty for anything dense enough
/// to be written as one. A sequence is generated, up to
/// <see cref="SequenceLimit"/>: factorials and recurrences thin out far
/// too fast to be found by scanning, and need the room.
///
/// A round shows a rule's first members (<see cref="Leading"/>), so a
/// rule is as much the sequence it opens with as the set it is. It has
/// no range of its own; the round solves for one
/// (<see cref="FindTheRules.Pool"/>), from how many numbers up to each
/// step of <see cref="Ladder"/> fit.
/// </summary>
public sealed class Rule
{
    /// <summary>The ranges a round can have: 1 to one of these. Round
    /// figures, because the range is spoken.</summary>
    internal static readonly int[] Ladder =
    {
        20, 30, 50, 100, 200, 500, 1000, 2000, 5000, 10_000,
        20_000, 50_000, 100_000, 200_000, 500_000, 1_000_000, 2_000_000, 5_000_000, 10_000_000,
    };

    internal const int ScanLimit = 10_000, SequenceLimit = 10_000_000;

    /// <summary>How many first members are kept: the most a round
    /// shows, and the most it then asks for, which is as far as a
    /// rival's continuation is ever looked at.</summary>
    internal const int LeadingKept = 11;

    private readonly Func<int, bool>? _fits;
    private readonly int[]? _sequence;
    private int[]? _counts;
    private int[]? _leading;

    public Rule(string family, int cost, string name, Func<int, bool> fits)
    {
        (Family, Cost, Name, _fits) = (family, cost, name, fits);
    }

    /// <summary>A rule given as its members, ascending. Taken as far
    /// as <see cref="SequenceLimit"/>.</summary>
    public Rule(string family, int cost, string name, IEnumerable<long> ascending)
    {
        (Family, Cost, Name) = (family, cost, name);
        _sequence = ascending
            .TakeWhile(n => n <= SequenceLimit)
            .Where(n => n >= 1)
            .Select(n => (int)n)
            .Distinct()
            .ToArray();
    }

    public string Family { get; }
    public int Cost { get; }
    public string Name { get; }

    public bool Fits(int number) => number >= 1
        && (_sequence is { } sequence ? Array.BinarySearch(sequence, number) >= 0 : _fits!(number));

    /// <summary>How many of <see cref="Ladder"/>'s steps this rule can
    /// answer for.</summary>
    internal int Steps => _sequence is null
        ? Array.FindLastIndex(Ladder, high => high <= ScanLimit) + 1
        : Ladder.Length;

    /// <summary>How many numbers from 1 to <c>Ladder[step]</c> fit.
    /// Counted once per rule; two threads counting at once write the
    /// same answer.</summary>
    internal int MembersUpTo(int step)
    {
        if (_counts is not { } counts)
        {
            counts = new int[Steps];
            if (_sequence is { } sequence)
            {
                for (var at = 0; at < counts.Length; at++)
                    counts[at] = sequence.Count(n => n <= Ladder[at]);
            }
            else
            {
                var (count, at) = (0, 0);
                for (var number = 1; at < counts.Length; number++)
                {
                    if (_fits!(number))
                        count++;
                    if (number == Ladder[at])
                        counts[at++] = count;
                }
            }
            _counts = counts;
        }
        return counts[step];
    }

    /// <summary>The first members, as many as <see cref="LeadingKept"/>
    /// where the rule has them within its limit.</summary>
    internal IReadOnlyList<int> Leading
    {
        get
        {
            if (_leading is { } leading)
                return leading;
            var source = _sequence ?? Enumerable.Range(1, ScanLimit).Where(_fits!);
            return _leading = source.Take(LeadingKept).ToArray();
        }
    }

    /// <summary>Every member in order, as far as the rule's limit:
    /// Pattern Tennis plays a rule as the sequence it is.</summary>
    internal IEnumerable<int> Members => _sequence ?? Enumerable.Range(1, ScanLimit).Where(_fits!);

    public override string ToString() => Name;
}

/// <summary>Every rule there is. Growing the puzzle is adding lines
/// here - and moving <see cref="FindTheRules.Version"/>, because a
/// change to the library changes what a seed draws. Since a round
/// shows a rule's first members, a rule earns its place by opening
/// with a sequence worth recognising; one that takes in every small
/// number (numbers that read the same backwards open 1, 2, 3, 4, 5)
/// does not.</summary>
internal static class RuleLibrary
{
    public static readonly IReadOnlyList<Rule> All = Build();

    /// <summary>The costliest rule's cost: where the budget of wrong
    /// guesses stops meaning anything more.</summary>
    public static readonly int HighestCost = All.Max(r => r.Cost);

    private static List<Rule> Build()
    {
        var rules = new List<Rule>();
        void Add(string family, int cost, string name, Func<int, bool> fits) =>
            rules.Add(new Rule(family, cost, name, fits));
        void AddSequence(string family, int cost, string name, IEnumerable<long> ascending) =>
            rules.Add(new Rule(family, cost, name, ascending));

        // Cost 1: residues, under the three names they go by. These are
        // the widest families on purpose: the first rounds have the
        // smallest pool, and need the most rules in it.
        Add("multiples", 1, "even numbers", n => n % 2 == 0);
        for (var m = 3; m <= 15; m++)
        {
            var of = m;
            Add("multiples", 1, $"multiples of {of}", n => n % of == 0);
        }
        Add("remainders", 1, "odd numbers", n => n % 2 == 1);
        for (var m = 3; m <= 12; m++)
            for (var r = 1; r < m && m != 10; r++)
            {
                var (of, more) = (m, r);
                Add("remainders", 1, $"{more} more than a multiple of {of}", n => n % of == more);
            }
        for (var d = 1; d <= 9; d++)
        {
            var digit = d;
            Add("endings", 1, $"numbers ending in {digit}", n => n % 10 == digit);
        }

        // Cost 2: the shapes everyone has met, the powers, and the
        // plain digit rules.
        Add("shapes", 2, "squares", IsSquare);
        Add("shapes", 2, "primes", IsPrime);
        Add("shapes", 2, "cubes", IsCube);
        foreach (var b in new[] { 2, 3, 5, 10 })
            AddSequence("powers", 2, $"powers of {b}", Geometric(1, b));
        for (var s = 3; s <= 12; s++)
        {
            var sum = s;
            Add("digit sums", 2, $"numbers whose digits add up to {sum}", n => DigitSum(n) == sum);
        }
        for (var d = 1; d <= 9; d++)
        {
            var digit = d;
            Add("digits", 2, $"numbers containing the digit {digit}", n => HasDigit(n, digit));
            AddSequence("digits", 2, $"numbers written with only the digit {digit}", Recur(digit, 11 * digit, (a, b) => 10 * b + digit));
        }

        // Cost 3: shapes that need a second look, powers with a head
        // start, and patterns across the digits.
        Add("polygons", 3, "triangular numbers, the sums 1, 1 + 2, 1 + 2 + 3 and so on", n => IsSquare(8 * n + 1));
        Add("polygons", 3, "a number times the next one, like 3 times 4", n => IsOblong(n));
        AddSequence("polygons", 3, "pentagonal numbers, which go up by 4, then 7, then 10 and so on", Polynomial(k => k * (3 * k - 1) / 2));
        AddSequence("polygons", 3, "hexagonal numbers, which go up by 5, then 9, then 13 and so on", Polynomial(k => k * (2 * k - 1)));
        Add("rarer shapes", 3, "Fibonacci numbers, where each is the sum of the two before", IsFibonacci);
        AddSequence("rarer shapes", 3, "factorials: 1, 1 times 2, 1 times 2 times 3 and so on", Factorials());
        AddSequence("rarer shapes", 3, "fourth powers, the squares of squares", Polynomial(k => k * k * k * k));
        foreach (var (a, b) in new[] { (3, 2), (5, 2), (7, 2), (2, 3), (4, 3), (2, 5) })
            AddSequence("scaled powers", 3, $"{a} times a power of {b}", Geometric(a, b));
        Add("digit patterns", 3, "numbers with a repeated digit", HasRepeatedDigit);
        Add("digit patterns", 3, "numbers of two or more digits, each digit larger than the one before", n => DigitsRun(n, rising: true));
        Add("digit patterns", 3, "numbers of two or more digits, each digit smaller than the one before", n => DigitsRun(n, rising: false));
        Add("digit patterns", 3, "numbers of two or more digits that read the same backwards", n => n >= 10 && IsPalindrome(n));

        // Cost 4: a shape moved or stretched, the primes' relations,
        // sequences that grow out of their own last terms, and two
        // rules joined by or.
        Add("near shapes", 4, "1 more than a square", n => n >= 2 && IsSquare(n - 1));
        Add("near shapes", 4, "1 less than a square", n => IsSquare(n + 1));
        Add("near shapes", 4, "twice a square", n => n % 2 == 0 && IsSquare(n / 2));
        Add("near shapes", 4, "1 more than a cube", n => n >= 2 && IsCube(n - 1));
        Add("near shapes", 4, "1 less than a cube", n => IsCube(n + 1));
        Add("near shapes", 4, "1 more than a triangular number", n => n >= 2 && IsSquare(8 * (n - 1) + 1));
        AddSequence("near shapes", 4, "1 less than a power of 2", Geometric(2, 2).Select(p => p - 1));
        AddSequence("near shapes", 4, "1 more than a power of 2", Geometric(1, 2).Select(p => p + 1));
        Add("prime kin", 4, "squares of primes", n => IsSquare(n) && IsPrime((int)Math.Sqrt(n)));
        Add("prime kin", 4, "products of two primes, like 6 or 9", n => PrimeFactors(n) == 2);
        Add("prime kin", 4, "twice a prime", n => n % 2 == 0 && IsPrime(n / 2));
        Add("prime kin", 4, "1 less than a prime", n => IsPrime(n + 1));
        AddSequence("prime kin", 4, "products of the first primes: 2, 2 times 3, 2 times 3 times 5 and so on", Primorials());
        foreach (var (a, b) in new[] { (1, 3), (1, 4), (2, 5), (3, 4) })
            AddSequence("recurrences", 4, $"from {a} and {b}, each is the sum of the two before", Recur(a, b, (x, y) => x + y));
        AddSequence("recurrences", 4, "from 1 and 2, each is twice the one before plus the one before that", Recur(1, 2, (x, y) => x + 2 * y));
        AddSequence("recurrences", 4, "from 1 and 3, each is the one before plus twice the one before that", Recur(1, 3, (x, y) => 2 * x + y));
        AddSequence("recurrences", 4, "from 1, 2 and 4, each is the sum of the three before", Tribonacci());
        Add("either", 4, "either squares or cubes", n => IsSquare(n) || IsCube(n));
        Add("either", 4, "either squares or powers of 2", n => IsSquare(n) || (n & (n - 1)) == 0);
        for (var a = 7; a <= 12; a++)
            for (var b = a + 1; b <= 13; b++)
            {
                if (b % a == 0)
                    continue;
                var (one, other) = (a, b);
                Add("either", 4, $"multiples of either {one} or {other}", n => n % one == 0 || n % other == 0);
            }

        // Cost 5: two rules joined by and, named as one thing, and the
        // running sums of shapes.
        Add("both", 5, "odd squares", n => n % 2 == 1 && IsSquare(n));
        Add("both", 5, "even squares", n => n % 2 == 0 && IsSquare(n));
        foreach (var d in new[] { 1, 3, 7, 9 })
        {
            var digit = d;
            Add("both", 5, $"primes ending in {digit}", n => n % 10 == digit && IsPrime(n));
        }
        foreach (var m in new[] { 3, 7 })
            for (var d = 1; d <= 9; d++)
            {
                var (of, digit) = (m, d);
                Add("multiples with endings", 5, $"multiples of {of} ending in {digit}", n => n % of == 0 && n % 10 == digit);
            }
        AddSequence("sums", 5, "sums of the first squares: 1, 1 + 4, 1 + 4 + 9 and so on", Polynomial(k => k * (k + 1) * (2 * k + 1) / 6));
        AddSequence("sums", 5, "sums of the first triangular numbers: 1, 1 + 3, 1 + 3 + 6 and so on", Polynomial(k => k * (k + 1) * (k + 2) / 6));
        AddSequence("sums", 5, "sums of two squares next to each other, like 4 plus 9", Polynomial(k => k * k + (k - 1) * (k - 1)));
        AddSequence("sums", 5, "differences of two cubes next to each other, like 27 minus 8", Polynomial(k => k * k * k - (k - 1) * (k - 1) * (k - 1)));
        return rules;
    }

    // -- Sequences, ascending. Most never end: the rule stops taking
    // from one at SequenceLimit, long before a long overflows. --

    private static IEnumerable<long> Geometric(long first, long ratio)
    {
        for (var value = first; value <= Rule.SequenceLimit; value *= ratio)
            yield return value;
    }

    /// <summary>f(1), f(2), f(3) ... for an increasing f.</summary>
    private static IEnumerable<long> Polynomial(Func<long, long> f)
    {
        for (long k = 1; ; k++)
            yield return f(k);
    }

    /// <summary>From a and b, each next term made of the two before:
    /// <paramref name="next"/> takes the older and the newer.</summary>
    private static IEnumerable<long> Recur(long a, long b, Func<long, long, long> next)
    {
        yield return a;
        while (true)
        {
            yield return b;
            (a, b) = (b, next(a, b));
        }
    }

    private static IEnumerable<long> Tribonacci()
    {
        var (a, b, c) = (1L, 2L, 4L);
        while (true)
        {
            yield return a;
            (a, b, c) = (b, c, a + b + c);
        }
    }

    private static IEnumerable<long> Factorials()
    {
        var value = 1L;
        for (long k = 2; ; k++)
        {
            yield return value;
            value *= k;
        }
    }

    private static IEnumerable<long> Primorials()
    {
        var value = 1L;
        for (var p = 2; ; p++)
        {
            if (!IsPrime(p))
                continue;
            value *= p;
            yield return value;
        }
    }

    // -- Predicates. Math.Sqrt is correctly rounded by IEEE 754, so it
    // is the same on every machine; nothing here may use Math.Pow or
    // the like, which is not. --

    private static bool IsSquare(int n)
    {
        if (n < 0)
            return false;
        var root = (int)Math.Sqrt(n);
        return root * root == n || (root + 1) * (root + 1) == n;
    }

    private static bool IsOblong(int n)
    {
        var root = (int)Math.Sqrt(n);
        return root * (root + 1) == n;
    }

    private static bool IsCube(int n)
    {
        for (var root = 0; root * root * root <= n; root++)
            if (root * root * root == n)
                return true;
        return false;
    }

    private static bool IsPrime(int n)
    {
        if (n < 2)
            return false;
        for (var d = 2; d * d <= n; d++)
            if (n % d == 0)
                return false;
        return true;
    }

    /// <summary>How many primes multiply to n, counting repeats.</summary>
    private static int PrimeFactors(int n)
    {
        var count = 0;
        for (var d = 2; d * d <= n; d++)
            for (; n % d == 0; n /= d)
                count++;
        return n > 1 ? count + 1 : count;
    }

    private static bool IsFibonacci(int n)
    {
        var (a, b) = (1, 2);
        while (a < n)
            (a, b) = (b, a + b);
        return a == n;
    }

    private static int DigitSum(int n)
    {
        var sum = 0;
        for (; n > 0; n /= 10)
            sum += n % 10;
        return sum;
    }

    private static bool HasDigit(int n, int digit)
    {
        for (; n > 0; n /= 10)
            if (n % 10 == digit)
                return true;
        return false;
    }

    private static bool IsPalindrome(int n)
    {
        var (reversed, rest) = (0, n);
        for (; rest > 0; rest /= 10)
            reversed = reversed * 10 + rest % 10;
        return reversed == n;
    }

    private static bool HasRepeatedDigit(int n)
    {
        var seen = 0;
        for (; n > 0; n /= 10)
        {
            var bit = 1 << (n % 10);
            if ((seen & bit) != 0)
                return true;
            seen |= bit;
        }
        return false;
    }

    /// <summary>Two or more digits, strictly rising (or falling) read
    /// left to right. One digit is left out, since nothing rises in
    /// it, and the rule's name says so: "no" to 7 must not turn out to
    /// have been a trick.</summary>
    private static bool DigitsRun(int n, bool rising)
    {
        if (n < 10)
            return false;
        // Read right to left, so rising left to right is falling here.
        var right = n % 10;
        for (n /= 10; n > 0; n /= 10)
        {
            var left = n % 10;
            if (rising ? left >= right : left <= right)
                return false;
            right = left;
        }
        return true;
    }
}
