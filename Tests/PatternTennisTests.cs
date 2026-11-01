using Lightspeed.PuzzleSet;
using Lightspeed.Testing;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The court on libraries small enough to check by hand, the
/// real library's shape, and the game through the shell.</summary>
public sealed class PatternTennisTests : IDisposable
{
    private readonly IndexSandbox _sandbox = new();

    public void Dispose() => _sandbox.Dispose();

    private static Pattern P(string name, IEnumerable<int> terms) => new("test", 1, name, terms.ToArray());

    private static readonly Pattern Counting = P("counting", Enumerable.Range(1, 40));

    /// <summary>1 to 4, then 6 onwards: agrees with counting until 5.</summary>
    private static readonly Pattern Skipping = P("skipping five", Enumerable.Range(1, 40).Where(n => n != 5));

    /// <summary>1 to 6, then 8 onwards: agrees with counting for six
    /// numbers, which is enough to be established.</summary>
    private static readonly Pattern SkippingSeven = P("skipping seven", Enumerable.Range(1, 40).Where(n => n != 7));

    private static readonly Pattern Evens = P("evens", Enumerable.Range(1, 40).Select(n => 2 * n));

    private static Court Court(ForgetMode forgetting, params Pattern[] library)
    {
        var court = new Court(library, forgetting);
        court.Serve(new[] { 1, 2, 3, 4 });
        return court;
    }

    private static Court Court(params Pattern[] library) => Court(ForgetMode.Forever, library);

    [Fact]
    public void AnEstablishedPatternBrokenTwiceIsForgotten()
    {
        var court = Court(Counting, SkippingSeven);
        Assert.Equal(new[] { "counting", "skipping seven" }, court.InPlay().Select(l => l.Pattern.Name));
        court.Play(5);
        court.Play(6);

        // Skipping seven had 8 coming: one strike, and still in play.
        var seven = court.Play(7);
        Assert.True(seven.Predicted);
        Assert.Equal((1, 2, 0), (seven.Broken, seven.InPlay, seven.Cost));
        Assert.Empty(seven.Events);
        Assert.Equal(1, court.InPlay().Single(l => l.Pattern == SkippingSeven).Strikes);

        // It had agreed with six numbers; the second strike forgets it.
        var eight = court.Play(8);
        Assert.Equal(new[] { "Forgotten: skipping seven." }, eight.Events);
        Assert.True(court.IsForgotten(SkippingSeven));
        Assert.Equal(new[] { Counting }, court.InPlay().Select(l => l.Pattern));
    }

    [Fact]
    public void APatternThatBreaksBeforeItIsEstablishedOnlyLeavesPlay()
    {
        var court = Court(Counting, Skipping);
        court.Play(5);
        // Skipping five's second strike, having agreed with four numbers.
        var six = court.Play(6);
        Assert.Empty(six.Events);
        Assert.False(court.IsForgotten(Skipping));
        Assert.Equal(new[] { Counting }, court.InPlay().Select(l => l.Pattern));
    }

    [Fact]
    public void ASwerveIsWhatAnyPatternHasAfterTheLastNumber()
    {
        var court = Court(Counting, Evens);
        // Counting has 5 after 4, evens 6.
        Assert.Equal(new[] { 5, 6 }, court.Swerves().Keys);
    }

    [Fact]
    public void ANumberNothingExplainsTeetersThenBlipsOutAndTakesItsStrikeWithIt()
    {
        var court = Court(Counting);
        Assert.False(court.Play(9).Predicted);
        Assert.True(court.IsTeetering(4));
        Assert.Equal(1, court.InPlay().Single().Strikes);

        // Played, then three shots more unexplained.
        Assert.Empty(court.Play(6).Events);
        Assert.Empty(court.Play(7).Events);
        Assert.Equal(new[] { "9 blipped out." }, court.Play(8).Events);
        Assert.Equal(new int?[] { 1, 2, 3, 4, null, 6, 7, 8 }, court.Numbers);
        // Counting is back to full strength: the gap agrees with anything.
        Assert.Equal(0, court.InPlay().Single().Strikes);
    }

