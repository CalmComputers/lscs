namespace Lightspeed.PuzzleSet;

/// <summary>
/// Kelly's Coin: a coin that favours heads, a bet on heads every round,
/// and the question of how much. For an even-money bet on a coin that
/// lands heads with probability p, staking the fraction f of one's
/// points each round grows them at p ln(1 + f) + (1 - p) ln(1 - f) per
/// round, which is greatest at f = 2p - 1 - the Kelly bet - and back to
/// nothing at about twice that. The result says what that bet would
/// have made on the same flips, which the seed fixes whatever the
/// player stakes; points alone reward the reckless and lucky.
/// </summary>
public sealed class KellysCoin : Puzzle
{
    /// <summary>The hidden coin's range, in heads per 100. Above one
    /// half throughout: betting is on heads only, and under a coin
    /// that favoured tails the right play would be the minimum bet for
    /// ever.</summary>
    internal const int LowestPercent = 55, HighestPercent = 80;

    private const int FixedPercent = 60;

    public override string Key => "kellys-coin";

    public override string Name => "Kelly's Coin";

    public override string Instructions =>
        "A coin that favours heads is flipped once a round. Before each flip, bet some of "
        + "your points that it lands heads: heads wins the bet, tails loses it. "
        + "Type a number, or all. Finish with as many points as you can; at no points the game is over.";

    protected override string InputName => "Bet";

    public ChoiceSetting Coin { get; } = new(
        "coin", "Coin",
        ("fixed", "Heads 60 times in 100"),
        ("drawn", "Told, different each game"),
        ("hidden", "Hidden"));

    public WholeNumberSetting Rounds { get; } = new("rounds", "Rounds", 20, 5, 100, 1, 5);

    public WholeNumberSetting StartingPoints { get; } =
        new("points", "Starting points", 100, 10, 1000, 10, 100);

    public override IEnumerable<PuzzleSetting> Settings() =>
        new PuzzleSetting[] { Coin, Rounds, StartingPoints }.Concat(base.Settings());

    private int _percent;
    private bool[] _flips = Array.Empty<bool>();
    private int _round;

    public int Points { get; private set; }

    private bool Hidden => Coin.Value == "hidden";

    public override IReadOnlyList<string> Start(Streams streams)
    {
        _percent = Coin.Value == "fixed"
            ? FixedPercent
            : streams.Get("coin").Next(LowestPercent, HighestPercent);
        // Every flip is drawn now, so that no bet can touch one.
        var flips = streams.Get("flips");
        _flips = new bool[Rounds.Value];
        for (var i = 0; i < _flips.Length; i++)
            _flips[i] = flips.NextDouble() * 100 < _percent;
        Points = StartingPoints.Value;
        _round = 0;
        return new[]
        {
            Hidden
                ? $"This coin lands heads somewhere between {LowestPercent} and {HighestPercent} times in 100."
                : $"This coin lands heads {_percent} times in 100.",
        };
    }

    public override string Status => $"{Points} points, round {_round + 1} of {_flips.Length}.";

    public override MoveResult Apply(string move)
    {
        if (Finished)
            return MoveResult.Refused("This game is over.");
        var text = move.Trim();
        int bet;
        if (text.Equals("all", StringComparison.OrdinalIgnoreCase))
            bet = Points;
        else if (!int.TryParse(text, out bet) || bet < 1 || bet > Points)
            return MoveResult.Refused(Points == 1 ? "Bet 1." : $"Bet from 1 to {Points}.");

        var before = Points;
        var heads = _flips[_round++];
        Points += heads ? bet : -bet;
        var share = (double)bet / before;
        // A win rises with its size against what was held, up to seven
        // semitones for everything staked; a loss falls the same way,
        // up to five. So the same share of one's points sounds the
        // same at 50 points as at 5000.
        var sound = heads ? PuzzleSound.Success : PuzzleSound.Fail;
        var semitones = heads ? 7 * Math.Log2(1 + share) : -5 * share;
        var flip = $"{(heads ? "Heads" : "Tails")}. {Points}.";

        if (Points > 0 && _round < _flips.Length)
            return MoveResult.Played(sound, semitones, flip);

        Finished = true;
        var lines = new List<string> { flip };
        if (Points == 0)
            lines.Add(_round == 1 ? "Bust in the first round." : $"Bust in round {_round}.");
        else
        {
            lines.Add($"Finished on {Points}.");
            // The end of a game that made points is the win: the
            // success tone an octave up.
            if (Points > StartingPoints.Value)
                (sound, semitones) = (PuzzleSound.Success, 12);
        }
        lines.Add(Hidden
            ? $"Kelly betting on the flips as they came would have finished on {Par()}."
            : $"Betting {2 * _percent - 100} in 100 of your points every round, the Kelly bet, would have finished on {Par()}.");
        if (Hidden)
            lines.Add($"The coin lands heads {_percent} times in 100.");
        return MoveResult.Played(sound, semitones, lines.ToArray());
    }

    /// <summary>What Kelly betting makes of this game's flips, under
    /// the game's own rules: whole points, a bet of at least 1. With
    /// the coin hidden, the bet each round is Kelly at the mean of what
    /// the flips so far say about it, which is exactly the best play
    /// and not an approximation: the flips are seen whatever is staked,
    /// so a bet buys no knowledge, and expected log growth is linear in
    /// p, so only the mean of the belief matters.</summary>
    internal int Par()
    {
        var points = StartingPoints.Value;
        var heads = 0;
        for (var seen = 0; seen < _flips.Length && points > 0; seen++)
        {
            var p = Hidden ? PosteriorMean(heads, seen) : _percent / 100.0;
            var bet = Math.Clamp((int)Math.Floor((2 * p - 1) * points), 1, points);
            points += _flips[seen] ? bet : -bet;
            if (_flips[seen])
                heads++;
        }
        return points;
    }

    /// <summary>The mean of p after <paramref name="heads"/> heads in
    /// <paramref name="seen"/> flips, from a prior that is uniform over
    /// the whole percents the hidden coin is drawn from. An exact sum:
    /// the prior is discrete because the draw is.</summary>
    internal static double PosteriorMean(int heads, int seen)
    {
        double weighted = 0, total = 0;
        for (var percent = LowestPercent; percent <= HighestPercent; percent++)
        {
            var p = percent / 100.0;
            var likelihood = Math.Pow(p, heads) * Math.Pow(1 - p, seen - heads);
            weighted += p * likelihood;
            total += likelihood;
        }
        return weighted / total;
    }
}
