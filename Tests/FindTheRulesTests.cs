using Lightspeed.PuzzleSet;
using Xunit;
using Xunit.Abstractions;

namespace Lightspeed.Tests;

/// <summary>Find The Rules as an object: the schedules, the pool and
/// what the budget gives away, the draw, and the game.</summary>
public sealed class FindTheRulesTests
{
    private readonly ITestOutputHelper _output;

    public FindTheRulesTests(ITestOutputHelper output) => _output = output;

    private static FindTheRules Game(string seed, int lives = 3, int extraLifeEvery = 10)
    {
        var game = new FindTheRules();
        game.LivesSetting.Text = lives.ToString();
        game.ExtraLifeEvery.Text = extraLifeEvery.ToString();
        game.Start(new Streams(seed));
        return game;
    }

    /// <summary>Numbers the round has not shown that fit its rule, or
    /// that do not.</summary>
    private static IEnumerable<string> Guesses(FindTheRules game, bool fitting)
    {
        var round = game.Current;
        return Enumerable.Range(1, round.High)
            .Where(n => !round.Examples.Contains(n) && round.Rule.Fits(n) == fitting)
            .Select(n => n.ToString());
    }

    private static MoveResult ClearRound(FindTheRules game)
    {
        MoveResult last = null!;
        foreach (var guess in Guesses(game, fitting: true).Take(game.Current.Find).ToList())
            last = game.Apply(guess);
        return last;
    }

    private static MoveResult LoseRound(FindTheRules game)
    {
        MoveResult last = null!;
        foreach (var guess in Guesses(game, fitting: false).Take(game.Current.Wrong).ToList())
            last = game.Apply(guess);
        return last;
    }

    [Fact]
    public void ARoundIsNeverLongerThanTwelveEntries()
    {
        for (var round = 0; round < 100; round++)
            Assert.InRange(FindTheRules.ToFind(round) + FindTheRules.WrongToLose(round) - 1, 4, 12);
        Assert.Equal(new[] { 2, 2, 3, 3, 4 }, Enumerable.Range(0, 5).Select(FindTheRules.WrongToLose));
        Assert.Equal(new[] { 3, 3, 3, 3, 4 }, Enumerable.Range(0, 5).Select(FindTheRules.ToFind));
    }

    [Fact]
    public void BlindLuckIsWhatTheDesignNotesWorkedOut()
    {
        Assert.Equal(0.5, FindTheRules.WinByLuck(0.5, 3, 3), 12);
        Assert.Equal(0.019, FindTheRules.WinByLuck(0.2, 6, 7), 3);
        Assert.True(FindTheRules.WinByLuck(0.1, 3, 3) < 0.01);
    }

    /// <summary>The tuning table: run with a logger that shows output
    /// to read each round's pool. The assertions are the requirements:
    /// the budget never comes near naming the rule, luck stays under
    /// the line, and every range has members to spare.</summary>
    [Fact]
    public void TheBudgetOfWrongGuessesDoesNotGiveTheRuleAway()
    {
        for (var round = 0; round <= 12; round++)
        {
            var pool = FindTheRules.Pool(round);
            var (find, wrong) = (FindTheRules.ToFind(round), FindTheRules.WrongToLose(round));
            var entropy = FindTheRules.Entropy(round);
            _output.WriteLine(
                $"Round {round + 1}: find {find}, {wrong} wrong lose, {pool.Count} rules, {entropy:F2} bits");
            foreach (var family in pool.GroupBy(c => c.Rule.Family))
                _output.WriteLine(
                    $"  {family.Key} (cost {family.First().Rule.Cost}): {family.Count()} rules, "
                    + $"{family.Sum(c => c.Probability):P1}, ranges to {string.Join("/", family.Select(c => c.High).Distinct().OrderBy(h => h))}");

            Assert.True(entropy >= 4, $"round {round + 1} has {entropy:F2} bits");
            Assert.Equal(1.0, pool.Sum(c => c.Probability), 9);
            Assert.All(pool, c =>
            {
                Assert.True(c.Rule.Cost <= wrong);
                var members = c.Rule.MembersUpTo(Array.IndexOf(Rule.Ladder, c.High));
                Assert.True(members >= c.Shown + find, c.Rule.Name);
                Assert.True(
                    FindTheRules.WinByLuck((double)members / c.High, find, wrong) <= FindTheRules.LuckLine(round),
                    c.Rule.Name);
            });
        }
    }

