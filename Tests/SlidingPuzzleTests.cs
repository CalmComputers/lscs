using Lightspeed.PuzzleSet;
using Lightspeed.Testing;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The sliding puzzle through the shell. Under the seed
/// "banana" the 4 by 4 board is 1 10 6 2 / hole 11 13 3 / 7 14 8 12 /
/// 9 15 5 4, and the 3 by 3 is 6 1 7 / 4 hole 2 / 5 3 8.</summary>
public sealed class SlidingPuzzleShellTests : IDisposable
{
    private readonly IndexSandbox _sandbox = new();

    public void Dispose() => _sandbox.Dispose();

    private ShellTestUi Ui() => new(PuzzleSetProgram.Create(_sandbox.Index));

    /// <summary>Spawn, pick the sliding puzzle, seed it, and play.</summary>
    private static HostedApp Play(ShellTestUi ui, string seed = "banana")
    {
        var hosted = ui.Spawn(PuzzleSetProgram.ProgramName, PuzzleSetProgram.PuzzleArgument + "sliding-puzzle")!;
        ui.Press("shift+tab");   // Open Saved Game
        ui.Press("shift+tab");   // Play
        ui.Press("shift+tab");   // Seed
        ui.Type(seed);
        ui.Press("tab");
        ui.Press("enter");
        return hosted;
    }

    [Fact]
    public void TheMenuWalkHasTheSizeAndTheMoveLimit()
    {
        using var ui = Ui();
        ui.Spawn(PuzzleSetProgram.ProgramName, PuzzleSetProgram.PuzzleArgument + "sliding-puzzle");
        ui.Expect("Puzzle Set", "Puzzles list Sliding Puzzle");
        ui.Press("tab");
        ui.Expect("Instructions edit read only multi line " + new SlidingPuzzle().Instructions);
        ui.Press("tab");
        ui.Expect("Size slider 4");
        ui.Press("tab");
        ui.Expect("Limited moves check box not checked A number of moves to solve it in, from how far the tiles are from home.");
    }

    [Fact]
    public void AGameOpensOnTheBoardAndArrowsReadTilesWithTheirCoordinates()
    {
        using var ui = Ui();
        var hosted = Play(ui);
        ui.Expect("0 moves, 2 of 15 tiles in place, hole at a2.", "grid 1 a1 with help");
        Assert.Equal("Sliding Puzzle, Puzzle Set", hosted.Name);

        ui.Press("down");
        ui.Expect("hole a2");
        var click = Assert.Single(ui.Audio.OneShots);
        Assert.Equal("move.wav", Path.GetFileName(click.Path));
        Assert.Equal(1, click.Pitch, 3);

        ui.Press("right");
        ui.Expect("11 b2");
        ui.Press("up");
        ui.Press("up");
        ui.Expect("top, 10 b1");
    }

    [Fact]
    public void SpaceSlidesTheTileAndTheCursorStaysOnTheHole()
    {
        using var ui = Ui();
        var hosted = Play(ui);
        ui.Press("down");
        ui.Press("right");          // 11 b2, next to the hole at a2

        ui.Press("space");
        ui.Expect("hole");
        Assert.Equal("*Sliding Puzzle, Puzzle Set", hosted.Name);
        // The click, pitched for a tile that went left.
        var slide = ui.Audio.OneShots[^1];
        Assert.Equal("move.wav", Path.GetFileName(slide.Path));
        Assert.Equal(Math.Pow(2, -2 / 12.0), slide.Pitch, 3);

        ui.Press("enter");
        ui.Expect("1 move, 2 of 15 tiles in place, hole at b2.");

        ui.Press("up");
        ui.Expect("10 b1");
        ui.Press("space");
        ui.Expect("hole");
        Assert.Equal(Math.Pow(2, -5 / 12.0), ui.Audio.OneShots[^1].Pitch, 3);
    }

    [Fact]
    public void ARefusedSlideIsSaidAndControlWithAnArrowReadsALine()
    {
        using var ui = Ui();
        Play(ui);
        ui.Press("right");
        ui.Expect("10 b1");
        ui.Press("space");
        ui.Expect("10 is not next to the hole.");
        ui.Press("ctrl+right");
        ui.Expect("Row 1: 1, 10, 6, 2.");
        ui.Press("ctrl+down");
        ui.Expect("Column b: 10, 11, 14, 15.");

        // The output list holds the news and no moves.
        ui.Press("tab");
        ui.Expect("Output list 10 is not next to the hole.");
        ui.Press("up");
        ui.Expect("0 moves, 2 of 15 tiles in place, hole at a2.");
        ui.Press("up");
        ui.Expect("top, 0 moves, 2 of 15 tiles in place, hole at a2.");
    }

