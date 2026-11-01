using Srui;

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
    /// <summary>Back at the next rally: the court never holds what an
    /// earlier rally forgot.</summary>
    ForTheRally,
    ForAWhile,
    Forever,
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
    bool Predicted, int Broken, int InPlay, int Cost, IReadOnlyList<string> Events, bool Void, bool Jump = false);

/// <summary>
/// The rally and the universe it implies. The court holds the last
/// <see cref="Width"/> places played; a pattern is in play when it is
/// not forgotten, it has a number to come next, and it lines up with a
/// stretch at the end of the court somewhere along its sequence with
/// at most one disagreement (a strike; none while the stretch holds
/// fewer than four numbers, when one strike would let almost anything
/// in). The stretch is the whole court, or at least
/// <see cref="Stretch"/> numbers of it: that is how a rally changes
/// hands, since a pattern that had to agree with the whole court could
/// never get in past the one holding it. A newest number nothing in
/// play explains - a swerve, a jump - lets in, besides, every pattern
/// that has it with a number after (<see cref="Live.Joined"/>): the
/// ball is loose, and the next shot says which of them takes it. After
/// a jump the next shot must be one of theirs: what it jumped from is
/// out of play, and nothing swerves or jumps again, so a jump is a
/// commitment to a new pattern rather than a free way past a hard
/// number. What a jump left is forgotten by the shot that follows it.
/// Which patterns are in play is never stored, only worked out: the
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

    /// <summary>How many numbers at the end of the court a pattern must
    /// agree with to come into play on them alone. Two would let in
    /// whatever shares a step with the rally, which is most of the
    /// library at small numbers.</summary>
    internal const int Stretch = 3;

    private readonly IReadOnlyList<Pattern> _library;
    private readonly ForgetMode _forgetting;
    // A gap is null.
    private readonly List<int?> _numbers = new();
    private readonly List<int> _ages = new();
    private readonly Dictionary<Pattern, int> _forgotten = new();
    // What the newest number jumped from, while the next shot must
    // follow it.
    private HashSet<Pattern>? _jumpedFrom;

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

    /// <summary>The newest number was a jump, and the next shot must
    /// follow it.</summary>
    public bool MustFollow => _jumpedFrom is not null;

    public int ForgottenCount => _forgotten.Count;

    /// <summary>Every forgetting this game, counting a pattern again
    /// each time it comes back and is forgotten.</summary>
    public int ForgottenTotal { get; private set; }

    /// <summary>What is forgotten, the latest first.</summary>
    public IEnumerable<Pattern> Forgotten =>
        _forgotten.OrderByDescending(f => f.Value).Select(f => f.Key);

    public IReadOnlyList<Pattern> Library => _library;

    public bool IsForgotten(Pattern pattern) => _forgotten.ContainsKey(pattern);

    /// <summary>A new rally: what was forgotten for the rally is back.</summary>
    public void NewRally()
    {
        if (_forgetting == ForgetMode.ForTheRally)
            _forgotten.Clear();
    }

    /// <summary>Start a rally on these numbers, all standing.</summary>
    public void Serve(IEnumerable<int> numbers)
    {
        _jumpedFrom = null;
        _numbers.Clear();
        _ages.Clear();
        foreach (var number in numbers)
        {
            _numbers.Add(number);
            _ages.Add(0);
        }
    }

    // -- Fitting --

    /// <summary>A pattern in play: how many strikes it has on its
    /// stretch; how many places the stretch is, counted back from the
    /// newest (the whole court, or its end), and how many numbers stand
    /// in it; and the places along its sequence where the court's first
    /// place would be - before the sequence starts, for a stretch short
    /// of the court - with the stretch lined up that well. A joined
    /// pattern is one let in by an unexplained newest number alone.</summary>
    internal sealed record Live(
        Pattern Pattern, int Strikes, int Span, int Standing, IReadOnlyList<int> Offsets, bool Joined = false)
    {
        /// <summary>What it has coming after a court of
        /// <paramref name="places"/> places, one per place it lines up.</summary>
        public IEnumerable<int> Next(int places) => Offsets.Select(o => Pattern.Terms[o + places]).Distinct();

        /// <summary>Whether it has this number at this place of a court
        /// of <paramref name="places"/> places, inside its stretch.</summary>
        public bool Explains(int index, int number, int places) =>
            index >= places - Span
            && Offsets.Any(o => o + index >= 0 && Pattern.Terms[o + index] == number);
    }

    private static int Allowed(int standing) => standing >= 4 ? 1 : 0;

    /// <summary>The last standing place of a court and the one before
    /// it, -1 where there is none. A stretch with at most one
    /// disagreement agrees with one of the two, so lining up starts
    /// from their places along a sequence.</summary>
    private static (int Last, int Before) Anchors(IReadOnlyList<int?> court, int from = 0)
    {
        var (last, before) = (-1, -1);
        for (var i = court.Count - 1; i >= from && before < 0; i--)
            if (court[i] is not null)
            {
                if (last < 0)
                    last = i;
                else
                    before = i;
            }
        return (last, before);
    }

    /// <summary>Line a pattern up with the end of a court: the longest
    /// stretch it agrees with, then the fewest strikes on it, and every
    /// place along the sequence that does that well. A stretch is the
    /// whole court, or at least <see cref="Stretch"/> standing numbers;
    /// gaps agree with anything. Null when nothing fits, or nothing
    /// that fits has a number after it.</summary>
    internal static Live? Fit(Pattern pattern, IReadOnlyList<int?> court)
    {
        var count = court.Count;
        var (last, before) = Anchors(court);
        if (last < 0)
            return null;
        var (span, strikes, standingAt) = (0, 2, 0);
        var offsets = new List<int>();
        var tried = new HashSet<int>();
        void Try(int offset)
        {
            if (offset + count >= pattern.Terms.Length || !tried.Add(offset))
                return;
            var (misses, standing) = (0, 0);
            var (length, struck, stood) = (0, 0, 0);
            for (var i = count - 1; i >= 0 && offset + i >= 0; i--)
            {
                var agrees = true;
                if (court[i] is { } number)
                {
                    standing++;
                    agrees = pattern.Terms[offset + i] == number;
                    if (!agrees && ++misses >= 2)
                        break;
                }
                // A stretch short of the court never starts on a
                // disagreement: that number is the last pattern's, and
                // reaching back to it would only spend a strike.
                if (misses <= Allowed(standing) && (i == 0 || (agrees && standing >= Stretch)))
                    (length, struck, stood) = (count - i, misses, standing);
            }
            if (length == 0 || length < span || (length == span && struck > strikes))
                return;
            if (length > span || struck < strikes)
            {
                (span, strikes, standingAt) = (length, struck, stood);
                offsets.Clear();
            }
            offsets.Add(offset);
        }
        foreach (var place in pattern.PlacesOf(court[last]!.Value))
            Try(place - last);
        if (before >= 0)
            foreach (var place in pattern.PlacesOf(court[before]!.Value))
                Try(place - before);
        if (span == 0)
            return null;
        offsets.Sort();
        return new Live(pattern, strikes, span, standingAt, offsets);
    }

    /// <summary>The fewest disagreements a pattern has anywhere along
    /// its sequence with the last <paramref name="span"/> places of a
    /// court, 2 standing for two or more, whether or not it goes on
    /// past them: what decides that a pattern in play has broken
    /// twice.</summary>
    internal static int Misses(Pattern pattern, IReadOnlyList<int?> court, int span)
    {
        var count = court.Count;
        var from = count - span;
        var (last, before) = Anchors(court, from);
        if (before < 0)
            return 0;
        var fewest = 2;
        foreach (var anchor in new[] { last, before })
            foreach (var place in pattern.PlacesOf(court[anchor]!.Value))
            {
                var offset = place - anchor;
                if (offset + from < 0 || offset + count > pattern.Terms.Length)
                    continue;
                var misses = 0;
                for (var i = from; i < count && misses < 2; i++)
                    if (court[i] is { } number && pattern.Terms[offset + i] != number)
                        misses++;
                fewest = Math.Min(fewest, misses);
            }
        return fewest;
    }

    /// <summary>Every pattern in play against the court as it stands:
    /// those that fit, in library order, then those an unexplained
    /// newest number let in.</summary>
    public List<Live> InPlay() => InPlay(_numbers, _jumpedFrom);

    /// <summary>The same against any court. With
    /// <paramref name="jumpedFrom"/>, the newest number is a jump: what
    /// it jumped from is out, and so is anything that does not have the
    /// jump where it was played.</summary>
    private List<Live> InPlay(IReadOnlyList<int?> court, HashSet<Pattern>? jumpedFrom = null)
    {
        var live = new List<Live>();
        var fitted = new HashSet<Pattern>();
        var newest = court.Count - 1;
        int? latest = newest < 0 ? null : court[newest];
        foreach (var pattern in _library)
        {
            if (_forgotten.ContainsKey(pattern) || Fit(pattern, court) is not { } fit)
                continue;
            if (jumpedFrom is not null
                && (jumpedFrom.Contains(pattern) || latest is not { } jump || !fit.Explains(newest, jump, court.Count)))
                continue;
            live.Add(fit);
            fitted.Add(pattern);
        }
        // The ball is loose: a newest number nothing explains lets in
        // what has it and a number after - those that also agree with
        // the most numbers before it, so the shot after a pivot narrows
        // to what it began.
        if (latest is not { } number || live.Any(l => l.Explains(newest, number, court.Count)))
            return live;
        var joined = new List<(Live Live, int Run)>();
        foreach (var pattern in _library)
        {
            if (_forgotten.ContainsKey(pattern) || fitted.Contains(pattern)
                || jumpedFrom?.Contains(pattern) == true)
                continue;
            var (run, span, offsets) = (0, 0, new List<int>());
            foreach (var place in pattern.PlacesOf(number))
            {
                if (place + 1 >= pattern.Terms.Length)
                    continue;
                var offset = place - newest;
                var (agreed, reach) = (0, 0);
                for (var i = newest; i >= 0 && offset + i >= 0; i--)
                {
                    if (court[i] is { } here)
                    {
                        if (pattern.Terms[offset + i] != here)
                            break;
                        agreed++;
                    }
                    reach = court.Count - i;
                }
                if (agreed < run)
                    continue;
                if (agreed > run)
                {
                    (run, span) = (agreed, reach);
                    offsets.Clear();
                }
                offsets.Add(offset);
            }
            if (offsets.Count > 0)
                joined.Add((new Live(pattern, 0, span, run, offsets, Joined: true), run));
        }
        if (joined.Count > 0)
        {
            var longest = joined.Max(j => j.Run);
            live.AddRange(joined.Where(j => j.Run == longest).Select(j => j.Live));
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
        var jumpFrom = JumpSources(number, InPlay());
        // What the last shot jumped from, as it stood before the jump
        // put it out of play: following the jump forgets it.
        var left = _jumpedFrom is { } followed
            ? InPlay(_numbers).Where(live => followed.Contains(live.Pattern)).ToList()
            : new List<Live>();
        var before = InPlay();
        var places = _numbers.Count;
        var predicted = before.Count(live => live.Next(places).Contains(number));
        // What the cost is measured against: the patterns on the whole
        // court with nothing against them, else those on the whole
        // court, else everything. One on a shorter stretch backs a shot
        // but sets no standard, so taking a fork off a lone holder is
        // free and staying with it against two newcomers is too.
        var whole = before.Where(live => live.Span == places && !live.Joined).ToList();
        var basis = whole.Where(live => live.Strikes == 0).ToList();
        if (basis.Count == 0)
            basis = whole;
        if (basis.Count == 0)
            basis = before;
        var support = new Dictionary<int, int>();
        foreach (var live in basis)
            foreach (var next in live.Next(places))
                support[next] = support.GetValueOrDefault(next) + 1;
        var basisPredicted = support.GetValueOrDefault(number);
        var backing = basisPredicted + before.Except(basis).Count(live => live.Next(places).Contains(number));
        var best = support.Count == 0 ? 0 : support.Values.Max();
        // A loose ball sets no standard: what joined is a guess at what
        // the pivot began, and the pivot was paid for.
        var cost = best == 0 || basis.All(live => live.Joined)
            ? 0
            : 100 * Math.Max(0, best - backing) / best;

        _numbers.Add(number);
        _ages.Add(0);
        if (_numbers.Count > Width)
        {
            _numbers.RemoveAt(0);
            _ages.RemoveAt(0);
        }
        Shots++;
        Forget(before.Concat(left)
            .Where(live => !live.Joined && live.Standing - live.Strikes >= Established).ToList(), events);
        Bring(events);
        _jumpedFrom = jumpFrom;

        // Teetering: a number nothing in play agrees with ages; one
        // something agrees with again is rescued. Past its time it is
        // a gap.
        var standing = InPlay();
        var blipped = new List<int>();
        for (var i = 0; i < _numbers.Count; i++)
        {
            if (_numbers[i] is not { } here)
                continue;
            _ages[i] = standing.Any(live => live.Explains(i, here, _numbers.Count)) ? 0 : _ages[i] + 1;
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
            predicted > 0, basis.Count - basisPredicted, basis.Count, cost, events, InPlay().Count == 0,
            jumpFrom is not null);
    }

    /// <summary>Hyperstition: what was in play, established, and now
    /// has two strikes on its stretch and the new place is forgotten. A sentence each, since the names
    /// have commas and "and"s of their own; past two, the rest are
    /// counted.</summary>
    private void Forget(List<Live> wereInPlay, List<string> events)
    {
        var gone = new List<string>();
        foreach (var live in wereInPlay)
        {
            var span = Math.Min(live.Span + 1, _numbers.Count);
            if (_forgotten.ContainsKey(live.Pattern) || Misses(live.Pattern, _numbers, span) < 2)
                continue;
            _forgotten[live.Pattern] = Shots;
            ForgottenTotal++;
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
        if (MustFollow || _numbers.Count == 0 || _numbers[^1] is not { } last)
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

    /// <summary>Whether a number is a jump: nothing in play has it
    /// next, a pattern in play on its own fit has it further on, and
    /// some other pattern not forgotten has it with a number after, so
    /// that the shot after can start something new. Never while a jump
    /// is still to be followed.</summary>
    public bool IsJump(int number) => JumpSources(number, InPlay()) is not null;

    /// <summary>What a jump to this number would jump from, or null
    /// when it is not one.</summary>
    internal HashSet<Pattern>? JumpSources(int number, List<Live> inPlay)
    {
        var places = _numbers.Count;
        if (MustFollow || inPlay.Any(live => live.Next(places).Contains(number)))
            return null;
        var from = inPlay
            .Where(live => !live.Joined && live.Offsets.Any(o =>
                live.Pattern.PlacesOf(number).Any(place => place > o + places)))
            .Select(live => live.Pattern)
            .ToHashSet();
        var lands = from.Count > 0 && _library.Any(pattern =>
            !_forgotten.ContainsKey(pattern) && !from.Contains(pattern)
            && pattern.PlacesOf(number).Any(place => place + 1 < pattern.Terms.Length));
        return lands ? from : null;
    }

    /// <summary>The jumps from the court as it stands, each with how
    /// many different numbers would follow it: the computer's measure
    /// of how hard a jump is to answer. Only a number of a pattern in
    /// play can be one, so only those are tried.</summary>
    public SortedDictionary<int, int> Jumps()
    {
        var jumps = new SortedDictionary<int, int>();
        var inPlay = InPlay();
        foreach (var number in inPlay.Where(live => !live.Joined).SelectMany(live => live.Pattern.Terms).Distinct())
        {
            if (jumps.ContainsKey(number) || JumpSources(number, inPlay) is not { } from)
                continue;
            var court = _numbers.Append(number).TakeLast(Width).ToList();
            jumps[number] = InPlay(court, from).SelectMany(live => live.Next(court.Count)).Distinct().Count();
        }
        return jumps;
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

    /// <summary>2: established patterns, swerves, and a court of 8.
    /// 3: patterns come in on the end of the court, jumps, and
    /// forgetting for the rally. 4: a jump must be followed, and the
    /// computer jumps.</summary>
    public override int Version => 4;

    public override string Instructions =>
        "Four numbers of a pattern are served, then you and the computer take turns adding the next. "
        + "Your number is in if any pattern still in play has it coming, and the computer may change "
        + "patterns on you. A pattern that has two numbers against it is forgotten, and numbers no "
        + "pattern explains teeter for a few shots, then blip out, which can bring others down. Break "
        + "every pattern in play and you lose a life; break some and it is a glancing miss, and enough "
        + "of those cost a life too. A number nothing in play has coming, but that some pattern has "
        + "right after the last number, is a swerve: it is in, at a cost. So is a jump, a number further "
        + "on in a pattern in play, when some other pattern has it too. After either, anything that "
        + "follows it in a pattern is in, and that is how a rally changes patterns. A jump must be "
        + "followed: the next shot has to carry on a pattern that has the jump, not the one it left, "
        + "or it is out, and the computer jumps too. A pattern also "
        + "comes into play when the last three numbers fit it. Forgotten patterns are listed after "
        + "the box. Enter on an empty line reads the rally.";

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

    /// <summary>Keyed afresh in version 3, so a remembered "stay
    /// forgotten" from before, then the default, gives way to the new
    /// one.</summary>
    public ChoiceSetting Forgetting { get; } = Choice("forgotten", "Forgotten patterns", "rally",
        ("rally", "Come back at the next rally"), ("while", "Come back after a while"), ("forever", "Stay forgotten"));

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

    private readonly Dictionary<Pattern, ListItem> _forgottenItems = new();

    /// <summary>The box, then the forgotten patterns, the latest first,
    /// so what the rally can no longer be is read rather than
    /// remembered. Bound to the court, so it holds nothing a replay
    /// would not rebuild; an item per pattern, kept, so the cursor stays
    /// on its pattern as others are forgotten.</summary>
    public override IReadOnlyList<Widget> BuildInput(
        IWidgetContainer parent, Action<string> submit, Action<PuzzleSound, double> play)
    {
        var widgets = base.BuildInput(parent, submit, play);
        var list = new ListBox(parent, "Forgotten", Array.Empty<string>());
        list.BindItems(() => _court.Forgotten.Select(ItemFor).ToList());
        return widgets.Append(list).ToList();
    }

    private ListItem ItemFor(Pattern pattern)
    {
        if (!_forgottenItems.TryGetValue(pattern, out var item))
            _forgottenItems[pattern] = item = new ListItem(pattern.Name);
        return item;
    }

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

    /// <summary>What a jump costs: less than a swerve, since it stays
    /// inside a pattern in play.</summary>
    internal const int JumpCost = 20;

    /// <summary>How many of its turns the computer lets one pattern
    /// hold the rally before Tricky or Mean swerves.</summary>
    internal const int LoneTurns = 3;

    /// <summary>The same for Steady, which is in less of a hurry.</summary>
    internal const int SteadyLoneTurns = 5;

    internal Court CourtForTests => _court;

    public override IReadOnlyList<string> Start(Streams streams)
    {
        _streams = streams;
        _computer = streams.Get("computer");
        _void = streams.Get("void");
        _court = new Court(PatternLibrary.For(Largest.Value),
            Forgetting.Value switch
            {
                "while" => ForgetMode.ForAWhile,
                "forever" => ForgetMode.Forever,
                _ => ForgetMode.ForTheRally,
            });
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
        _court.NewRally();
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
            return $"{Rally}. {_lives} {(_lives == 1 ? "life" : "lives")}, {inPlay} {(inPlay == 1 ? "pattern" : "patterns")} in play."
                + (_court.MustFollow ? " Follow the jump." : "");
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
        var following = _court.MustFollow;
        var jump = _court.IsJump(number);
        var swerve = !jump && _court.Swerves().ContainsKey(number);
        var shot = _court.Play(number);
        _lastPlayed = number;

        if (!shot.Predicted && (jump || swerve))
        {
            _shots++;
            _streak = 0;
            lines.Add(jump ? "Jump." : "Swerve.");
            lines.AddRange(shot.Events);
            _glanced += jump ? JumpCost : SwerveCost;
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
            var why = following ? "Out: that does not follow the jump." : "Out.";
            lines.Add(expected is { } e ? $"{why} {e.Number} was next: {e.Name}." : why);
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
        + $"{_court.ForgottenTotal} {(_court.ForgottenTotal == 1 ? "pattern" : "patterns")} forgotten.";

    /// <summary>The computer's shot, by its strength. Steady plays what
    /// the simplest pattern in play has next. Tricky plays what the
    /// fewest patterns in play have next, striking the rest. Mean plays
    /// what leaves the most different numbers possible after it. None
    /// of them plays into nothing: a shot that would leave nothing in
    /// play is passed over while another is there.
    ///
    /// When one pattern has held the rally alone for a while, each
    /// jumps: Steady after <see cref="SteadyLoneTurns"/> of its turns,
    /// to the jump with the most ways to follow it; Tricky after
    /// <see cref="LoneTurns"/>, to any; Mean after as many, to the one
    /// with the fewest. With no jump there, Tricky and Mean swerve
    /// instead, and Steady carries on.</summary>
    private void Reply(List<string> lines)
    {
        var inPlay = _court.InPlay();
        var predictions = _court.Predictions(inPlay);
        if (predictions.Count == 0)
            return;
        // One pattern holding the rally: the computer changes hands
        // after a few turns of it.
        _lone = inPlay.Count == 1 ? _lone + 1 : 0;
        if (_lone >= (Computer.Value == "steady" ? SteadyLoneTurns : LoneTurns) && Pivot(predictions) is { } pivot)
        {
            _lone = 0;
            Shoot(pivot, lines);
            return;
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

    private int? Pivot(SortedDictionary<int, List<Court.Live>> predictions)
    {
        var jumps = _court.Jumps();
        if (jumps.Count > 0)
        {
            var pick = Computer.Value switch
            {
                "steady" => jumps.Where(j => j.Value == jumps.Values.Max()),
                "mean" => jumps.Where(j => j.Value == jumps.Values.Min()),
                _ => jumps,
            };
            var tied = pick.Select(j => j.Key).ToList();
            return tied[_computer.Next(tied.Count)];
        }
        if (Computer.Value == "steady")
            return null;
        var swerves = _court.Swerves().Keys.Where(n => !predictions.ContainsKey(n)).ToList();
        return swerves.Count > 0 ? swerves[_computer.Next(swerves.Count)] : null;
    }

    private void Shoot(int number, List<string> lines)
    {
        var shot = _court.Play(number);
        lines.Add(shot.Jump ? $"Jump: {number}." : $"{number}.");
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