    [Fact]
    public void EvenNumbersAreAWarmUpAndRetireByThemselves()
    {
        Assert.Contains(FindTheRules.Pool(0), c => c.Rule.Name == "even numbers");
        Assert.DoesNotContain(FindTheRules.Pool(3), c => c.Rule.Name == "even numbers");
        // The costliest rules wait for the budget to reach them.
        Assert.DoesNotContain(FindTheRules.Pool(0), c => c.Rule.Cost > 2);
        Assert.Contains(FindTheRules.Pool(12), c => c.Rule.Cost == 5);
    }

    [Fact]
    public void RuleNamesAreDistinctAndARoundShowsItsRulesFirstMembers()
    {
        var names = FindTheRules.Pool(12).Select(c => c.Rule.Name).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());

        var streams = new Streams("banana");
        for (var round = 0; round < 40; round++)
        {
            var drawn = FindTheRules.Draw(streams, round);
            Assert.InRange(drawn.Examples.Count, FindTheRules.FewestExamples, FindTheRules.MostExamples);
            Assert.Equal(
                Enumerable.Range(1, drawn.Examples[^1]).Where(drawn.Rule.Fits), drawn.Examples);
            Assert.True(drawn.Examples[^1] <= drawn.High);
            _output.WriteLine(
                $"banana {round + 1}: {drawn.Rule.Name}, 1 to {drawn.High}, shown {string.Join(", ", drawn.Examples)}");
        }
    }

    private static Rule Named(string name) => FindTheRules.Pool(12).Single(c => c.Rule.Name == name).Rule;

    [Fact]
    public void AnotherMemberIsShownWhileARivalWouldLeadThePlayerAstray()
    {
        var all = FindTheRules.Pool(12).Select(c => c.Rule).ToList();
        // 4, 8, 12 cannot be how even numbers start: three is enough.
        Assert.Equal(new[] { 4, 8, 12 }, Named("multiples of 4").Leading.Take(3));
        Assert.Equal(3, FindTheRules.ShownFor(Named("multiples of 4"), all, 3));
        // 1, 2, 4 is also how "from 1, 2 and 4, each is the sum of the
        // three before" starts, which goes on to 7; so 8 is shown too.
        var sumOfThree = Named("from 1, 2 and 4, each is the sum of the three before");
        Assert.Equal(4, FindTheRules.ShownFor(Named("powers of 2"), new[] { sumOfThree }, 3));
        // And 1, 2, 4, 8 is how "either squares or powers of 2" starts,
        // which goes on to 9; against the whole library, 16 is shown.
        Assert.Equal(5, FindTheRules.ShownFor(Named("powers of 2"), all, 3));
        // A rival that does not start the same way asks for nothing.
        Assert.Equal(3, FindTheRules.ShownFor(Named("powers of 2"), new[] { Named("squares") }, 3));
    }

    [Fact]
    public void ARuleDoesNotComeBackForTwentyRounds()
    {
        var game = Game("banana", lives: 9);
        var seen = new List<string>();
        for (var round = 0; round < 60; round++)
        {
            Assert.DoesNotContain(game.Current.Rule.Name, seen.TakeLast(FindTheRules.NoRepeatWithin));
            seen.Add(game.Current.Rule.Name);
            ClearRound(game);
        }
    }

    [Fact]
    public void TheRoundsComeFromTheSeedAndNotFromThePlayOrTheLives()
    {
        var winner = Game("banana", lives: 9);
        var loser = Game("banana", lives: 2);
        ClearRound(winner);
        LoseRound(loser);
        Assert.Equal(winner.Current.Rule.Name, loser.Current.Rule.Name);
        Assert.Equal(winner.Current.Examples, loser.Current.Examples);
        Assert.NotEqual(
            FindTheRules.Draw(new Streams("banana"), 1).Examples,
            FindTheRules.Draw(new Streams("cherry"), 1).Examples);
    }

    [Fact]
    public void WhatWasShownOrTriedIsRefusedAndIsNotAMove()
    {
        var game = Game("banana");
        var high = game.Current.High;
        Assert.Equal($"{game.Current.Examples[0]} was given.",
            Assert.Single(game.Apply(game.Current.Examples[0].ToString()).Lines));
        var miss = Guesses(game, fitting: false).First();
        Assert.True(game.Apply(miss).Accepted);
        var again = game.Apply(miss);
        Assert.False(again.Accepted);
        Assert.Equal($"{miss} was tried.", Assert.Single(again.Lines));
        Assert.Equal($"A number from 1 to {high}.", Assert.Single(game.Apply("0").Lines));
        Assert.Equal($"A number from 1 to {high}.", Assert.Single(game.Apply((high + 1).ToString()).Lines));
        Assert.Equal($"A number from 1 to {high}.", Assert.Single(game.Apply("seven").Lines));
    }

    [Fact]
    public void FindsClimbToTheOctaveAndTheRuleIsNamedWhenTheRoundIsCleared()
    {
        var game = Game("banana");
        var rule = game.Current.Rule.Name;
        var guesses = Guesses(game, fitting: true).Take(3).ToList();

        var first = game.Apply(guesses[0]);
        Assert.Equal("Yes. 2 to find.", Assert.Single(first.Lines));
        Assert.Equal((PuzzleSound.Success, 4.0), (first.Sound, first.Semitones));
        Assert.Equal(7.0, game.Apply(guesses[1]).Semitones);

        var last = game.Apply(guesses[2]);
        Assert.Equal(12.0, last.Semitones);
        Assert.Equal($"Yes. The rule was: {rule}.", last.Lines[0]);
        Assert.StartsWith("Round 2. 1 to ", last.Lines[1]);
        Assert.StartsWith("The rule starts ", last.Lines[2]);
        Assert.Equal("Find 3. 2 wrong guesses lose the round.", last.Lines[3]);
        Assert.Equal(1, game.Cleared);
    }

    [Fact]
    public void ALostRoundNamesItsRuleTooAndCostsALife()
    {
        var game = Game("banana");
        var rule = game.Current.Rule.Name;
        var misses = Guesses(game, fitting: false).Take(2).ToList();

        var first = game.Apply(misses[0]);
        Assert.Equal("No. 1 more wrong guess loses the round.", Assert.Single(first.Lines));
        Assert.Equal((PuzzleSound.Fail, -5.0), (first.Sound, first.Semitones));

        var second = game.Apply(misses[1]);
        Assert.Equal(-12.0, second.Semitones);
        Assert.Equal($"No. The rule was: {rule}.", second.Lines[0]);
        Assert.Equal("2 lives left.", second.Lines[1]);
        Assert.StartsWith("Round 2. ", second.Lines[2]);
        Assert.Equal(2, game.Lives);
    }

    [Fact]
    public void TheLastLifeEndsTheGameAndTheResultNamesTheLives()
    {
        var game = Game("banana", lives: 1, extraLifeEvery: 0);
        ClearRound(game);
        var last = LoseRound(game);
        Assert.True(game.Finished);
        Assert.Equal("No lives left. Cleared 1 round on 1 life.", last.Lines[^1]);
        Assert.False(game.Apply("5").Accepted);
    }

    [Fact]
    public void AnExtraLifeIsWonBackButNeverBeyondTheStart()
    {
        var game = Game("banana", lives: 2, extraLifeEvery: 2);
        ClearRound(game);
        // At the cap, nothing is awarded, and the count carries on.
        Assert.DoesNotContain(ClearRound(game).Lines, line => line.StartsWith("Extra life"));
        Assert.Equal(2, game.Lives);

        LoseRound(game);
        ClearRound(game);
        Assert.Equal(1, game.Lives);
        Assert.Contains("Extra life. 2 lives.", ClearRound(game).Lines);
        Assert.Equal(2, game.Lives);
    }

    [Fact]
    public void WhereThingsStandSaysWhatHasBeenLearned()
    {
        var game = Game("banana");
        var round = game.Current;
        var hit = Guesses(game, fitting: true).First();
        var miss = Guesses(game, fitting: false).First();
        game.Apply(hit);
        game.Apply(miss);
        Assert.Equal(
            $"Round 1, 1 to {round.High}. The rule starts {string.Join(", ", round.Examples)}. "
            + $"Found: {hit}. Wrong: {miss}. "
            + "1 of 3 found, 1 more wrong guess loses the round. 3 lives.",
            game.Status);
    }

    /// <summary>Frozen: if this changes, every seeded game changed, and
    /// <see cref="FindTheRules.Version"/> must move with it.</summary>
    [Fact]
    public void ASeedIsAPromise()
    {
        var game = new FindTheRules();
        Assert.Equal(2, game.Version);
        Assert.Empty(game.Start(new Streams("banana")));
        Assert.Equal(
            "Round 1, 1 to 50. The rule starts 3, 13, 23. "
            + "0 of 3 found, 2 more wrong guesses lose the round. 3 lives.",
            game.Status);
        Assert.Equal("numbers containing the digit 3", game.Current.Rule.Name);
    }
}
