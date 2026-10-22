namespace Lightspeed.PuzzleSet;

/// <summary>
/// One pattern Pattern Tennis can be playing: a sequence of whole
/// numbers in order, as far as the game's largest number, with the
/// name said when it is forgotten or was the answer. Find The Rules'
/// rules come in as their members in order; the bounded families
/// (<see cref="PatternLibrary"/>) go up and down and repeat, which a
/// rule, being a set, cannot.
/// </summary>
internal sealed class Pattern
{
    private readonly Dictionary<int, List<int>> _at = new();

    public Pattern(string family, int cost, string name, int[] terms)
    {
        (Family, Cost, Name, Terms) = (family, cost, name, terms);
        for (var i = 0; i < terms.Length; i++)
        {
            if (!_at.TryGetValue(terms[i], out var places))
                _at[terms[i]] = places = new List<int>();
            places.Add(i);
        }
    }

    public string Family { get; }
    public int Cost { get; }
    public string Name { get; }
    public int[] Terms { get; }

    private static readonly List<int> Nowhere = new();

    /// <summary>Where a number stands in the sequence, in order.</summary>
    public IReadOnlyList<int> PlacesOf(int number) => _at.TryGetValue(number, out var places) ? places : Nowhere;

    public override string ToString() => Name;
}

/// <summary>
/// Every pattern there is, for one largest number: Find The Rules'
/// library in order, then the families that stay small. A pattern
/// with fewer than six members under the largest number is left out,
/// as is one whose members are another's exactly.
/// </summary>
internal static class PatternLibrary
{
    /// <summary>How long a repeating pattern is written out: longer
    /// than any rally needs, since a rally is matched anywhere along
    /// it and a court holds <see cref="Court.Width"/> numbers.</summary>
    internal const int Repeats = 240;

    private static readonly Dictionary<int, IReadOnlyList<Pattern>> Built = new();
    private static readonly object Lock = new();

    public static IReadOnlyList<Pattern> For(int largest)
    {
        lock (Lock)
        {
            if (!Built.TryGetValue(largest, out var library))
                Built[largest] = library = Build(largest);
            return library;
        }
    }

    private static List<Pattern> Build(int largest)
    {
        var patterns = new List<Pattern>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(string family, int cost, string name, IEnumerable<int> terms)
        {
            var kept = terms.TakeWhile(t => t >= 0 && t <= largest).Take(Repeats).ToArray();
            if (kept.Length >= 6 && seen.Add(string.Join(",", kept)))
                patterns.Add(new Pattern(family, cost, name, kept));
        }

        foreach (var rule in RuleLibrary.All)
            Add(rule.Family, rule.Cost, rule.Name, rule.Members);

        // Cost 2: counting down, round and round, back and forth.
        foreach (var (from, by) in new[] { (20, 1), (20, 2), (30, 3), (50, 5), (100, 7), (100, 9), (60, 4) })
            Add("countdowns", 2, $"counting down by {by} from {from}", Step(from, -by));
        for (var top = 3; top <= 9; top++)
            Add("cycles", 2, $"counting from 1 to {top} over and over", Cycle(Enumerable.Range(1, top)));
        foreach (var (low, high) in new[] { (1, 4), (1, 5), (0, 3), (2, 6), (1, 9) })
            Add("bounces", 2, $"counting from {low} up to {high} and back down, over and over", Bounce(low, high));

        // Cost 3: a repeating set of steps, and the last digits that
        // repeat.
        foreach (var (start, steps) in new (int, int[])[]
        {
            (1, new[] { 3, -1 }), (2, new[] { 2, -1 }), (1, new[] { 5, -3 }), (3, new[] { 4, -2 }),
            (50, new[] { -3, 1 }), (40, new[] { -5, 2 }), (1, new[] { 1, 1, -1 }), (10, new[] { 2, -3 }),
        })
            Add("steps", 3, $"{StepsName(steps)}, over and over, from {start}", Steps(start, steps));
        Add("last digits", 3, "the last digit of each square", Cycle(Enumerable.Range(1, 10).Select(k => k * k % 10)));
        Add("last digits", 3, "the last digit of each power of 2", Cycle(new[] { 2, 4, 8, 6 }));
        Add("last digits", 3, "the last digit of each power of 3", Cycle(new[] { 3, 9, 7, 1 }));

        // Cost 4: two counts taking turns, digit sums, and Collatz.
        foreach (var (a, b) in new[] { (1, 10), (1, 5), (2, 3) })
            Add("taking turns", 4, $"counting by {a} and by {b}, taking turns", Turns(k => a * k, k => b * k));
        Add("taking turns", 4, "counting up from 1 and down from 30, taking turns", Turns(k => k, k => 31 - k));
        Add("digits", 4, "the digit sum of each number from 1", Counting(1).Select(DigitSum));
        Add("last digits", 4, "the last digit of each triangular number", Cycle(Enumerable.Range(1, 20).Select(k => k * (k + 1) / 2 % 10)));
        foreach (var start in new[] { 6, 7, 9, 11, 12, 15, 19 })
            Add("collatz", 4, $"from {start}, halve it when even, otherwise triple it and add 1", Collatz(start));

        // Cost 5: sequences that feed on their own digits and their past.
        Add("last digits", 5, "the last digit of each Fibonacci number", FibonacciDigits());
        foreach (var start in new[] { 1, 3, 7 })
            Add("digits", 5, $"from {start}, add its digit sum each time", DigitSteps(start));
        Add("recaman", 5, "Recaman's: step back by 1, 2, 3 and so on when that lands on a new number above 0, forward otherwise", Recaman());
        return patterns;
    }