    [Fact]
    public void ACourtWithNothingInPlayIsTheVoid()
    {
        var court = Court(Counting);
        Assert.False(court.Play(50).Void);
        Assert.True(court.Play(51).Void);
    }

    [Fact]
    public void AGlancingShotCostsHowFarItFallsShortOfTheBestSupported()
    {
        var alsoCounting = P("counting again", Enumerable.Range(1, 40).Append(0).ToArray().AsEnumerable());
        var court = Court(Counting, alsoCounting, Skipping);
        // Two patterns had 5 coming, one had 6: 6 is half as supported.
        var shot = court.Play(6);
        Assert.Equal((2, 3, 50), (shot.Broken, shot.InPlay, shot.Cost));
    }

    [Fact]
    public void AForgottenPatternComesBackAfterAWhileWhenSetTo()
    {
        var court = Court(ForgetMode.ForAWhile, Counting, SkippingSeven);
        for (var n = 5; n <= 8; n++)
            court.Play(n);
        Assert.True(court.IsForgotten(SkippingSeven));
        var events = new List<string>();
        for (var n = 9; n < 9 + Lightspeed.PuzzleSet.Court.Return; n++)
            events.AddRange(court.Play(n).Events);
        Assert.Contains("Back: skipping seven.", events);
        Assert.False(court.IsForgotten(SkippingSeven));
    }

    /// <summary>5, 6 and 7, then odd numbers: agrees with counting on
    /// three numbers only.</summary>
    private static readonly Pattern ThenOdds = P("then odds", new[] { 5, 6 }.Concat(Enumerable.Range(3, 20).Select(n => 2 * n + 1)));

    [Fact]
    public void APatternComesInOnTheLastThreeNumbersAndCanTakeTheRally()
    {
        var court = Court(Counting, ThenOdds);
        court.Play(5);
        court.Play(6);
        court.Play(7);
        var odds = court.InPlay().Single(l => l.Pattern == ThenOdds);
        Assert.Equal((3, 0), (odds.Span, odds.Strikes));
        Assert.Equal(new[] { 8, 9 }, court.Predictions(court.InPlay()).Keys);

        // Taking the fork off a lone holder costs nothing.
        var nine = court.Play(9);
        Assert.True(nine.Predicted);
        Assert.Equal(0, nine.Cost);
        Assert.Equal(1, court.InPlay().Single(l => l.Pattern == Counting).Strikes);

        // Counting's second strike: it had agreed with seven numbers.
        Assert.Equal(new[] { "Forgotten: counting." }, court.Play(11).Events);
        Assert.Equal(new[] { ThenOdds }, court.InPlay().Select(l => l.Pattern));
    }

    [Fact]
    public void AJumpLetsInWhatHasItAndMustBeFollowed()
    {
        var tens = P("tens", Enumerable.Range(1, 40).Select(n => 10 * n));
        var court = Court(Counting, Evens, tens);
        court.Play(5);
        court.Play(6);
        // Counting has 20 further on, and evens and tens have it too.
        Assert.True(court.IsJump(20));
        Assert.False(court.IsJump(7));
        Assert.False(court.IsJump(41));

        var jump = court.Play(20);
        Assert.False(jump.Predicted);
        Assert.True(jump.Jump);
        // What it jumped from is out of play, and nothing swerves or
        // jumps again until it is followed.
        Assert.True(court.MustFollow);
        var loose = court.InPlay();
        Assert.Equal(new[] { Evens, tens }, loose.Select(l => l.Pattern));
        Assert.All(loose, l => Assert.True(l.Joined));
        Assert.Equal(new[] { 22, 30 }, court.Predictions(loose).Keys);
        Assert.Empty(court.Swerves());
        Assert.False(court.IsJump(30));
        Assert.Empty(court.Jumps());

        // A loose ball's shot is free, and following forgets what the
        // jump left.
        var shot = court.Play(22);
        Assert.False(court.MustFollow);
        Assert.Equal(0, shot.Cost);
        Assert.Equal(new[] { "Forgotten: counting." }, shot.Events);
        // Only evens has 20 then 22.
        var joined = court.InPlay().Single();
        Assert.Equal((Evens, true, 2), (joined.Pattern, joined.Joined, joined.Standing));

        court.Play(24);
        var evens = court.InPlay().Single();
        Assert.Equal((Evens, false, 3, 0), (evens.Pattern, evens.Joined, evens.Span, evens.Strikes));
    }

