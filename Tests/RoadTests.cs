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
    public void AnUnknownWordIsRefusedInFictionVoice()
    {
        using var ui = Start();
        Enter(ui, "xyzzy");
        ui.Expect("You don't know the word 'xyzzy'.");
    }

    [Fact]
    public void ARefusalSpendsNoTurn()
    {
        var world = new World();
        Assert.Equal(0UL, world.Ticks);
        world.Run("north");
        Assert.Equal(0UL, world.Ticks);
        world.Run("wait");
        Assert.Equal(1UL, world.Ticks);
        world.Run("dig north");
        world.Run("north");
        Assert.Equal(3UL, world.Ticks);
        world.Run("1 / 0");
        Assert.Equal(3UL, world.Ticks);
        world.Run("1 + 1");
        Assert.Equal(4UL, world.Ticks);
    }

    // ── Expressions ──

    private static string One(World world, string line) =>
        Assert.Single(world.Run(line));

    [Fact]
    public void ArithmeticWithPrecedenceAndParens()
    {
        var world = new World();
        Assert.Equal("3", One(world, "1+2"));
        Assert.Equal("14", One(world, "2+3*4"));
        Assert.Equal("20", One(world, "(2+3)*4"));
        Assert.Equal("-5", One(world, "-5"));
        Assert.Equal("3", One(world, "7/2"));
        Assert.Equal("3.5", One(world, "7.0/2"));
        Assert.Equal("1.5", One(world, "1+0.5"));
        Assert.Equal("12", One(world, "1 2"));
    }

    [Fact]
    public void GatesActBitwiseOnInts()
    {
        var world = new World();
        Assert.Equal("1", One(world, "1 and 3"));
        Assert.Equal("3", One(world, "1 or 2"));
        Assert.Equal("2", One(world, "1 xor 3"));
        Assert.Equal("-1", One(world, "not 0"));
        Assert.Equal("-2", One(world, "5 nand 3"));
        Assert.Equal("-8", One(world, "5 nor 2"));
    }

    [Fact]
    public void TextsPrintBareAndConcatenate()
    {
        var world = new World();
        Assert.Equal("hello", One(world, "\"hello\""));
        Assert.Equal("hello there", One(world, "\"hello \" + \"there\""));
    }

    [Fact]
    public void RefusalsNameWhatWentWrong()
    {
        var world = new World();
        Assert.Equal("You can't divide by zero.", One(world, "1/0"));
        Assert.Equal("You can't add a text to an int.", One(world, "\"a\" + 1"));
        Assert.Equal("You can't and a real.", One(world, "1 and 0.5"));
        Assert.Equal("You can't invert a text.", One(world, "not \"a\""));
        Assert.Equal("A bracket is left open.", One(world, "(1+2"));
        Assert.Equal("A quote is left open.", One(world, "\"oops"));
        world.Run("net = 1");
        Assert.Equal("You don't know the word 'worth'.", One(world, "net worth"));
    }

    // ── Definitions ──

    [Fact]
    public void ADefinitionSpeaksItsValueAndTheNameResolves()
    {
        using var ui = Start();
        Enter(ui, "profit = 40 + 2");
        ui.Expect("42");
        Enter(ui, "profit + 1");
        ui.Expect("43");
    }

    [Fact]
    public void SpacesInANameVanishBothWays()
    {
        var world = new World();
        Assert.Equal("5", One(world, "net income = 5"));
        Assert.Equal("5", One(world, "netincome"));
        Assert.Equal("6", One(world, "net income + 1"));
    }

    [Fact]
    public void ADefinedObjectIsPerceivedInItsRoom()
    {
        using var ui = Start();
        Enter(ui, "profit = 42");
        Enter(ui, "look");
        ui.Expect("Trailhead", "The road starts here.",
            "You perceive profit here.", "Obvious exits: none.");
    }

    [Fact]
    public void NamesAreGlobalButObjectsStayHome()
    {
        var world = new World();
        world.Run("profit = 42");
        world.Run("dig north");
        world.Run("north");
        // Readable and assignable from another room...
        Assert.Equal("42", One(world, "profit"));
        Assert.Equal("50", One(world, "profit = 50"));
        // ...but not perceived here, and not relocated by assignment.
        Assert.DoesNotContain(world.Look(), line => line.Contains("perceive"));
        world.Run("south");
        Assert.Contains("You perceive profit here.", world.Look());
    }

    [Fact]
    public void AReservedWordCannotBeAName()
    {
        var world = new World();
        Assert.Equal("That word is already spoken for.", One(world, "and = 5"));
        Assert.Equal("That word is already spoken for.", One(world, "north = 5"));
    }

    [Fact]
    public void LookAtAThingSpeaksItsKindAndValue()
    {
        var world = new World();
        world.Run("profit = 42");
        world.Run("greeting = \"hi\"");
        Assert.Equal("profit, an int: 42.", One(world, "look profit"));
        Assert.Equal("greeting, a text: hi.", One(world, "look greeting"));
        Assert.Equal("An int: 10.", One(world, "look 5 + 5"));
    }

    [Fact]
    public void ScrappingUnmakesAThing()
    {
        var world = new World();
        world.Run("profit = 42");
        Assert.Equal("Scrapped.", One(world, "scrap profit"));
        Assert.Equal("You don't know the word 'profit'.", One(world, "profit"));
        Assert.Equal("You have nothing by that name.", One(world, "scrap profit"));
        Assert.Equal("Scrap what?", One(world, "scrap"));
    }

    [Fact]
    public void GreedyMunchTakesTheLongestKnownName()
    {
        var world = new World();
        world.Run("net = 1");
        world.Run("net income = 5");
        // "netincome" prefers the longer name over "net" + unknown.
        Assert.Equal("5", One(world, "net income"));
        Assert.Equal("1", One(world, "net"));
    }

    [Fact]
    public void TheRecordedExchangeStillHolds()
    {
        using var ui = Start();
        ui.RunScenario(Path.Combine("scenarios", "road.srs"));
    }
}
