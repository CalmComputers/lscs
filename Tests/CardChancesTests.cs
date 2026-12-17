using Lightspeed.PuzzleSet;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>Card Chances as an object: the arithmetic against known
/// hands, and the endless round of question, answer, next question.</summary>
public sealed class CardChancesTests
{
    private static CardChances Game(string questions, string seed = "banana")
    {
        var game = new CardChances();
        game.Questions.Text = questions;
        Assert.Empty(game.Start(new Streams(seed)));
        return game;
    }

    [Fact]
    public void TheChancesAreTheHypergeometricOnes()
    {
        // Four aces, a poker hand: 65.88% none, 29.95% exactly one.
        Assert.Equal(0.658842, CardChances.Exactly(52, 4, 5, 0), 6);
        Assert.Equal(0.299474, CardChances.Exactly(52, 4, 5, 1), 6);
        Assert.Equal(1 - 0.658842, CardChances.AtLeast(52, 4, 5, 1), 6);
        Assert.Equal(1, CardChances.AtLeast(52, 4, 5, 0), 12);
        // More wanted than the hand holds, or than there are.
        Assert.Equal(0, CardChances.Exactly(52, 4, 3, 4));
        Assert.Equal(0, CardChances.Exactly(10, 2, 5, 3));
    }

    [Fact]
    public void HowManyIsTheMeanAndTheDeviation()
    {
        var question = new CardChances.Question(CardChances.Kind.Count, 40, 5, 15, 0);
        Assert.Equal(
            "5 good cards, 40 cards in the deck. "
            + "How many good cards will you draw in a hand of 15, plus or minus what?",
            question.Text);
        Assert.Equal(1.875, question.Mean, 12);
        // sqrt(15 * 1/8 * 7/8 * 25/39)
        Assert.Equal(1.025516, question.Deviation, 6);
    }

    [Fact]
    public void AChanceIsAnsweredInPercentAndTheNextQuestionFollows()
    {
        var game = Game("chances");
        var first = game.Status;
        Assert.Matches(@"^\d+ good cards?, \d+ cards in the deck\. What is the chance of .+ in a hand of \d+\?$", first);

        Assert.False(game.Apply("150").Accepted);
        Assert.False(game.Apply("10 20").Accepted);
        Assert.False(game.Apply("lots").Accepted);
        Assert.Equal(first, game.Status);

        var result = game.Apply("50%");
        Assert.True(result.Accepted);
        Assert.Equal(2, result.Lines.Count);
        Assert.Matches(@"^\d+(\.\d)? percent\.$", result.Lines[0]);
        Assert.Equal(game.Status, result.Lines[1]);
        Assert.NotEqual(first, game.Status);
        Assert.False(game.Finished);
    }

    [Fact]
    public void HowManyIsAnsweredWithTwoNumbers()
    {
        var game = Game("counts");
        Assert.EndsWith("plus or minus what?", game.Status);
        Assert.False(game.Apply("2").Accepted);
        var result = game.Apply("2 1");
        Assert.True(result.Accepted);
        Assert.Matches(@"^\d+(\.\d\d?)?, plus or minus \d+(\.\d\d?)?\.$", result.Lines[0]);
        Assert.Equal(game.Status, result.Lines[1]);
    }

    [Fact]
    public void TheQuestionsComeFromTheSeedAndNotFromTheAnswers()
    {
        static List<string> Asked(string seed, string answer)
        {
            var game = Game("chances", seed);
            var asked = new List<string>();
            for (var i = 0; i < 30; i++)
            {
                asked.Add(game.Status);
                Assert.True(game.Apply(answer).Accepted);
            }
            return asked;
        }

        Assert.Equal(Asked("banana", "0"), Asked("banana", "99.5"));
        Assert.NotEqual(Asked("banana", "0"), Asked("cherry", "0"));
    }

    [Fact]
    public void ACloseAnswerSoundsRightAndAFarOneWrong()
    {
        // The first question's answer, as told.
        var told = Game("chances").Apply("0").Lines[0].Split(' ')[0];
        var percent = double.Parse(told, System.Globalization.CultureInfo.InvariantCulture);

        // The same question on the same seed, answered with that.
        var close = Game("chances").Apply(told);
        Assert.Equal(PuzzleSound.Success, close.Sound);
        Assert.InRange(close.Semitones, 6.8, 7);

        // Whatever the chance is, 0 or 100 is at least 50 points out.
        var far = Game("chances").Apply(percent < 50 ? "100" : "0");
        Assert.Equal(PuzzleSound.Fail, far.Sound);
        Assert.Equal(-5, far.Semitones);
    }
}