    [Fact]
    public void ShiftWithAnArrowMovesTheHoleAndTheCursorGoesWithIt()
    {
        using var ui = Ui();
        Play(ui);                   // cursor on 1 at a1; the hole at a2
        ui.Press("shift+up");       // 1 slides down; the hole is now under the cursor
        ui.Expect("hole");
        Assert.Equal(Math.Pow(2, -5 / 12.0), ui.Audio.OneShots[^1].Pitch, 3);
        ui.Press("shift+right");    // 10 slides left; the cursor follows the hole
        ui.Expect("b1");
        ui.Press("shift+up");
        ui.Expect("top, hole b1");
        ui.Press("enter");
        ui.Expect("2 moves, 1 of 15 tiles in place, hole at b1.");
        ui.Press("ctrl+right");
        ui.Expect("Row 1: 10, hole, 6, 2.");

        // From anywhere: the cursor jumps to where the hole went.
        ui.Press("end");
        ui.Expect("2 d1");
        ui.Press("shift+down");
        ui.Expect("hole b2");
    }

    [Fact]
    public void TypingATileGoesToIt()
    {
        using var ui = Ui();
        Play(ui);
        ui.Type("15");
        ui.Expect("15 b4");
    }

    [Fact]
    public void SolvingSaysTheMovesAgainstTheShortestAndEnterReturnsToThePuzzles()
    {
        using var ui = Ui();
        var hosted = ui.Spawn(PuzzleSetProgram.ProgramName, PuzzleSetProgram.PuzzleArgument + "sliding-puzzle")!;
        ui.Press("tab");
        ui.Press("tab");            // Size
        ui.Press("left");
        ui.Expect("3");
        ui.Press("tab");            // Limited moves
        ui.Press("tab");            // Seed
        ui.Type("banana");
        ui.Press("tab");
        ui.Press("enter");
        ui.Expect("0 moves, 1 of 8 tiles in place, hole at b2.", "grid 6 a1 with help");

        // Follow a shortest solution, which the search knows.
        var game = new SlidingPuzzle();
        game.Size.Text = "3";
        game.Start(new Streams("banana"));
        var solution = SlidingPuzzleTests.ShortestSolution(game);
        foreach (var tile in solution)
        {
            ui.Type(tile.ToString());
            ui.Press("space");
        }
        // The result lines are announcements, heard before the board's
        // own reading of the cell the last tile left.
        ui.Expect(
            $"Solved in {solution.Count} moves.",
            "That is the shortest there was.",
            "hole");
        Assert.Equal("success.wav", Path.GetFileName(ui.Audio.OneShots[^1].Path));
        Assert.Equal(2, ui.Audio.OneShots[^1].Pitch, 3);

        ui.Press("space");
        ui.Expect("This game is over. Enter returns to the puzzles.");
        ui.Press("enter");
        ui.Expect("Puzzles list Sliding Puzzle");
        Assert.Equal("Puzzle Set", hosted.Name);
    }

    [Fact]
    public void ASavedGameReopensOnTheSameBoard()
    {
        using var ui = Ui();
        Play(ui);
        ui.Press("down");
        ui.Press("right");
        ui.Press("space");          // 11 left into the hole
        ui.Press("ctrl+s");
        ui.Press("enter");
        ui.Expect("Saved.", "grid hole b2 with help");
        var name = $"Sliding Puzzle {DateTime.Now:d MMM}";
        var path = Path.Combine(ui.Shell.Settings.DataPath, "puzzleset", name + ".puzzle");

        ui.Spawn(PuzzleSetProgram.ProgramName, path);
        ui.Expect(
            $"{name}, Puzzle Set",
            "1 move, 2 of 15 tiles in place, hole at b2.",
            "grid 1 a1 with help");
        ui.Press("ctrl+right");
        ui.Expect("Row 1: 1, 10, 6, 2.");
        ui.Press("down");
        ui.Expect("11 a2");
    }
}

/// <summary>The puzzle as an object: the draw, solvability, the bound,
/// the exact search, and the move limit.</summary>
public sealed class SlidingPuzzleTests
{
    /// <summary>A shortest solution of a 3 by 3 game, as the tiles to
    /// slide: at each step, the neighbour of the hole whose board is
    /// one move nearer.</summary>
    internal static List<int> ShortestSolution(SlidingPuzzle game)
    {
        var tiles = new int[9];
        for (var i = 0; i < 9; i++)
            tiles[i] = game.TileAt(i / 3, i % 3);
        var moves = new List<int>();
        for (var distance = EightPuzzle.Distance(tiles); distance > 0; distance--)
        {
            var hole = Array.IndexOf(tiles, 0);
            var found = false;
            foreach (var (dr, dc) in new[] { (-1, 0), (1, 0), (0, -1), (0, 1) })
            {
                var (r, c) = (hole / 3 + dr, hole % 3 + dc);
                if (r < 0 || r > 2 || c < 0 || c > 2)
                    continue;
                var next = (int[])tiles.Clone();
                (next[hole], next[r * 3 + c]) = (next[r * 3 + c], 0);
                if (EightPuzzle.Distance(next) != distance - 1)
                    continue;
                moves.Add(tiles[r * 3 + c]);
                tiles = next;
                found = true;
                break;
            }
            Assert.True(found);
        }
        return moves;
    }