    private static IEnumerable<int> Counting(int from)
    {
        for (var k = from; ; k++)
            yield return k;
    }

    private static IEnumerable<int> Step(int from, int by)
    {
        for (var value = from; ; value += by)
            yield return value;
    }

    private static IEnumerable<int> Cycle(IEnumerable<int> period)
    {
        var terms = period.ToArray();
        for (var i = 0; i < Repeats; i++)
            yield return terms[i % terms.Length];
    }

    private static IEnumerable<int> Bounce(int low, int high)
    {
        var period = Enumerable.Range(low, high - low + 1)
            .Concat(Enumerable.Range(low + 1, high - low - 1).Reverse());
        return Cycle(period);
    }

    private static IEnumerable<int> Steps(int start, int[] steps)
    {
        var value = start;
        for (var i = 0; ; i++)
        {
            yield return value;
            value += steps[i % steps.Length];
        }
    }

    private static string StepsName(int[] steps) => string.Join(", then ", steps.Select(s =>
        s > 0 ? $"add {s}" : $"take away {-s}"));

    private static IEnumerable<int> Turns(Func<int, int> first, Func<int, int> second)
    {
        for (var k = 1; ; k++)
        {
            yield return first(k);
            yield return second(k);
        }
    }

    internal static int DigitSum(int n)
    {
        var sum = 0;
        for (; n > 0; n /= 10)
            sum += n % 10;
        return sum;
    }

    private static IEnumerable<int> DigitSteps(int start)
    {
        for (var value = start; ; value += DigitSum(value))
            yield return value;
    }

    private static IEnumerable<int> Collatz(int start)
    {
        var value = start;
        for (var i = 0; i < Repeats; i++)
        {
            yield return value;
            value = value % 2 == 0 ? value / 2 : 3 * value + 1;
        }
    }

    /// <summary>The Fibonacci numbers' last digits repeat every 60
    /// (Pisano's period for 10): a sequence of two earlier terms under
    /// a remainder has finitely many pairs to be in.</summary>
    private static IEnumerable<int> FibonacciDigits()
    {
        var (a, b) = (1, 1);
        for (var i = 0; i < Repeats; i++)
        {
            yield return a;
            (a, b) = (b, (a + b) % 10);
        }
    }

    private static IEnumerable<int> Recaman()
    {
        var seen = new HashSet<int> { 0 };
        var value = 0;
        for (var step = 1; ; step++)
        {
            var back = value - step;
            value = back > 0 && seen.Add(back) ? back : value + step;
            seen.Add(value);
            yield return value;
        }
    }
}

/// <summary>How forgotten patterns behave.</summary>
internal enum ForgetMode
{
    Forever,
    ForAWhile,
}

