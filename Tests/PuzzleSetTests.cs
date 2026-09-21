using System.Text.Json;
using Lightspeed.Core;
using Lightspeed.PuzzleSet;
using Lightspeed.Testing;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>Puzzle Set through the shell: the menu, a game of Kelly's
/// Coin, saving and opening. Under the seed "banana" the fixed coin's
/// first three flips are heads, heads, tails.</summary>
public sealed class PuzzleSetTests : IDisposable
{
    private readonly IndexSandbox _sandbox = new();

    public void Dispose() => _sandbox.Dispose();

    private ShellTestUi Ui() => new(PuzzleSetProgram.Create(_sandbox.Index));

    private static HostedApp Spawn(ShellTestUi ui, string? argument = null) =>
        ui.Spawn(PuzzleSetProgram.ProgramName, argument)!;

    /// <summary>From the puzzle list: type a seed into the last setting
    /// and press Play.</summary>
    private static void PlayWithSeed(ShellTestUi ui, string seed)
    {
        ui.Press("shift+tab");   // Open Saved Game
        ui.Press("shift+tab");   // Play
        ui.Press("shift+tab");   // Seed
        ui.Type(seed);
        ui.Press("tab");
        ui.Press("enter");
    }

    private static void Enter(ShellTestUi ui, string line)
    {
        ui.Type(line);
        ui.Press("enter");
    }

    [Fact]
    public void SpawningLandsOnThePuzzleList()
    {
        using var ui = Ui();
        Spawn(ui);
        ui.Expect("Puzzle Set", "Puzzles list Kelly's Coin");
    }

    [Fact]
    public void TheWalkIsTheListItsInstructionsItsSettingsWithTheSeedLastThenTheButtons()
    {
        using var ui = Ui();
        Spawn(ui);
        var walk = new[]
        {
            "Instructions edit read only multi line " + new KellysCoin().Instructions,
            "Coin list Heads 60 times in 100",
            "Rounds slider 20",
            "Starting points slider 100",
            "Seed edit blank The same seed gives the same game. Blank for a random one.",
            "Play button",
            "Open Saved Game button",
            "Puzzles list Kelly's Coin",
        };
        foreach (var heard in walk)
        {
            ui.Press("tab");
            ui.Expect(heard);
        }
    }

    [Fact]
    public void APuzzleArgumentOpensTheMenuAndNotAGame()
    {
        using var ui = Ui();
        var hosted = Spawn(ui, PuzzleSetProgram.PuzzleArgument + "kellys-coin");
        ui.Expect("Puzzle Set", "Puzzles list Kelly's Coin");
        Assert.Equal("Puzzle Set", hosted.Name);
    }

    [Fact]
    public void StartingAGameSaysTheCoinThenWhereThingsStand()
    {
        using var ui = Ui();
        var hosted = Spawn(ui);
        PlayWithSeed(ui, "banana");
        ui.Expect(
            "This coin lands heads 60 times in 100.",
            "100 points, round 1 of 20.",
            "Bet edit blank");
        Assert.Equal("Kelly's Coin, Puzzle Set", hosted.Name);
    }

    [Fact]
    public void ABetSpeaksTheFlipAndThePointsOnceAndPitchesItsSound()
    {
        using var ui = Ui();
        var hosted = Spawn(ui);
        PlayWithSeed(ui, "banana");

        Enter(ui, "20");
        ui.Expect("Heads. 120.");
        Assert.Equal("*Kelly's Coin, Puzzle Set", hosted.Name);
        var sound = Assert.Single(ui.Audio.OneShots);
        Assert.Equal("success.wav", Path.GetFileName(sound.Path));
        // A fifth of one's points won: 7 * log2(1.2) semitones up.
        Assert.Equal(Math.Pow(2, 7 * Math.Log2(1.2) / 12), sound.Pitch, 3);
    }

    /// <summary>Under "banana", Find The Rules opens on numbers
    /// containing the digit 3.</summary>
    [Fact]
    public void FindTheRulesPlaysThroughANumberBoxAndKeepsItsLinesInTheOutputList()
    {
        using var ui = Ui();
        var hosted = Spawn(ui);
        ui.Press("down");
        ui.Expect("Find The Rules");
        PlayWithSeed(ui, "banana");
        ui.Expect(
            "Round 1, 1 to 50. The rule starts 3, 13, 23. 0 of 3 found, 2 more wrong guesses lose the round. 3 lives.",
            "Number edit blank");
        Assert.Equal("Find The Rules, Puzzle Set", hosted.Name);

        Enter(ui, "33");
        ui.Expect("Yes. 2 to find.");
        Enter(ui, "13");
        ui.Expect("13 was given.");

        // Tab lands on the newest line; the moves are there unspoken.
        ui.Press("tab");
        ui.Expect("Output list 13 was given.");
        ui.Press("up");
        ui.Expect("Yes. 2 to find.");
        ui.Press("up");
        ui.Expect("> 33");
    }

