using System.Globalization;

namespace Lightspeed.PuzzleSet;

/// <summary>
/// Find The Rules: each round has a hidden rule and shows a few numbers
/// that fit it; the player enters numbers until enough of them fit, and
/// too many that do not lose the round and a life. A cousin of Wason's
/// 2-4-6 task and of Eleusis, turned round: the rule is never asked
/// for, only more of its members, so the confirming guess is the
/// winning one, and a wrong guess is an experiment paid for out of a
/// budget.
///
/// That budget, the number of wrong guesses that lose the round, rises
/// with the round and is said at its start, and is a tell: only rules
/// whose cost fits the budget are drawn. It is a ceiling and not a
/// label - the pool is everything cheaper too - so it says how hard
/// the round may be, never which rule it is; <see cref="Entropy"/>
/// measures how much it leaves unknown.
///
/// Everything about round r comes from the stream ("round", r), and
/// nothing drawn depends on the lives or on how the player played, so
/// two players on one seed meet the same rounds. Nothing that decides a
/// draw uses Math.Pow or its kin, which may differ between machines
/// and runtimes where multiplication may not: a seed is a promise.
/// </summary>
public sealed class FindTheRules : Puzzle
{
    /// <summary>Examples shown: at least, and at most.</summary>
    internal const int FewestExamples = 3, MostExamples = 5;

    /// <summary>Members a range must leave over, beyond the examples
    /// and the finds, so the last find is not forced.</summary>
    private const int Slack = 2;

    public override string Key => "find-the-rules";

    public override string Name => "Find The Rules";

    public override string Instructions =>
        "Each round has a hidden rule, and shows some numbers that fit it. Type numbers to find more that fit. "
        + "Find enough and the round is cleared; too many wrong guesses and it is lost, and a life with it. "
        + "A wrong guess is still a clue. The rule is named when the round ends, won or lost. "
        + "The more wrong guesses a round allows, the harder its rule may be. "
        + "Enter on a blank line says where things stand. See how many rounds you can clear.";

    protected override string InputName => "Number";

    public WholeNumberSetting LivesSetting { get; } = new("lives", "Lives", 3, 1, 9, 1, 2)
    {
        Description = "A lost round costs one. With 1, the first lost round ends the game.",
    };

    public WholeNumberSetting ExtraLifeEvery { get; } = new("extra-life", "Extra life every", 10, 0, 50, 1, 5)
    {
        Description = "In rounds cleared; 0 for never. Lives never go above the number you start with.",
    };

    public override IEnumerable<PuzzleSetting> Settings() =>
        new PuzzleSetting[] { LivesSetting, ExtraLifeEvery }.Concat(base.Settings());

    // -- The schedules --

    /// <summary>Wrong guesses that lose round <paramref name="round"/>
    /// (from 0): 2, 2, 3, 3 ... up to the costliest rule and two over,
    /// past which a larger budget would only make rounds easier.</summary>
    internal static int WrongToLose(int round) => Math.Min(2 + round / 2, RuleLibrary.HighestCost + 2);

    /// <summary>Numbers to find: 3, rising half as fast, up to 6. With
    /// the budget's ceiling that caps a round at 12 entries.</summary>
    internal static int ToFind(int round) => Math.Min(3 + round / 4, 6);

    /// <summary>The most a blind guesser may win a round by luck. Loose
    /// for the opening rounds, which lets the dense rules (even numbers
    /// are half of everything) serve as the warm-up and retires them
    /// afterwards.</summary>
    internal static double LuckLine(int round) => round switch
    {
        0 => 0.35,
        1 => 0.25,
        2 => 0.15,
        _ => 0.05,
    };

    /// <summary>Past this round the schedules are flat, and every round
    /// has the same pool.</summary>
    private const int Plateau = 12;

    /// <summary>The chance of finding <paramref name="find"/> members
    /// before <paramref name="wrong"/> misses by guessing blindly, when
    /// the fraction <paramref name="density"/> of the range fits: the
    /// sum over k from 0 to wrong - 1 of C(find - 1 + k, k) d^find (1 - d)^k.
    /// Multiplication only.</summary>
    internal static double WinByLuck(double density, int find, int wrong)
    {
        var all = 1.0;
        for (var i = 0; i < find; i++)
            all *= density;
        // term_k = C(find - 1 + k, k) (1 - d)^k, each from the last.
        double term = 1, sum = 0;
        for (var k = 0; k < wrong; k++)
        {
            sum += term;
            term *= (1 - density) * (find + k) / (k + 1);
        }
        return all * sum;
    }

    // -- The pool --

    /// <summary>A rule as a round might draw it: the range solved for,
    /// and how likely the draw is.</summary>
    internal sealed record Candidate(Rule Rule, int High, double Probability);

    /// <summary>The families of one round's pool, each with its weight
    /// in thousandths.</summary>
    private sealed record PoolOf(IReadOnlyList<(int Weight, IReadOnlyList<(Rule Rule, int High)> Rules)> Families, int TotalWeight);