/// <summary>What one shot did: whether anything in play had it coming;
/// how many of the patterns in play with no strike against them it
/// broke, out of how many (one already struck was a weak guess, and
/// breaking it forgets it at no cost); what the shot costs, in percent
/// of a whole miss; and the things that happened because of it, in
/// order, as lines to say. The cost is how far the shot's support
/// falls short of the best-supported next number's, among those
/// unstruck patterns: the shot most of them had coming costs nothing,
/// however many others it breaks, because in a thick universe every
/// shot breaks most of what is in play.</summary>
internal sealed record ShotResult(
    bool Predicted, int Broken, int InPlay, int Cost, IReadOnlyList<string> Events, bool Void);

/// <summary>
/// The rally and the universe it implies (the knowledge base,
/// projects\puzzle-set.md, section 15.2). The court holds the last
/// <see cref="Width"/> places played; a pattern is in play when it is
/// not forgotten, it lines up with the court somewhere along its
/// sequence with at most one disagreement (a strike; none while the
/// court holds fewer than four numbers, when one strike would let
/// almost anything in), and it has a number to come next. Which
/// patterns are in play is never stored, only worked out: the
/// forgotten set is the one piece of state about them. A pattern that
/// was in play and would have two strikes is forgotten.
///
/// A number no pattern in play agrees with teeters, and after
/// <see cref="Teeter"/> shots blips out, leaving a gap that agrees
/// with anything: the strike it was goes with it, and a pattern that
/// was teetering on it is back to full strength. A gap does not close
/// up, because closing up would move every later number to a place it
/// was never played in and break what had been agreeing with them.
/// What dissolves is the rally: a forgotten pattern leaves the numbers
/// only it explained to teeter, and a court of nothing but gaps is the
/// void.
/// </summary>
internal sealed class Court
{
    /// <summary>How many of the latest places the patterns answer to.
    /// Older ones have left the court.</summary>
    internal const int Width = 8;

    /// <summary>How many numbers a pattern must have agreed with to be
    /// forgotten when it breaks: more than a serve and an exchange.
    /// One that has not is a guess, and breaking it only drops it from
    /// play. Without this a serve's long shots, and its near twins
    /// (counting to 7, to 8, to 9 over and over, after 3, 4, 5, 6),
    /// were forgotten by the handful at the first shot that told them
    /// apart.</summary>
    internal const int Established = 6;

    /// <summary>How many shots an unsupported number lasts.</summary>
    internal const int Teeter = 3;

    /// <summary>How many shots a forgotten pattern stays gone, when
    /// they come back at all.</summary>
    internal const int Return = 30;

    private readonly IReadOnlyList<Pattern> _library;
    private readonly ForgetMode _forgetting;
    // A gap is null.
    private readonly List<int?> _numbers = new();
    private readonly List<int> _ages = new();
    private readonly Dictionary<Pattern, int> _forgotten = new();

    public Court(IReadOnlyList<Pattern> library, ForgetMode forgetting)
    {
        _library = library;
        _forgetting = forgetting;
    }

    /// <summary>Shots played so far, both sides'.</summary>
    public int Shots { get; private set; }

    /// <summary>The court's places, oldest first; a gap is null.</summary>
    public IReadOnlyList<int?> Numbers => _numbers;

    public bool IsTeetering(int index) => _ages[index] > 0;

    public int ForgottenCount => _forgotten.Count;

    public IReadOnlyList<Pattern> Library => _library;

    public bool IsForgotten(Pattern pattern) => _forgotten.ContainsKey(pattern);

    /// <summary>Start a rally on these numbers, all standing.</summary>
    public void Serve(IEnumerable<int> numbers)
    {
        _numbers.Clear();
        _ages.Clear();
        foreach (var number in numbers)
        {
            _numbers.Add(number);
            _ages.Add(0);
        }
    }

    // -- Fitting --

    /// <summary>A pattern in play: how many strikes it has against the
    /// court, and the places along its sequence where the court lines
    /// up with that many.</summary>
    internal sealed record Live(Pattern Pattern, int Strikes, IReadOnlyList<int> Offsets)
    {
        /// <summary>What it has coming after a court of
        /// <paramref name="places"/> places, one per place it lines up.</summary>
        public IEnumerable<int> Next(int places) => Offsets.Select(o => Pattern.Terms[o + places]).Distinct();
    }

