using System.Globalization;

namespace Lightspeed.PuzzleSet;

/// <summary>
/// Card Chances: probability practice, without an end. A deck of N
/// cards holds K good ones and a hand of n is drawn, so the number of
/// good cards in the hand is hypergeometric: k of them with chance
/// C(K, k) * C(N - K, n - k) / C(N, n), n * K / N on average, with
/// standard deviation sqrt(n * p * (1 - p) * (N - n) / (N - 1)) where
/// p = K / N. A question asks for a chance in percent, or for the
/// average and the deviation as two numbers; the answer is told and
/// the next question follows.
///
/// Question i comes from its own stream, so a seed is the same
/// questions whatever was answered. Everything is plain arithmetic and
/// a square root, which are the same on every machine, so the answer
/// lines replay as they were said.
/// </summary>
public sealed class CardChances : Puzzle
{
    /// <summary>How far out an answer may be and still sound right: in
    /// points of percent, and in cards.</summary>
    private const double PercentTolerance = 5, CountTolerance = 0.25;

    public override string Key => "card-chances";

    public override string Name => "Card Chances";

    public override string Instructions =>
        "A deck holds some good cards, and a hand is drawn from it. Most questions ask for "
        + "the chance of something about the hand: answer in percent. Some ask how many good "
        + "cards the hand will hold, plus or minus what: answer with the average and the "
        + "standard deviation, two numbers with a space between them. The answer is told, and "
        + "the next question follows. There is no end.";

    protected override string InputName => "Answer";

    public ChoiceSetting Questions { get; } = new(
        "questions", "Questions",
        ("mixed", "Mixed"),
        ("chances", "Chances"),
        ("counts", "How many, plus or minus"));

    public WholeNumberSetting LargestDeck { get; } =
        new("deck", "Largest deck", 60, 10, 100, 1, 10);

    public override IEnumerable<PuzzleSetting> Settings() =>
        new PuzzleSetting[] { Questions, LargestDeck }.Concat(base.Settings());

    internal enum Kind
    {
        None,
        Exactly,
        AtLeast,
        Count,
    }

    /// <summary>One question: <paramref name="Good"/> good cards in a
    /// deck of <paramref name="Deck"/>, a hand of <paramref name="Hand"/>,
    /// and for the kinds that name a number of good cards,
    /// <paramref name="Wanted"/>.</summary>
    internal readonly record struct Question(Kind Kind, int Deck, int Good, int Hand, int Wanted)
    {
        public string Text
        {
            get
            {
                var deck = $"{Cards(Good)}, {Deck} cards in the deck. ";
                return deck + Kind switch
                {
                    Kind.None => $"What is the chance of no good cards in a hand of {Hand}?",
                    Kind.Exactly => $"What is the chance of exactly {Cards(Wanted)} in a hand of {Hand}?",
                    Kind.AtLeast => $"What is the chance of at least {Cards(Wanted)} in a hand of {Hand}?",
                    _ => $"How many good cards will you draw in a hand of {Hand}, plus or minus what?",
                };
            }
        }

        /// <summary>The chance, from 0 to 1. Not for a count question.</summary>
        public double Chance => Kind switch
        {
            Kind.None => Exactly(Deck, Good, Hand, 0),
            Kind.Exactly => Exactly(Deck, Good, Hand, Wanted),
            _ => AtLeast(Deck, Good, Hand, Wanted),
        };

        public double Mean => (double)Hand * Good / Deck;

        public double Deviation
        {
            get
            {
                var p = (double)Good / Deck;
                return Math.Sqrt(Hand * p * (1 - p) * (Deck - Hand) / (Deck - 1));
            }
        }

        private static string Cards(int count) => count == 1 ? "1 good card" : $"{count} good cards";
    }

    private Streams _streams = new("");
    private int _round;
    private Question _question;

    public override IReadOnlyList<string> Start(Streams streams)
    {
        _streams = streams;
        _round = 0;
        _question = Draw(_round);
        return Array.Empty<string>();
    }

    public override string Status => _question.Text;

    public override MoveResult Apply(string move)
    {
        var numbers = new List<double>();
        foreach (var word in move.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!double.TryParse(
                    word.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                || !double.IsFinite(number) || number < 0)
            {
                numbers.Clear();
                break;
            }
            numbers.Add(number);
        }

        string answer;
        double off;
        if (_question.Kind == Kind.Count)
        {
            if (numbers.Count != 2)
                return MoveResult.Refused("Two numbers: how many, then plus or minus what.");
            var (mean, deviation) = (_question.Mean, _question.Deviation);
            answer = $"{Number(mean, "0.##")}, plus or minus {Number(deviation, "0.##")}.";
            off = Math.Max(Math.Abs(numbers[0] - mean), Math.Abs(numbers[1] - deviation)) / CountTolerance;
        }
        else
        {
            if (numbers.Count != 1 || numbers[0] > 100)
                return MoveResult.Refused("A percentage, from 0 to 100.");
            var percent = _question.Chance * 100;
            answer = $"{Number(percent, "0.#")} percent.";
            off = Math.Abs(numbers[0] - percent) / PercentTolerance;
        }

        _question = Draw(++_round);
        // Within the tolerance is the success tone, higher the closer,
        // up to seven semitones for dead on; outside it the fail tone,
        // lower the further, down to five at five tolerances out.
        return off <= 1
            ? MoveResult.Played(PuzzleSound.Success, 7 * (1 - off), answer, _question.Text)
            : MoveResult.Played(PuzzleSound.Fail, -5 * Math.Min(1, (off - 1) / 4), answer, _question.Text);
    }

    private static string Number(double value, string format) =>
        value.ToString(format, CultureInfo.InvariantCulture);

    /// <summary>Question <paramref name="round"/>, from its own stream.
    /// A chance under 1 in 100 or over 99 is drawn again: there is
    /// nothing to estimate in "almost never".</summary>
    private Question Draw(int round)
    {
        var rng = _streams.Get("question", round);
        while (true)
        {
            var kind = Questions.Value switch
            {
                "chances" => (Kind)rng.Next(3),
                "counts" => Kind.Count,
                _ => (Kind)rng.Next(4),
            };
            var deck = rng.Next(10, LargestDeck.Value);
            var good = rng.Next(1, deck / 3);
            var hand = rng.Next(2, Math.Min(deck / 2, 20));
            var wanted = rng.Next(1, Math.Min(good, hand));
            var question = new Question(kind, deck, good, hand, wanted);
            if (kind == Kind.Count || question.Chance is >= 0.01 and <= 0.99)
                return question;
        }
    }

    /// <summary>The chance of exactly <paramref name="wanted"/> good
    /// cards in the hand.</summary>
    internal static double Exactly(int deck, int good, int hand, int wanted) =>
        Choose(good, wanted) * Choose(deck - good, hand - wanted) / Choose(deck, hand);

    internal static double AtLeast(int deck, int good, int hand, int wanted)
    {
        double chance = 0;
        for (var k = wanted; k <= Math.Min(good, hand); k++)
            chance += Exactly(deck, good, hand, k);
        return chance;
    }

    /// <summary>n choose k, 0 when there is no such choice. A double is
    /// exact here well past what a deck of 100 needs it to be.</summary>
    private static double Choose(int n, int k)
    {
        if (k < 0 || k > n)
            return 0;
        k = Math.Min(k, n - k);
        double result = 1;
        for (var i = 0; i < k; i++)
            result = result * (n - i) / (i + 1);
        return result;
    }
}