    private static readonly Lazy<PoolOf>[] Pools = Enumerable.Range(0, Plateau + 1)
        .Select(round => new Lazy<PoolOf>(() => BuildPool(round)))
        .ToArray();

    /// <summary>0.7 to the power of the index, in thousandths, by hand:
    /// how much a family's weight falls for each point its cost is
    /// under the budget. 1 would make the budget say nothing about the
    /// rule; near 0 would make it name the cost.</summary>
    private static readonly int[] WeightUnderBudget = { 1000, 700, 490, 343, 240, 168, 117 };

    /// <summary>The smallest range in which the rule has members enough
    /// and luck is under the line, or 0 when there is none.</summary>
    private static int SolveRange(Rule rule, int find, int wrong, double line)
    {
        for (var step = 0; step < Rule.Ladder.Length; step++)
        {
            var members = rule.MembersUpTo(step);
            if (members >= MostExamples + find + Slack
                && WinByLuck((double)members / Rule.Ladder[step], find, wrong) <= line)
                return Rule.Ladder[step];
        }
        return 0;
    }

    private static PoolOf BuildPool(int round)
    {
        var (find, wrong, line) = (ToFind(round), WrongToLose(round), LuckLine(round));
        var families = new List<(int, IReadOnlyList<(Rule, int)>)>();
        var total = 0;
        foreach (var family in RuleLibrary.All.Where(r => r.Cost <= wrong).GroupBy(r => r.Family))
        {
            var rules = family
                .Select(rule => (rule, SolveRange(rule, find, wrong, line)))
                .Where(solved => solved.Item2 > 0)
                .ToList();
            if (rules.Count == 0)
                continue;
            var weight = WeightUnderBudget[Math.Min(wrong - family.First().Cost, WeightUnderBudget.Length - 1)];
            families.Add((weight, rules));
            total += weight;
        }
        return new PoolOf(families, total);
    }

    /// <summary>Every rule round <paramref name="round"/> might draw,
    /// after both filters, with its chance. For tests and tuning.</summary>
    internal static IReadOnlyList<Candidate> Pool(int round)
    {
        var pool = Pools[Math.Min(round, Plateau)].Value;
        return pool.Families
            .SelectMany(f => f.Rules.Select(r => new Candidate(
                r.Rule, r.High, (double)f.Weight / pool.TotalWeight / f.Rules.Count)))
            .ToList();
    }

    /// <summary>What the player cannot know about the round's rule
    /// before seeing an example, in bits: 2 to this power is how many
    /// equally likely rules it feels like.</summary>
    internal static double Entropy(int round) =>
        -Pool(round).Sum(c => c.Probability * Math.Log2(c.Probability));

    // -- A round --

    internal sealed record Round(Rule Rule, int High, int Find, int Wrong, IReadOnlyList<int> Examples);

    /// <summary>Round <paramref name="round"/> of a seed: the family,
    /// the rule in it, and the examples, in that order from one stream.
    /// The most examples are always drawn, so the stream is spent alike
    /// however many are shown.
    ///
    /// How many are shown is settled against the version space: of the
    /// rules this round could have drawn, those that fit every example
    /// shown; and the safe set, the numbers that fit all of those. With
    /// fewer safe numbers than there are to find, the player has to
    /// commit to a guess at the rule and spend wrong guesses testing
    /// it, so examples are added until the safe set is large enough or
    /// there are no more to add. The player never sees the library;
    /// this is the generator's yardstick, not a solver.</summary>
    internal static Round Draw(Streams streams, int round)
    {
        var rng = streams.Get("round", round);
        var pool = Pools[Math.Min(round, Plateau)].Value;
        var pick = rng.Next(pool.TotalWeight);
        var family = pool.Families[0];
        foreach (var candidate in pool.Families)
        {
            family = candidate;
            if ((pick -= candidate.Weight) < 0)
                break;
        }
        var (rule, high) = family.Rules[rng.Next(family.Rules.Count)];

        var members = Enumerable.Range(1, high).Where(rule.Fits).ToArray();
        for (var i = 0; i < MostExamples; i++)
        {
            var from = i + rng.Next(members.Length - i);
            (members[i], members[from]) = (members[from], members[i]);
        }

        var find = ToFind(round);
        var others = pool.Families.SelectMany(f => f.Rules).Select(r => r.Rule).ToList();
        var shown = FewestExamples;
        while (shown < MostExamples && SafeCount(others, members.AsSpan(0, shown), high) < find)
            shown++;
        return new Round(
            rule, high, find, WrongToLose(round), members.Take(shown).OrderBy(n => n).ToArray());
    }

    /// <summary>How many numbers in range, beyond the examples, fit
    /// every rule that fits all the examples.</summary>
    internal static int SafeCount(IReadOnlyList<Rule> rules, ReadOnlySpan<int> examples, int high)
    {
        var space = new List<Rule>();
        foreach (var rule in rules)
        {
            var fitsAll = true;
            foreach (var example in examples)
                fitsAll &= rule.Fits(example);
            if (fitsAll)
                space.Add(rule);
        }
        var safe = 0;
        for (var number = 1; number <= high; number++)
            if (!examples.Contains(number) && space.TrueForAll(rule => rule.Fits(number)))
                safe++;
        return safe;
    }