    private static int Allowed(int numbers) => numbers >= 4 ? 1 : 0;

    /// <summary>Line a pattern up with a court. A place with at most
    /// one disagreement agrees with the first number or the second, so
    /// those are the only places tried; gaps agree with anything.
    /// Returns the fewest disagreements anywhere (2 standing for two
    /// or more), and the places with the fewest that the pattern goes
    /// on past, with that number. A court of gaps alone lines up with
    /// nothing.</summary>
    internal static (int Any, int Live, List<int> Offsets) Align(Pattern pattern, IReadOnlyList<int?> court)
    {
        var count = court.Count;
        var (any, live) = (2, 2);
        var offsets = new List<int>();
        var (first, second) = (-1, -1);
        for (var i = 0; i < count && second < 0; i++)
            if (court[i] is not null)
            {
                if (first < 0)
                    first = i;
                else
                    second = i;
            }
        if (first < 0)
            return (any, live, offsets);
        var tried = new HashSet<int>();
        void Try(int offset)
        {
            if (offset < 0 || offset + count > pattern.Terms.Length || !tried.Add(offset))
                return;
            var misses = 0;
            for (var i = 0; i < count && misses < 2; i++)
                if (court[i] is { } number && pattern.Terms[offset + i] != number)
                    misses++;
            any = Math.Min(any, misses);
            if (offset + count >= pattern.Terms.Length || misses >= 2)
                return;
            if (misses < live)
            {
                live = misses;
                offsets.Clear();
            }
            if (misses == live)
                offsets.Add(offset);
        }
        foreach (var place in pattern.PlacesOf(court[first]!.Value))
            Try(place - first);
        if (second >= 0)
            foreach (var place in pattern.PlacesOf(court[second]!.Value))
                Try(place - second);
        offsets.Sort();
        return (any, live, offsets);
    }

    /// <summary>Every pattern in play against the court as it stands,
    /// in library order.</summary>
    public List<Live> InPlay() => InPlay(_numbers);

    private List<Live> InPlay(IReadOnlyList<int?> court)
    {
        var allowed = Allowed(court.Count(n => n is not null));
        var live = new List<Live>();
        foreach (var pattern in _library)
        {
            if (_forgotten.ContainsKey(pattern))
                continue;
            var (_, strikes, offsets) = Align(pattern, court);
            if (offsets.Count > 0 && strikes <= allowed)
                live.Add(new Live(pattern, strikes, offsets));
        }
        return live;
    }

    /// <summary>What the patterns in play have coming next, each number
    /// with the patterns that would play it, numbers in order.</summary>
    public SortedDictionary<int, List<Live>> Predictions(List<Live> inPlay)
    {
        var next = new SortedDictionary<int, List<Live>>();
        foreach (var live in inPlay)
            foreach (var number in live.Next(_numbers.Count))
            {
                if (!next.TryGetValue(number, out var by))
                    next[number] = by = new List<Live>();
                by.Add(live);
            }
        return next;
    }

    /// <summary>How many different numbers the patterns in play would
    /// have next if this were played: the computer's measure of how
    /// much a shot leaves the player to work out. Forgetting is left
    /// out; it is a look ahead, not the shot.</summary>
    public int AmbiguityAfter(int number)
    {
        var court = _numbers.Append(number).TakeLast(Width).ToList();
        var next = new HashSet<int>();
        foreach (var live in InPlay(court))
            foreach (var n in live.Next(court.Count))
                next.Add(n);
        return next.Count;
    }

    // -- A shot --

