using Lightspeed.Road;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>Road speaks like interactive fiction, and these assert the
/// exact words: arriving is a look, movement speaks the room entered,
/// and a refusal is a sentence, not an error.</summary>
public sealed class RoadTests
{
    private static ShellTestUi Start()
    {
        var ui = new ShellTestUi(RoadProgram.Create());
        ui.Spawn(RoadProgram.ProgramName);
        return ui;
    }

    private static void Enter(ShellTestUi ui, string line)
    {
        ui.Type(line);
        ui.Press("enter");
    }

    [Fact]
    public void ArrivingSpeaksTheStartingRoom()
    {
        using var ui = Start();
        ui.Expect("Road", "console input blank");
        ui.Wait(1);
        ui.Expect("Trailhead", "The road starts here.", "Obvious exits: none.");
    }

    [Fact]
    public void LookSpeaksTheRoomAgain()
    {
        using var ui = Start();
        Enter(ui, "look");
        ui.Expect("Trailhead", "The road starts here.", "Obvious exits: none.");
    }

    [Fact]
    public void TheShortLookWorksToo()
    {
        using var ui = Start();
        Enter(ui, "l");
        ui.Expect("Trailhead", "The road starts here.", "Obvious exits: none.");
    }

    [Fact]
    public void WalkingIntoNothingIsRefused()
    {
        using var ui = Start();
        Enter(ui, "north");
        ui.Expect("You can't go north.");
    }

    [Fact]
    public void DiggingMakesARoomAndWalkingEntersIt()
    {
        using var ui = Start();
        Enter(ui, "dig north Math Lab");
        ui.Expect("Dug north.");
        Enter(ui, "north");
        ui.Expect("Math Lab", "Obvious exits: south.");
        Enter(ui, "s");
        ui.Expect("Trailhead", "The road starts here.", "Obvious exits: north.");
    }

    [Fact]
    public void DiggingWithoutANameStillMakesARoom()
    {
        using var ui = Start();
        Enter(ui, "dig east");
        ui.Expect("Dug east.");
        Enter(ui, "e");
        ui.Expect("A room", "Obvious exits: west.");
    }

    [Fact]
    public void DiggingNeedsAWay()
    {
        using var ui = Start();
        Enter(ui, "dig");
        ui.Expect("Dig which way?");
        Enter(ui, "dig sideways");
        ui.Expect("Dig which way?");
    }

    [Fact]
    public void DiggingWhereAnExitIsIsRefused()
    {
        using var ui = Start();
        Enter(ui, "dig north");
        ui.Expect("Dug north.");
        Enter(ui, "dig north");
        ui.Expect("There's already something north.");
    }

    [Fact]
    public void ExitsReadAsAnEnglishList()
    {
        using var ui = Start();
        Enter(ui, "dig north");
        Enter(ui, "dig east");
        Enter(ui, "dig west");
        Enter(ui, "look");
        ui.Expect("Trailhead", "The road starts here.",
            "Obvious exits: north, east, and west.");
    }

    [Fact]
    public void WaitingPassesTime()
    {
        using var ui = Start();
        Enter(ui, "wait");
        ui.Expect("Time passes.");
        Enter(ui, "z");
        ui.Expect("Time passes.");
    }

    [Fact]
    public void DescribingChangesWhatLookSpeaks()
    {
        using var ui = Start();
        Enter(ui, "describe The math from yesterday is stacked in a corner.");
        ui.Expect("Described.");
        Enter(ui, "look");
        ui.Expect("Trailhead", "The math from yesterday is stacked in a corner.",
            "Obvious exits: none.");
    }

    [Fact]
    public void EchoSpeaksItsText()
    {
        using var ui = Start();
        Enter(ui, "echo hello there");
        ui.Expect("hello there");
    }

    [Fact]
    public void AnUnknownVerbIsRefusedInFictionVoice()
    {
        using var ui = Start();
        Enter(ui, "xyzzy");
        ui.Expect("That's not a verb you know.");
    }

    [Fact]
    public void ARefusalSpendsNoTurnAndTheTranscriptKeepsTheExchange()
    {
        using var ui = Start();
        var world = new World();
        Assert.Equal(0UL, world.Ticks);
        world.Run("north");
        Assert.Equal(0UL, world.Ticks);
        world.Run("wait");
        Assert.Equal(1UL, world.Ticks);
        world.Run("dig north");
        world.Run("north");
        Assert.Equal(3UL, world.Ticks);
    }

    [Fact]
    public void TheRecordedExchangeStillHolds()
    {
        using var ui = Start();
        ui.RunScenario(Path.Combine("scenarios", "road.srs"));
    }
}