    [Fact]
    public void TheComputerChoosesAJumpByHowManyWaysThereAreToFollowIt()
    {
        var tens = P("tens", Enumerable.Range(1, 40).Select(n => 10 * n));
        var court = Court(Counting, Evens, tens);
        court.Play(5);
        court.Play(6);
        // 10, 20, 30, 40: evens and tens follow each; past 40 only evens.
        var jumps = court.Jumps();
        Assert.Equal(new[] { 8, 10, 12 }, jumps.Keys.Take(3));
        Assert.Equal(1, jumps[8]);
        Assert.Equal(2, jumps[10]);
    }

    [Fact]
    public void NotFollowingAJumpIsOut()
    {
        var game = new PatternTennis();
        game.Computer.Text = "off";
        game.Start(new Streams("banana"));
        Assert.Equal("Jump.", game.Apply("343").Lines[0]);
        Assert.EndsWith("in play. Follow the jump.", game.Status);
        // Cubes would have 125 next; they are what the jump left.
        var result = game.Apply("125");
        Assert.StartsWith("Out: that does not follow the jump.", result.Lines[0]);
        Assert.Contains(result.Lines, l => l.StartsWith("2 lives left. New rally", StringComparison.Ordinal));
    }

    [Fact]
    public void TheComputerJumpsOffALoneHolder()
    {
        var game = new PatternTennis();
        game.Computer.Text = "tricky";
        game.Start(new Streams("banana"));
        var heard = new List<string>();
        // The player plays what the simplest pattern has next, so one
        // pattern holds the rally for the computer to jump off.
        for (var turn = 0; turn < 40 && !heard.Any(l => l.StartsWith("Jump: ", StringComparison.Ordinal)); turn++)
        {
            var court = game.CourtForTests;
            var next = court.Predictions(court.InPlay()).MinBy(n => n.Value.Min(l => l.Pattern.Cost)).Key;
            heard.AddRange(game.Apply(next.ToString()).Lines);
        }
        Assert.True(heard.Any(l => l.StartsWith("Jump: ", StringComparison.Ordinal)), string.Join(" / ", heard));
        Assert.True(game.CourtForTests.MustFollow);
        Assert.EndsWith("Follow the jump.", game.Status);
    }

    [Fact]
    public void AnUnexplainedNumberWithNothingToJoinStillTeeters()
    {
        var court = Court(Counting);
        court.Play(9);
        Assert.Equal(new[] { Counting }, court.InPlay().Select(l => l.Pattern));
        Assert.True(court.IsTeetering(4));
    }

    [Fact]
    public void ByDefaultWhatARallyForgotIsBackAtTheNext()
    {
        static Court Forgetting(ForgetMode mode)
        {
            var court = Court(mode, Counting, SkippingSeven);
            for (var n = 5; n <= 8; n++)
                court.Play(n);
            Assert.True(court.IsForgotten(SkippingSeven));
            Assert.Equal(new[] { SkippingSeven }, court.Forgotten);
            court.NewRally();
            return court;
        }
        Assert.False(Forgetting(ForgetMode.ForTheRally).IsForgotten(SkippingSeven));
        Assert.True(Forgetting(ForgetMode.Forever).IsForgotten(SkippingSeven));
        Assert.Equal("rally", new PatternTennis().Forgetting.Value);
    }

    [Fact]
    public void AJumpIsInAtLessThanASwerve()
    {
        var game = new PatternTennis();
        game.Start(new Streams("banana"));
        // Cubes have 343 further on, and other patterns have it too.
        Assert.True(game.CourtForTests.IsJump(343));
        var result = game.Apply("343");
        Assert.Equal("Jump.", result.Lines[0]);
        Assert.True(result.Accepted);
    }

