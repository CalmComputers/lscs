namespace Lightspeed.PuzzleSet;

/// <summary>
/// One hidden rule of Find The Rules: a predicate over the whole
/// numbers from 1 up, the name said when the round ends ("The rule
/// was: multiples of 7"), a cost - how hard it is to see, 1 upward,
/// assigned by hand - and the family it is drawn through. A round draws
/// a family first and a rule within it second, so a family of one
/// (squares, beside primes and powers of two) is not drowned by a
/// family of thirty-six remainders, and a wide family still adds its
/// width to what the player cannot know beforehand.
///
/// A rule has no range of its own. The round solves for one
/// (<see cref="FindTheRules.Pool"/>), from how many numbers up to each
/// step of <see cref="Ladder"/> fit.
/// </summary>
public sealed class Rule
{
    /// <summary>The ranges a round can have: 1 to one of these. Round
    /// figures, because the range is spoken.</summary>
    internal static readonly int[] Ladder = { 20, 30, 50, 100, 200, 500, 1000, 2000, 5000, 10000 };

    private readonly Func<int, bool> _fits;
    private int[]? _members;

    public Rule(string family, int cost, string name, Func<int, bool> fits)
    {
        (Family, Cost, Name, _fits) = (family, cost, name, fits);
    }

    public string Family { get; }
    public int Cost { get; }
    public string Name { get; }

    public bool Fits(int number) => number >= 1 && _fits(number);

    /// <summary>How many numbers from 1 to <c>Ladder[step]</c> fit.
    /// Counted once per rule; two threads counting at once write the
    /// same answer.</summary>
    internal int MembersUpTo(int step)
    {
        if (_members is not { } members)
        {
            members = new int[Ladder.Length];
            var (count, at) = (0, 0);
            for (var number = 1; at < Ladder.Length; number++)
            {
                if (_fits(number))
                    count++;
                if (number == Ladder[at])
                    members[at++] = count;
            }
            _members = members;
        }
        return members[step];
    }

    public override string ToString() => Name;
}

/// <summary>Every rule there is. Growing the puzzle is adding lines
/// here - and moving <see cref="FindTheRules.Version"/>, because a
/// change to the library changes what a seed draws.</summary>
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

        // Cost 1: residues, under the three names they go by. These are
        // the widest families on purpose: the first rounds have the
        // smallest pool, and need the most rules in it.
        Add("multiples", 1, "even numbers", n => n % 2 == 0);
        for (var m = 3; m <= 12; m++)
        {
            var of = m;
            Add("multiples", 1, $"multiples of {of}", n => n % of == 0);
        }
        Add("remainders", 1, "odd numbers", n => n % 2 == 1);
        for (var m = 3; m <= 9; m++)
            for (var r = 1; r < m; r++)
            {
                var (of, more) = (m, r);
                Add("remainders", 1, $"{more} more than a multiple of {of}", n => n % of == more);
            }
        for (var d = 1; d <= 9; d++)
        {
            var digit = d;
            Add("endings", 1, $"numbers ending in {digit}", n => n % 10 == digit);
        }

        // Cost 2: the shapes everyone has met, and the plain digit rules.
        Add("shapes", 2, "squares", IsSquare);
        Add("shapes", 2, "primes", IsPrime);
        Add("shapes", 2, "powers of 2", n => (n & (n - 1)) == 0);
        for (var s = 3; s <= 12; s++)
        {
            var sum = s;
            Add("digit sums", 2, $"numbers whose digits add up to {sum}", n => DigitSum(n) == sum);
        }
        for (var d = 1; d <= 9; d++)
        {
            var digit = d;
            Add("digits", 2, $"numbers containing the digit {digit}", n => HasDigit(n, digit));
        }

        // Cost 3: shapes that need a second look, and patterns across
        // the digits.
        Add("rarer shapes", 3, "cubes", IsCube);
        Add("rarer shapes", 3, "triangular numbers, the sums 1, 1 + 2, 1 + 2 + 3 and so on", n => IsSquare(8 * n + 1));
        Add("rarer shapes", 3, "Fibonacci numbers, where each is the sum of the two before", IsFibonacci);
        Add("digit patterns", 3, "numbers that read the same backwards", IsPalindrome);
        Add("digit patterns", 3, "numbers with a repeated digit", HasRepeatedDigit);
        Add("digit patterns", 3, "numbers of two or more digits, each digit larger than the one before", n => DigitsRun(n, rising: true));
        Add("digit patterns", 3, "numbers of two or more digits, each digit smaller than the one before", n => DigitsRun(n, rising: false));

        // Cost 4: a shape moved or stretched, and two rules joined by or.
        Add("near shapes", 4, "1 more than a square", n => IsSquare(n - 1));
        Add("near shapes", 4, "1 less than a square", n => IsSquare(n + 1));
        Add("near shapes", 4, "twice a square", n => n % 2 == 0 && IsSquare(n / 2));
        Add("near shapes", 4, "1 less than a power of 2", n => (n & (n + 1)) == 0);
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

        // Cost 5: two rules joined by and, named as one thing.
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
        return rules;
    }

    // Math.Sqrt is correctly rounded by IEEE 754, so this is the same
    // on every machine; nothing here may use Math.Pow or the like,
    // which is not.
    private static bool IsSquare(int n)
    {
        if (n < 0)
            return false;
        var root = (int)Math.Sqrt(n);
        return root * root == n || (root + 1) * (root + 1) == n;
    }

    private static bool IsCube(int n)
    {
        for (var root = 1; root * root * root <= n; root++)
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