    [Fact]
    public void EveryBoardDrawnIsSolvableAndNotSolved()
    {
        for (var size = 3; size <= 8; size++)
            for (var seed = 0; seed < 50; seed++)
            {
                var tiles = SlidingPuzzle.Draw(new Streams($"seed {seed}").Get("board"), size);
                Assert.True(SlidingPuzzle.IsSolvable(tiles, size));
                Assert.Equal(Enumerable.Range(0, size * size), tiles.OrderBy(t => t));
            }
    }

    [Fact]
    public void SolvabilityIsTheParityRule()
    {
        Assert.True(SlidingPuzzle.IsSolvable(new[] { 1, 2, 3, 4, 5, 6, 7, 8, 0 }, 3));
        Assert.False(SlidingPuzzle.IsSolvable(new[] { 1, 2, 3, 4, 5, 6, 8, 7, 0 }, 3));
        // Loyd's 14-15 puzzle.
        Assert.False(SlidingPuzzle.IsSolvable(
            new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 15, 14, 0 }, 4));
        // One slide from solved, and the hole one step from home.
        Assert.True(SlidingPuzzle.IsSolvable(
            new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 0, 15 }, 4));
    }

    [Fact]
    public void TheBoundNeverExceedsTheShortestSolution()
    {
        Assert.Equal(0, SlidingPuzzle.Bound(new[] { 1, 2, 3, 4, 5, 6, 7, 8, 0 }, 3));
        // 2 and 1 swapped in their home row: two steps, and one of them
        // must step out of the row to let the other past.
        Assert.Equal(4, SlidingPuzzle.Bound(new[] { 2, 1, 3, 4, 5, 6, 7, 8, 0 }, 3));
        for (var seed = 0; seed < 200; seed++)
        {
            var tiles = SlidingPuzzle.Draw(new Streams($"bound {seed}").Get("board"), 3);
            Assert.InRange(SlidingPuzzle.Bound(tiles, 3), 1, EightPuzzle.Distance(tiles));
        }
    }

    [Fact]
    public void TheSearchKnowsTheHardestBoard()
    {
        Assert.Equal(0, EightPuzzle.Distance(new[] { 1, 2, 3, 4, 5, 6, 7, 8, 0 }));
        Assert.Equal(1, EightPuzzle.Distance(new[] { 1, 2, 3, 4, 5, 6, 7, 0, 8 }));
        Assert.Equal(31, EightPuzzle.Distance(new[] { 8, 6, 7, 2, 5, 4, 3, 0, 1 }));
    }

    [Fact]
    public void LimitedMovesEndsTheGameWithWhatWasLeft()
    {
        var game = new SlidingPuzzle();
        game.Size.Text = "3";
        game.LimitedMoves.Text = "true";
        game.Start(new Streams("banana"));
        var bound = SlidingPuzzle.Bound(new[] { 6, 1, 7, 4, 0, 2, 5, 3, 8 }, 3);
        var budget = (SlidingPuzzle.BudgetPerBound * bound + 9) / 10 * 10;
        Assert.Equal($"{budget} of {budget} moves left, 1 of 8 tiles in place, hole at b2.", game.Status);

        // 1 down into the hole and back up, until the moves run out.
        MoveResult last = null!;
        while (!game.Finished)
            last = game.Apply("1");
        Assert.Equal(PuzzleSound.Fail, last.Sound);
        Assert.Equal("Out of moves. 7 tiles were still out of place.", last.Lines[0]);
        Assert.StartsWith("The shortest solution was ", last.Lines[1]);
        Assert.Equal("This game is over.", game.Apply("1").Lines[0]);
    }

    [Fact]
    public void ARefusedMoveIsNotAMove()
    {
        var game = new SlidingPuzzle();
        game.Start(new Streams("banana"));
        Assert.False(game.Apply("0").Accepted);
        Assert.Equal("That is the hole.", game.Apply("0").Lines[0]);
        Assert.Equal("Tiles go from 1 to 15.", game.Apply("16").Lines[0]);
        Assert.Equal("6 is not next to the hole.", game.Apply("6").Lines[0]);
        Assert.Equal("0 moves, 2 of 15 tiles in place, hole at a2.", game.Status);
    }
}