    [Fact]
    public void ARefusedBetIsSaidAndIsNotAMove()
    {
        using var ui = Ui();
        var hosted = Spawn(ui);
        PlayWithSeed(ui, "banana");

        Enter(ui, "500");
        ui.Expect("Bet from 1 to 100.");
        Assert.Equal("Kelly's Coin, Puzzle Set", hosted.Name);
        Assert.Empty(ui.Audio.OneShots);
    }

    [Fact]
    public void AnEmptyEntrySaysWhereThingsStand()
    {
        using var ui = Ui();
        Spawn(ui);
        PlayWithSeed(ui, "banana");
        Enter(ui, "20");

        ui.Press("enter");
        ui.Expect("120 points, round 2 of 20.");
    }

    [Fact]
    public void GoingBustEndsTheGameWithItsParAndEnterReturnsToThePuzzles()
    {
        using var ui = Ui();
        var hosted = Spawn(ui);
        PlayWithSeed(ui, "banana");
        Enter(ui, "all");
        Enter(ui, "all");

        Enter(ui, "all");
        ui.Expect(
            "Tails. 0.",
            "Bust in round 3.",
            "Betting 20 in 100 of your points every round, the Kelly bet, would have finished on 218.");
        Assert.Equal("fail.wav", Path.GetFileName(ui.Audio.OneShots[^1].Path));

        Enter(ui, "5");
        ui.Expect("This game is over. Enter returns to the puzzles.");

        ui.Press("enter");
        ui.Expect("Puzzles list Kelly's Coin");
        Assert.Equal("Puzzle Set", hosted.Name);
    }

    [Fact]
    public void SavingNamesTheFileForTheUserAndOpeningItResumesTheGame()
    {
        using var ui = Ui();
        var hosted = Spawn(ui);
        PlayWithSeed(ui, "banana");
        Enter(ui, "20");

        // The dialog opens on its folder, the profile's data folder the
        // first time; Enter takes the name as filled in.
        ui.Press("ctrl+s");
        ui.Expect("puzzleset list empty");
        ui.Press("enter");
        ui.Expect("Saved.", "Bet edit blank");
        var name = $"Kelly's Coin {DateTime.Now:d MMM}";
        Assert.Equal($"{name}, Puzzle Set", hosted.Name);
        var path = Path.Combine(ui.Shell.Settings.DataPath, "puzzleset", name + ".puzzle");
        Assert.True(File.Exists(path));

        // Opened as a file, from anywhere: the moves are replayed
        // unspoken and only where things stand is said.
        var reopened = Spawn(ui, path);
        ui.Expect($"{name}, Puzzle Set", "120 points, round 2 of 20.", "Bet edit blank");
        Assert.Equal($"{name}, Puzzle Set", reopened.Name);

        Enter(ui, "all");
        ui.Expect("Heads. 240.");
    }

    [Fact]
    public void ASaveFromAnotherVersionOfThePuzzleIsDeclinedInWords()
    {
        var save = new SaveFile
        {
            Puzzle = "kellys-coin", Version = 99, Seed = "banana", Moves = { "20" },
        };
        var path = _sandbox.File(
            "old.puzzle", JsonSerializer.Serialize(save, PuzzleSetJsonContext.Default.SaveFile));

        using var ui = Ui();
        Spawn(ui, path);
        ui.Expect(
            "Puzzle Set",
            "This saved game is from another version of Kelly's Coin.",
            "Puzzles list Kelly's Coin");
    }

    [Fact]
    public void AFileThatIsNotASaveIsDeclinedInWords()
    {
        var path = _sandbox.File("junk.puzzle", "not json");
        using var ui = Ui();
        Spawn(ui, path);
        ui.Expect("Puzzle Set", "junk.puzzle is not a saved game.", "Puzzles list Kelly's Coin");
    }

    [Fact]
    public void ClosingAGameWithUnsavedMovesAsksFirst()
    {
        using var ui = Ui();
        var hosted = Spawn(ui);
        PlayWithSeed(ui, "banana");
        Enter(ui, "20");

        Assert.True(ui.Press("ctrl+w"));
        ui.Expect("Kelly's Coin has unsaved moves. Save button");
        ui.Press("escape");
        ui.Tick();
        Assert.False(hosted.IsClosed);
    }

    [Fact]
    public void ClosingAGameWithNoMovesAsksNothing()
    {
        using var ui = Ui();
        var hosted = Spawn(ui);
        PlayWithSeed(ui, "banana");

        ui.Press("ctrl+w");
        ui.Tick();
        Assert.True(hosted.IsClosed);
    }