    [Fact]
    public void TheLibraryStaysUnderItsLargestAndHasPatternsThatGoDown()
    {
        var library = PatternLibrary.For(1000);
        Assert.All(library, p => Assert.All(p.Terms, t => Assert.InRange(t, 0, 1000)));
        Assert.All(library, p => Assert.True(p.Terms.Length >= 6, p.Name));
        Assert.Equal(library.Count, library.Select(p => string.Join(",", p.Terms)).Distinct().Count());

        Terms("counting from 1 up to 5 and back down, over and over", 1, 2, 3, 4, 5, 4, 3, 2, 1, 2);
        Terms("counting down by 7 from 100", 100, 93, 86, 79);
        Terms("Recaman's: step back by 1, 2, 3 and so on when that lands on a new number above 0, forward otherwise",
            1, 3, 6, 2, 7, 13, 20, 12, 21, 11);
        Terms("from 7, halve it when even, otherwise triple it and add 1", 7, 22, 11, 34, 17, 52);
        var fibonacci = library.Single(p => p.Name == "the last digit of each Fibonacci number").Terms;
        Assert.Equal(fibonacci.Take(60), fibonacci.Skip(60).Take(60));

        void Terms(string name, params int[] opening) =>
            Assert.Equal(opening, library.Single(p => p.Name == name).Terms.Take(opening.Length));
    }

    [Fact]
    public void TheSameSeedAndMovesAreTheSameGame()
    {
        static List<string> Play()
        {
            var game = new PatternTennis();
            game.Start(new Streams("banana"));
            var said = new List<string> { game.Status };
            foreach (var move in new[] { "125", "343", "729", "789", "3" })
                said.AddRange(game.Apply(move).Lines);
            return said;
        }
        Assert.Equal(Play(), Play());
    }

    [Fact]
    public void ANumberNothingHadComingIsOutAndTheLastLifeEndsTheGame()
    {
        var game = new PatternTennis();
        game.Lives.Text = "1";
        game.Start(new Streams("banana"));
        Assert.Equal("1, 8, 27, 64. 1 life, 1 pattern in play.", game.Status);
        Assert.Equal(new[] { "Whole numbers only." }, game.Apply("cubes").Lines);
        Assert.Equal(new[] { "Nothing goes past 1000." }, game.Apply("1001").Lines);

        // A number nothing has coming, and nothing has after 64 either.
        var swerves = game.CourtForTests.Swerves();
        var nowhere = Enumerable.Range(100, 900).First(n => n != 125 && !swerves.ContainsKey(n));
        var result = game.Apply(nowhere.ToString());
        Assert.Equal(new[] { "Out. 125 was next: cubes.", "Game over: 0 shots in 1 rally, 0 patterns forgotten." }, result.Lines);
        Assert.Equal(PuzzleSound.Fail, result.Sound);
        Assert.True(game.Finished);
    }

    [Fact]
    public void ASwerveIsInAtACostAndAnythingElseIsOut()
    {
        var game = new PatternTennis();
        game.Start(new Streams("banana"));
        // Cubes have 125 coming; counting has 65 after 64.
        var result = game.Apply("65");
        Assert.Equal("Swerve.", result.Lines[0]);
        Assert.True(result.Accepted);
        Assert.Equal(3, game.Lives.Value);
    }

    [Fact]
    public void ARallyThroughTheShell()
    {
        using var ui = new ShellTestUi(PuzzleSetProgram.Create(_sandbox.Index));
        ui.Spawn(PuzzleSetProgram.ProgramName, PuzzleSetProgram.PuzzleArgument + "pattern-tennis");
        ui.Press("shift+tab");   // Open Saved Game
        ui.Press("shift+tab");   // Play
        ui.Press("shift+tab");   // Seed
        ui.Type("banana");
        ui.Press("tab");
        ui.Press("enter");
        ui.Expect("1, 8, 27, 64. 3 lives, 1 pattern in play.", "Number edit blank");

        ui.Type("125");
        ui.Press("enter");
        ui.Expect("216.");
        ui.Press("enter");
        ui.Expect("1, 8, 27, 64, 125, 216. 3 lives, 1 pattern in play.");

        // The forgotten patterns are listed after the box.
        ui.Press("tab");
        ui.Expect("Forgotten list empty");
    }
}