    public ShotResult Play(int number)
    {
        var events = new List<string>();
        var before = InPlay();
        var places = _numbers.Count;
        var standingBefore = _numbers.Count(n => n is not null);
        var predicted = before.Count(live => live.Next(places).Contains(number));
        var clean = before.Where(live => live.Strikes == 0).ToList();
        if (clean.Count == 0)
            clean = before;
        var support = new Dictionary<int, int>();
        foreach (var live in clean)
            foreach (var next in live.Next(places))
                support[next] = support.GetValueOrDefault(next) + 1;
        var cleanPredicted = support.GetValueOrDefault(number);
        var best = support.Count == 0 ? 0 : support.Values.Max();
        var cost = best == 0 ? 0 : 100 * (best - cleanPredicted) / best;

        _numbers.Add(number);
        _ages.Add(0);
        if (_numbers.Count > Width)
        {
            _numbers.RemoveAt(0);
            _ages.RemoveAt(0);
        }
        Shots++;
        Forget(before.Where(live => standingBefore - live.Strikes >= Established).ToList(), events);
        Bring(events);

        // Teetering: a number nothing in play agrees with ages; one
        // something agrees with again is rescued. Past its time it is
        // a gap.
        var standing = InPlay();
        var blipped = new List<int>();
        for (var i = 0; i < _numbers.Count; i++)
        {
            if (_numbers[i] is not { } here)
                continue;
            _ages[i] = Supported(i, standing) ? 0 : _ages[i] + 1;
            if (_ages[i] > Teeter)
            {
                blipped.Add(here);
                _numbers[i] = null;
                _ages[i] = 0;
            }
        }
        // Gaps at the front stand before nothing: dropping them moves
        // every place by the same step, which lines up the same.
        while (_numbers.Count > 0 && _numbers[0] is null)
        {
            _numbers.RemoveAt(0);
            _ages.RemoveAt(0);
        }
        if (blipped.Count > 0)
            events.Add($"{Join(blipped.Select(n => n.ToString()))} blipped out.");
        return new ShotResult(
            predicted > 0, clean.Count - cleanPredicted, clean.Count, cost, events, InPlay().Count == 0);
    }

    private bool Supported(int index, List<Live> inPlay)
    {
        foreach (var live in inPlay)
            foreach (var offset in live.Offsets)
                if (live.Pattern.Terms[offset + index] == _numbers[index])
                    return true;
        return false;
    }

    /// <summary>Hyperstition: what was in play, established, and now
    /// has two strikes is forgotten. A sentence each, since the names
    /// have commas and "and"s of their own; past two, the rest are
    /// counted.</summary>
    private void Forget(List<Live> wereInPlay, List<string> events)
    {
        var gone = new List<string>();
        foreach (var live in wereInPlay)
        {
            if (_forgotten.ContainsKey(live.Pattern) || Align(live.Pattern, _numbers).Any < 2)
                continue;
            _forgotten[live.Pattern] = Shots;
            gone.Add(live.Pattern.Name);
        }
        foreach (var name in gone.Take(gone.Count > 3 ? 2 : 3))
            events.Add($"Forgotten: {name}.");
        if (gone.Count > 3)
            events.Add($"And {gone.Count - 2} more forgotten.");
    }

    /// <summary>The swerves from the court as it stands: numbers that
    /// some pattern not forgotten has right after the last number
    /// played, with a pattern each, in order. A swerve is how a rally
    /// held by one pattern changes hands: it is in, at a cost, and
    /// strikes what was in play.</summary>
    public SortedDictionary<int, Pattern> Swerves()
    {
        var swerves = new SortedDictionary<int, Pattern>();
        if (_numbers.Count == 0 || _numbers[^1] is not { } last)
            return swerves;
        foreach (var pattern in _library)
        {
            if (_forgotten.ContainsKey(pattern))
                continue;
            foreach (var place in pattern.PlacesOf(last))
                if (place + 1 < pattern.Terms.Length)
                    swerves.TryAdd(pattern.Terms[place + 1], pattern);
        }
        return swerves;
    }

    /// <summary>Forgotten for a while: back after <see cref="Return"/>
    /// shots.</summary>
    private void Bring(List<string> events)
    {
        if (_forgetting != ForgetMode.ForAWhile)
            return;
        var back = _forgotten.Where(f => Shots - f.Value >= Return).Select(f => f.Key).ToList();
        foreach (var pattern in back)
        {
            _forgotten.Remove(pattern);
            events.Add($"Back: {pattern.Name}.");
        }
    }

    internal static string Join(IEnumerable<string> items)
    {
        var list = items.ToList();
        return list.Count switch
        {
            0 => "",
            1 => list[0],
            _ => string.Join(", ", list.Take(list.Count - 1)) + " and " + list[^1],
        };
    }
}