    [Fact]
    public void SettingsAreRememberedBetweenGamesButTheSeedIsNot()
    {
        using var ui = Ui();
        Spawn(ui);
        ui.Press("tab");
        ui.Press("tab");
        ui.Press("tab");        // Rounds
        ui.Press("right");
        ui.Expect("21");
        PlayWithSeedFromRounds(ui, "banana");

        Spawn(ui);
        ui.Press("tab");
        ui.Press("tab");
        ui.Press("tab");
        ui.Expect("Rounds slider 21");
        ui.Press("tab");
        ui.Press("tab");
        ui.Expect("Seed edit blank The same seed gives the same game. Blank for a random one.");
    }

    private static void PlayWithSeedFromRounds(ShellTestUi ui, string seed)
    {
        ui.Press("tab");        // Starting points
        ui.Press("tab");        // Seed
        ui.Type(seed);
        ui.Press("tab");
        ui.Press("enter");
    }

    [Fact]
    public void ThePuzzlesAreFoundBySearchAndSpawnTheMenu()
    {
        var result = Assert.Single(new PuzzleSearchProvider().Search("kelly"));
        Assert.Equal("Kelly's Coin", result.Title);
        Assert.Equal("puzzle", result.Category);
        Assert.Equal(
            new SearchAction.Spawn("Puzzle Set", "puzzle:kellys-coin"), result.Action);
        Assert.Empty(new PuzzleSearchProvider().Search("zzz"));
    }
}

/// <summary>The puzzle layer on its own: the generator, the streams,
/// and Kelly's Coin as an object.</summary>
public sealed class PuzzleTests
{
    [Fact]
    public void ASeedIsAPromise()
    {
        // Frozen output: if this changes, every seeded game changed.
        var rng = new Streams("banana").Get("flips");
        var again = new Streams(" Banana ").Get("flips");
        for (var i = 0; i < 100; i++)
            Assert.Equal(rng.NextUInt64(), again.NextUInt64());
    }

    [Fact]
    public void StreamsDifferByNameAndByIndex()
    {
        var streams = new Streams("banana");
        var draws = new[]
        {
            streams.Get("flips").NextUInt64(),
            streams.Get("coin").NextUInt64(),
            streams.Get("flips", 1).NextUInt64(),
            new Streams("cherry").Get("flips").NextUInt64(),
        };
        Assert.Equal(draws.Length, draws.Distinct().Count());
    }

    [Fact]
    public void BoundedDrawsStayInsideTheirBounds()
    {
        var rng = new Streams("banana").Get("bounds");
        var seen = new HashSet<int>();
        for (var i = 0; i < 2000; i++)
        {
            var draw = rng.Next(55, 80);
            Assert.InRange(draw, 55, 80);
            seen.Add(draw);
        }
        Assert.Equal(26, seen.Count);
    }

    private static List<string> FlipsOf(string seed, string bet, int rounds)
    {
        var game = new KellysCoin();
        game.Start(new Streams(seed));
        var flips = new List<string>();
        for (var i = 0; i < rounds && !game.Finished; i++)
            flips.Add(game.Apply(bet).Lines[0].Split('.')[0]);
        return flips;
    }

    [Fact]
    public void TheFlipsComeFromTheSeedAndNotFromTheBets()
    {
        var cautious = FlipsOf("banana", "1", 20);
        var bolder = FlipsOf("banana", "3", 20);
        Assert.Equal(20, cautious.Count);
        Assert.Equal(cautious, bolder);
        Assert.NotEqual(cautious, FlipsOf("cherry", "1", 20));
    }

    [Fact]
    public void BeforeAnyFlipTheHiddenCoinIsBelievedToBeTheMiddleOfItsRange()
    {
        Assert.Equal(0.675, KellysCoin.PosteriorMean(0, 0), 10);
        // Heads pull the belief up, tails down, and never out of range.
        Assert.True(KellysCoin.PosteriorMean(10, 10) > 0.675);
        Assert.True(KellysCoin.PosteriorMean(0, 10) < 0.675);
        Assert.InRange(KellysCoin.PosteriorMean(0, 100), 0.55, 0.80);
    }

    [Fact]
    public void AHiddenCoinIsRevealedWhenTheGameEnds()
    {
        var game = new KellysCoin();
        game.Coin.Text = "hidden";
        game.Rounds.Text = "5";
        var opening = game.Start(new Streams("banana"));
        Assert.Equal(
            "This coin lands heads somewhere between 55 and 80 times in 100.", Assert.Single(opening));
        MoveResult last = null!;
        while (!game.Finished)
            last = game.Apply("1");
        Assert.StartsWith("Kelly betting on the flips as they came would have finished on ", last.Lines[^2]);
        Assert.Matches(@"^The coin lands heads \d\d times in 100\.$", last.Lines[^1]);
    }

    [Fact]
    public void ASettingIgnoresTextItCannotUse()
    {
        var game = new KellysCoin();
        game.Rounds.Text = "100000";
        game.Rounds.Text = "many";
        game.Coin.Text = "weighted";
        Assert.Equal(20, game.Rounds.Value);
        Assert.Equal("fixed", game.Coin.Value);
    }
}
