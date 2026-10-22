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

    private static Court Court(ForgetMode forgetting, params Pattern[] library)
    {
        var court = new Court(library, forgetting);
        court.Serve(new[] { 1, 2, 3, 4 });
        return court;
    }

    private static Court Court(params Pattern[] library) => Court(ForgetMode.Forever, library);

    [Fact]
    public void APatternBrokenTwiceIsForgotten()
    {
        var court = Court(Counting, Skipping);
        Assert.Equal(new[] { "counting", "skipping five" }, court.InPlay().Select(l => l.Pattern.Name));

        // Skipping five had 6 coming: one strike, and still in play.
        var five = court.Play(5);
        Assert.True(five.Predicted);
        Assert.Equal((1, 2, 0), (five.Broken, five.InPlay, five.Cost));
        Assert.Empty(five.Events);
        Assert.Equal(1, court.InPlay().Single(l => l.Pattern == Skipping).Strikes);

        // The second strike forgets it.
        var six = court.Play(6);
        Assert.Equal(new[] { "Forgotten: skipping five." }, six.Events);
        Assert.True(court.IsForgotten(Skipping));
        Assert.Equal(new[] { Counting }, court.InPlay().Select(l => l.Pattern));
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
        var shot = court.Play(51);
        Assert.Equal(new[] { "Forgotten: counting." }, shot.Events);
        Assert.True(shot.Void);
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
        var court = Court(ForgetMode.ForAWhile, Counting, Skipping);
        court.Play(5);
        court.Play(6);
        Assert.True(court.IsForgotten(Skipping));
        var events = new List<string>();
        for (var n = 7; n < 7 + Lightspeed.PuzzleSet.Court.Return; n++)
            events.AddRange(court.Play(n).Events);
        Assert.Contains("Back: skipping five.", events);
        Assert.False(court.IsForgotten(Skipping));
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

        var result = game.Apply("100");
        Assert.Equal(new[] { "Out. 125 was next: cubes.", "Game over: 0 shots in 1 rally, 0 patterns forgotten." }, result.Lines);
        Assert.Equal(PuzzleSound.Fail, result.Sound);
        Assert.True(game.Finished);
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
    }
}