/// <summary>
/// Pattern Tennis: four numbers of a pattern, then the player and the
/// computer take turns adding one. A number is in when any pattern in
/// play has it coming; patterns break, are forgotten, and take with
/// them what only they explained (<see cref="Court"/>). Breaking
/// every pattern in play is a miss and costs a life; breaking some is
/// a glancing miss, and glancing misses add up against the tolerance
/// until they cost one too. A life lost starts a new rally; the game
/// ends with the last.
/// </summary>
public sealed class PatternTennis : Puzzle
{
    public override string Key => "pattern-tennis";

    public override string Name => "Pattern Tennis";

    /// <summary>2: established patterns, swerves, and a court of 8.</summary>
    public override int Version => 2;

    public override string Instructions =>
        "Four numbers of a pattern are served, then you and the computer take turns adding the next. "
        + "Your number is in if any pattern still in play has it coming, and the computer may change "
        + "patterns on you. A pattern that has two numbers against it is forgotten, and numbers no "
        + "pattern explains teeter for a few shots, then blip out, which can bring others down. Break "
        + "every pattern in play and you lose a life; break some and it is a glancing miss, and enough "
        + "of those cost a life too. A number nothing in play has coming, but that some pattern has "
        + "right after the last number, is a swerve: it is in, at a cost, and it is how you change "
        + "patterns. Enter on an empty line reads the rally.";

    public ChoiceSetting Computer { get; } = Choice("computer", "Computer", "steady",
        ("off", "You alone"), ("steady", "Steady"), ("tricky", "Tricky"), ("mean", "Mean"));

    public WholeNumberSetting Difficulty { get; } = new("difficulty", "Difficulty", 2, 1, 5)
    {
        Description = "How hard the patterns a rally is served from can be.",
    };

    public WholeNumberSetting Lives { get; } = new("lives", "Lives", 3, 1, 9);

    public WholeNumberSetting Tolerance { get; } = new("tolerance", "Tolerance", 150, 50, 500, 50, 100)
    {
        Description = "How much glancing costs a life, in percent of a whole miss.",
    };

    public ChoiceSetting Forgetting { get; } = Choice("forgetting", "Forgotten patterns", "forever",
        ("forever", "Stay forgotten"), ("while", "Come back after a while"));

    public WholeNumberSetting Largest { get; } = new("largest", "Largest number", 1000, 100, 10000, 100, 1000)
    {
        Description = "No pattern goes past it, so nothing in play gets out of hand.",
    };

    private static ChoiceSetting Choice(string key, string name, string initial, params (string, string)[] options)
    {
        var setting = new ChoiceSetting(key, name, options);
        setting.Text = initial;
        return setting;
    }

    public override IEnumerable<PuzzleSetting> Settings() =>
        new PuzzleSetting[] { Computer, Difficulty, Lives, Tolerance, Forgetting, Largest }.Concat(base.Settings());

    protected override string InputName => "Number";

    private Court _court = null!;
    private Streams _streams = null!;
    private Rng _computer = null!;
    private Rng _void = null!;
    private int _lives;
    private int _glanced;
    private int _rallies;
    private int _shots;
    private int _streak;
    private int _lastPlayed;
    private int _lone;

    /// <summary>What a swerve costs, in percent of a whole miss.</summary>
    internal const int SwerveCost = 30;

    /// <summary>How many of its turns the computer lets one pattern
    /// hold the rally before Tricky or Mean swerves.</summary>
    internal const int LoneTurns = 3;

    internal Court CourtForTests => _court;

    public override IReadOnlyList<string> Start(Streams streams)
    {
        _streams = streams;
        _computer = streams.Get("computer");
        _void = streams.Get("void");
        _court = new Court(PatternLibrary.For(Largest.Value),
            Forgetting.Value == "while" ? ForgetMode.ForAWhile : ForgetMode.Forever);
        _lives = Lives.Value;
        _rallies = 0;
        _shots = 0;
        if (!Serve())
            Finished = true;
        return Array.Empty<string>();
    }

