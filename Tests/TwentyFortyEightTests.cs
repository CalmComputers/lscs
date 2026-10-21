using Lightspeed.PuzzleSet;
using Lightspeed.Testing;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

public sealed class TwentyFortyEightTests : IDisposable
{
    private readonly IndexSandbox _sandbox = new();

    public void Dispose() => _sandbox.Dispose();

    private ShellTestUi Ui() => new(PuzzleSetProgram.Create(_sandbox.Index));

    private static HostedApp Play(ShellTestUi ui, string seed = "banana")
    {
        var hosted = ui.Spawn(PuzzleSetProgram.ProgramName, PuzzleSetProgram.PuzzleArgument + "2048")!;
        ui.Press("shift+tab");   // Open Saved Game
        ui.Press("shift+tab");   // Play
        ui.Press("shift+tab");   // Seed
        ui.Type(seed);
        ui.Press("tab");
        ui.Press("enter");
        return hosted;
    }

    private static int[] Slide(params int[] line) => TwentyFortyEight.Slide(line, new List<int>());

    [Fact]
    public void ALineClosesUpAndEachTileMergesOnceNearestTheEdgeFirst()
    {
        Assert.Equal(new[] { 4, 4, 0, 0 }, Slide(2, 2, 2, 2));
        Assert.Equal(new[] { 8, 8, 0, 0 }, Slide(4, 4, 8, 0));
        Assert.Equal(new[] { 4, 2, 0, 0 }, Slide(2, 2, 2, 0));
        Assert.Equal(new[] { 2, 4, 0, 0 }, Slide(0, 2, 0, 4));
        Assert.Equal(new[] { 4, 0, 0, 0 }, Slide(0, 2, 0, 2));
        var merged = new List<int>();
        TwentyFortyEight.Slide(new[] { 2, 2, 4, 4 }, merged);
        Assert.Equal(new[] { 4, 8 }, merged);
    }

    [Fact]
    public void ABoardStartsWithTwoTilesAndTheSameSeedIsTheSameGame()
    {
        static string Board(string seed, params string[] moves)
        {
            var game = new TwentyFortyEight();
            game.Start(new Streams(seed));
            foreach (var move in moves)
                game.Apply(move);
            return string.Join(" ", Enumerable.Range(0, 16).Select(i => game.TileAt(i / 4, i % 4)));
        }

        var start = Board("banana");
        Assert.Equal(14, start.Split(' ').Count(t => t == "0"));
        Assert.Equal(start, Board("banana"));
        Assert.Equal(Board("banana", "left", "up", "right"), Board("banana", "l", "u", "r"));
    }

    [Fact]
    public void AMoveThatChangesNothingIsRefusedAndNotAMove()
    {
        var game = new TwentyFortyEight();
        game.Start(new Streams("banana"));
        MoveResult result;
        var tries = 0;
        do
            result = game.Apply("left");
        while (result.Accepted && !game.Finished && ++tries < 200);
        Assert.False(result.Accepted);
        Assert.Equal(new[] { "Nothing moves that way." }, result.Lines);
        Assert.Equal(new[] { "Moves are up, down, left, and right." }, game.Apply("sideways").Lines);
    }

    [Fact]
    public void AGameEndsWhenNoMoveIsLeftAndSaysTheScore()
    {
        var game = new TwentyFortyEight();
        game.Size.Text = "3";
        game.Start(new Streams("banana"));
        var directions = new[] { "left", "down", "right", "up" };
        MoveResult last = null!;
        for (var i = 0; i < 10_000 && !game.Finished; i++)
        {
            var result = game.Apply(directions[i % 4]);
            if (result.Accepted)
                last = result;
        }
        Assert.True(game.Finished);
        Assert.StartsWith("No moves left. Score ", last.Lines[^1]);
        Assert.Equal(PuzzleSound.Fail, last.Sound);
        Assert.Equal(new[] { "This game is over." }, game.Apply("up").Lines);
    }

    /// <summary>Under "banana" the board opens with a 2 at c2 and a 2
    /// at a3; left brings a 2 to b2, and up merges column a's two.</summary>
    [Fact]
    public void AGameOpensOnTheBoardAndShiftWithAnArrowMoves()
    {
        using var ui = Ui();
        var hosted = Play(ui);
        ui.Expect("Score 0, highest tile 2, 14 cells empty.", "grid a1 with help");
        Assert.Equal("2048, Puzzle Set", hosted.Name);

        ui.Press("shift+left");
        ui.Expect("New 2 at b2.");
        Assert.Equal("*2048, Puzzle Set", hosted.Name);
        var slide = ui.Audio.OneShots[^1];
        Assert.Equal("move.wav", Path.GetFileName(slide.Path));
        Assert.Equal(Math.Pow(2, -2 / 12.0), slide.Pitch, 3);

        // Two 2s side by side, a2 and b2: each reads its number.
        ui.Press("down");
        ui.Expect("2 a2");
        ui.Press("right");
        ui.Expect("2 b2");
        ui.Press("ctrl+home");
        ui.Expect("a1");

        // The merge lands under the cursor, which reads it.
        ui.Press("shift+up");
        ui.Expect("Merged 4.", "New 2 at c4.", "4");
        Assert.Equal(Math.Pow(2, 1 / 12.0), ui.Audio.OneShots[^1].Pitch, 3);

        ui.Press("ctrl+right");
        ui.Expect("Row 1: 4, 2, empty, empty.");
        ui.Press("ctrl+down");
        ui.Expect("Column a: 4, empty, empty, empty.");
        ui.Press("down");
        ui.Expect("a2");
        ui.Press("enter");
        ui.Expect("Score 4, highest tile 4, 13 cells empty.");
    }
}