    // -- The game --

    private Streams _streams = null!;
    private int _roundIndex;
    private Round _round = null!;
    private readonly List<int> _found = new();
    private readonly List<int> _missed = new();

    public int Lives { get; private set; }

    public int Cleared { get; private set; }

    /// <summary>The round being played. For tests.</summary>
    internal Round Current => _round;

    public override IReadOnlyList<string> Start(Streams streams)
    {
        _streams = streams;
        Lives = LivesSetting.Value;
        Cleared = 0;
        _roundIndex = -1;
        NextRound();
        // Where things stand is said next, and for a round with nothing
        // tried yet that is the whole of its opening.
        return Array.Empty<string>();
    }

    private string[] NextRound()
    {
        _round = Draw(_streams, ++_roundIndex);
        _found.Clear();
        _missed.Clear();
        return new[]
        {
            $"Round {_roundIndex + 1}. 1 to {_round.High}.",
            $"These fit: {string.Join(", ", _round.Examples)}.",
            $"Find {_round.Find}. {_round.Wrong} wrong guesses lose the round.",
        };
    }

    private static string Count(int count, string one, string many) =>
        count == 1 ? $"1 {one}" : $"{count} {many}";

    private string MoreWrong(int left) =>
        left == 1 ? "1 more wrong guess loses the round" : $"{left} more wrong guesses lose the round";

    public override string Status
    {
        get
        {
            var fit = _round.Examples.Concat(_found).OrderBy(n => n);
            var not = _missed.Count == 0 ? "" : $" These do not: {string.Join(", ", _missed.OrderBy(n => n))}.";
            return $"Round {_roundIndex + 1}, 1 to {_round.High}. These fit: {string.Join(", ", fit)}.{not} "
                + $"{_found.Count} of {_round.Find} found, {MoreWrong(_round.Wrong - _missed.Count)}. "
                + $"{Count(Lives, "life", "lives")}.";
        }
    }

    /// <summary>The finds of a round climb a major chord that always
    /// arrives on the octave, so the last find is heard as an arrival
    /// whatever the number to find: the last <c>Find</c> of these.</summary>
    private static readonly int[] Chord = { -8, -5, 0, 4, 7, 12 };

    public override MoveResult Apply(string move)
    {
        if (Finished)
            return MoveResult.Refused("This game is over.");
        if (!int.TryParse(move.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var guess)
            || guess < 1 || guess > _round.High)
            return MoveResult.Refused($"A number from 1 to {_round.High}.");
        if (_round.Examples.Contains(guess))
            return MoveResult.Refused($"{guess} was given.");
        if (_found.Contains(guess) || _missed.Contains(guess))
            return MoveResult.Refused($"{guess} was tried.");

        var rule = $"The rule was: {_round.Rule.Name}.";
        var lines = new List<string>();
        if (_round.Rule.Fits(guess))
        {
            _found.Add(guess);
            var left = _round.Find - _found.Count;
            var semitones = Chord[Chord.Length - 1 - left];
            if (left > 0)
                return MoveResult.Played(PuzzleSound.Success, semitones, $"Yes. {left} to find.");

            Cleared++;
            lines.Add("Yes. " + rule);
            // Capped at the lives the game began with: uncapped, a
            // player losing rounds more rarely than they earn lives
            // would drift upward for ever, where a bounded walk meets
            // a long enough run of losses sooner or later, so every
            // game ends. The count toward the next one carries on.
            if (ExtraLifeEvery.Value > 0 && Cleared % ExtraLifeEvery.Value == 0 && Lives < LivesSetting.Value)
            {
                Lives++;
                lines.Add($"Extra life. {Count(Lives, "life", "lives")}.");
            }
            lines.AddRange(NextRound());
            return MoveResult.Played(PuzzleSound.Success, semitones, lines.ToArray());
        }

        _missed.Add(guess);
        var more = _round.Wrong - _missed.Count;
        // The fail tone sinks as the budget runs out, and drops the
        // octave when the round goes.
        if (more > 0)
            return MoveResult.Played(PuzzleSound.Fail, -Math.Max(0, 6 - more), $"No. {MoreWrong(more)}.");

        Lives--;
        lines.Add("No. " + rule);
        if (Lives > 0)
        {
            lines.Add($"{Count(Lives, "life", "lives")} left.");
            lines.AddRange(NextRound());
        }
        else
        {
            Finished = true;
            var extra = ExtraLifeEvery.Value > 0
                ? $", with an extra life every {Count(ExtraLifeEvery.Value, "round", "rounds")}"
                : "";
            // The lives are named because 40 rounds on 9 lives and 40
            // on 1 are different feats.
            lines.Add($"No lives left. Cleared {Count(Cleared, "round", "rounds")} "
                + $"on {Count(LivesSetting.Value, "life", "lives")}{extra}.");
        }
        return MoveResult.Played(PuzzleSound.Fail, -12, lines.ToArray());
    }
}