    /// <summary>A new rally: a family, then a pattern in it, each
    /// drawn evenly among those the difficulty allows and nothing has
    /// forgotten, and four of its numbers, from its start at the
    /// easiest and from a little way in above that.</summary>
    private bool Serve()
    {
        var rng = _streams.Get("serve", _rallies);
        var open = _court.Library
            .Where(p => p.Cost <= Difficulty.Value && !_court.IsForgotten(p) && p.Terms.Length >= 10)
            .ToList();
        if (open.Count == 0)
            return false;
        var families = open.Select(p => p.Family).Distinct().ToList();
        var family = families[rng.Next(families.Count)];
        var members = open.Where(p => p.Family == family).ToList();
        var pattern = members[rng.Next(members.Count)];
        var offset = Difficulty.Value == 1 ? 0 : rng.Next(Math.Min(8, pattern.Terms.Length - 9));
        _court.Serve(pattern.Terms.Skip(offset).Take(4));
        _rallies++;
        _glanced = 0;
        _streak = 0;
        _lone = 0;
        return true;
    }

    private string Rally => string.Join(", ", _court.Numbers.Select((n, i) =>
        n is null ? "gap" : _court.IsTeetering(i) ? $"{n} teetering" : n.ToString()));

    public override string Status
    {
        get
        {
            var inPlay = _court.InPlay().Count;
            return $"{Rally}. {_lives} {(_lives == 1 ? "life" : "lives")}, {inPlay} {(inPlay == 1 ? "pattern" : "patterns")} in play.";
        }
    }

    public override MoveResult Apply(string move)
    {
        if (Finished)
            return MoveResult.Refused("This game is over.");
        if (!int.TryParse(move.Trim(), out var number) || number < 0)
            return MoveResult.Refused("Whole numbers only.");
        if (number > Largest.Value)
            return MoveResult.Refused($"Nothing goes past {Largest.Value}.");

        var lines = new List<string>();
        // The answer, should this be out, worked out before the shot
        // changes what is in play.
        var expected = Expected();
        var swerve = _court.Swerves().ContainsKey(number);
        var shot = _court.Play(number);
        _lastPlayed = number;

        if (!shot.Predicted && swerve)
        {
            _shots++;
            _streak = 0;
            lines.Add("Swerve.");
            lines.AddRange(shot.Events);
            _glanced += SwerveCost;
            if (_glanced >= Tolerance.Value)
            {
                lines.Add("That costs a life.");
                return LoseLife(lines);
            }
            if (shot.Void)
                FromTheVoid(lines);
            else if (Computer.Value != "off")
                Reply(lines);
            return new MoveResult(true, lines, PuzzleSound.Move, -5);
        }
        if (!shot.Predicted)
        {
            lines.Add(expected is { } e ? $"Out. {e.Number} was next: {e.Name}." : "Out.");
            lines.AddRange(shot.Events);
            return LoseLife(lines);
        }
        _shots++;
        _streak++;
        var sound = PuzzleSound.Move;
        double pitch = Math.Min(_streak, 12);
        if (shot.Cost > 0)
        {
            lines.Add($"Glancing: {shot.Broken} of {shot.InPlay} broken.");
            _glanced += shot.Cost;
            pitch = -3;
        }
        lines.AddRange(shot.Events);
        if (_glanced >= Tolerance.Value)
        {
            lines.Add("That costs a life.");
            return LoseLife(lines);
        }

        if (shot.Void)
            FromTheVoid(lines);
        else if (Computer.Value != "off")
            Reply(lines);
        return new MoveResult(true, lines, sound, pitch);
    }

    /// <summary>The simplest pattern in play and what it has next: the
    /// answer said on a miss.</summary>
    private (int Number, string Name)? Expected()
    {
        var best = _court.InPlay()
            .OrderBy(l => l.Pattern.Cost)
            .ThenBy(l => l.Strikes)
            .FirstOrDefault();
        return best is null ? null : (best.Next(_court.Numbers.Count).First(), best.Pattern.Name);
    }

    private MoveResult LoseLife(List<string> lines)
    {
        _lives--;
        if (_lives == 0)
        {
            Finished = true;
            lines.Add(GameOver());
            return new MoveResult(true, lines, PuzzleSound.Fail, -12);
        }
        if (!Serve())
        {
            Finished = true;
            lines.Add("Every pattern is forgotten. " + GameOver());
            return new MoveResult(true, lines, PuzzleSound.Fail, -12);
        }
        lines.Add($"{_lives} {(_lives == 1 ? "life" : "lives")} left. New rally: {Rally}.");
        return new MoveResult(true, lines, PuzzleSound.Fail, -5);
    }

    private string GameOver() =>
        $"Game over: {_shots} {(_shots == 1 ? "shot" : "shots")} in {_rallies} {(_rallies == 1 ? "rally" : "rallies")}, "
        + $"{_court.ForgottenCount} {(_court.ForgottenCount == 1 ? "pattern" : "patterns")} forgotten.";

    /// <summary>The computer's shot, by its strength. Steady plays what
    /// the simplest pattern in play has next. Tricky plays what the
    /// fewest patterns in play have next, striking the rest. Mean plays
    /// what leaves the most different numbers possible after it. None
    /// of them plays into nothing: a shot that would leave nothing in
    /// play is passed over while another is there.</summary>
    private void Reply(List<string> lines)
    {
        var inPlay = _court.InPlay();
        var predictions = _court.Predictions(inPlay);
        if (predictions.Count == 0)
            return;
        // One pattern holding the rally: Tricky and Mean change hands
        // after a few turns of it, with a swerve of their own.
        _lone = inPlay.Count == 1 ? _lone + 1 : 0;
        if (_lone >= LoneTurns && Computer.Value is "tricky" or "mean")
        {
            var swerves = _court.Swerves().Keys.Where(n => !predictions.ContainsKey(n)).ToList();
            if (swerves.Count > 0)
            {
                _lone = 0;
                Shoot(swerves[_computer.Next(swerves.Count)], lines);
                return;
            }
        }
        var candidates = predictions.Keys.Where(n => _court.AmbiguityAfter(n) > 0).ToList();
        if (candidates.Count == 0)
            candidates = predictions.Keys.ToList();
        int chosen;
        switch (Computer.Value)
        {
            case "tricky":
            {
                var fewest = candidates.Min(n => predictions[n].Count);
                var tied = candidates.Where(n => predictions[n].Count == fewest).ToList();
                chosen = tied[_computer.Next(tied.Count)];
                break;
            }
            case "mean":
            {
                var scored = candidates.Select(n => (n, _court.AmbiguityAfter(n))).ToList();
                var most = scored.Max(s => s.Item2);
                var tied = scored.Where(s => s.Item2 == most).Select(s => s.n).ToList();
                chosen = tied[_computer.Next(tied.Count)];
                break;
            }
            default:
            {
                var simplest = candidates.Min(n => predictions[n].Min(l => l.Pattern.Cost));
                var tied = candidates.Where(n => predictions[n].Min(l => l.Pattern.Cost) == simplest).ToList();
                chosen = tied[_computer.Next(tied.Count)];
                break;
            }
        }
        Shoot(chosen, lines);
    }

    private void Shoot(int number, List<string> lines)
    {
        var shot = _court.Play(number);
        lines.Add($"{number}.");
        lines.AddRange(shot.Events);
        if (shot.Void)
            FromTheVoid(lines);
    }

    /// <summary>Nothing is in play: the computer throws a number from a
    /// pattern, not forgotten, that has the player's last number in it,
    /// and the rally starts again from that number. When none has it,
    /// a new rally is served, at no cost.</summary>
    private void FromTheVoid(List<string> lines)
    {
        var from = _lastPlayed;
        var throws = new List<int>();
        foreach (var pattern in _court.Library)
        {
            if (_court.IsForgotten(pattern))
                continue;
            // The thrown number must have one after it, or the rally
            // would be a void again at once.
            foreach (var place in pattern.PlacesOf(from))
                if (place + 2 < pattern.Terms.Length)
                    throws.Add(pattern.Terms[place + 1]);
        }
        if (throws.Count == 0)
        {
            if (Serve())
                lines.Add($"The void, and nothing in it has {from}. New rally: {Rally}.");
            else
            {
                Finished = true;
                lines.Add("The void, and every pattern is forgotten. " + GameOver());
            }
            return;
        }
        var thrown = throws[_void.Next(throws.Count)];
        _court.Serve(new[] { from });
        var shot = _court.Play(thrown);
        lines.Add($"The void. From your {from}: {thrown}.");
        lines.AddRange(shot.Events);
    }
}
