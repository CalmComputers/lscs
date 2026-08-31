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
    public void AVariableIsAPlacelessName()
    {
        using var ui = Start();
        // Variables are not things: nothing to perceive.
        Enter(ui, "profit = 42");
        Enter(ui, "look");
        ui.Expect("Trailhead", "The road starts here.", "Obvious exits: none.");
    }

    [Fact]
    public void NamesAreGlobalAcrossRooms()
    {
        var world = new World();
        world.Run("profit = 42");
        world.Run("dig north");
        world.Run("north");
        Assert.Equal("42", One(world, "profit"));
        Assert.Equal("50", One(world, "profit = 50"));
        world.Run("south");
        Assert.Equal("50", One(world, "profit"));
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

    // ── Matter ──

    [Fact]
    public void MakingThingsNamesThemAndTheRoomPerceivesThem()
    {
        using var ui = Start();
        Enter(ui, "make nand");
        ui.Expect("Made nand1.");
        Enter(ui, "make nand");
        ui.Expect("Made nand2.");
        Enter(ui, "look");
        ui.Expect("Trailhead", "The road starts here.",
            "You perceive nand1 and nand2 here.", "Obvious exits: none.");
    }

    [Fact]
    public void MakingWithACustomName()
    {
        var world = new World();
        Assert.Equal("Made the big lever.", One(world, "make lever the big lever"));
        Assert.Equal(new[] { "On." }, world.Run("pull the big lever"));
        Assert.Equal("the big lever, a lever: on.", One(world, "look the big lever"));
        Assert.Equal("You can't make that.", One(world, "make sandwich"));
        Assert.Equal("That name is taken.", One(world, "make bell the big lever"));
        Assert.Equal("That word is already spoken for.", One(world, "make bell north"));
    }

    [Fact]
    public void LinkingDefaultsToOutputAndFirstOpenInput()
    {
        var world = new World();
        world.Run("make lever");
        world.Run("make lever");
        world.Run("make nand");
        Assert.Equal("Linked lever1.o to nand1.ia.", One(world, "link lever1 to nand1"));
        Assert.Equal("Linked lever2.o to nand1.ib.", One(world, "link lever2 to nand1"));
        Assert.Equal("nand1.ia is already driven.", One(world, "link lever2.o to nand1.ia"));
        Assert.Equal("You can't drive an output.", One(world, "link lever1 to nand1.o"));
        Assert.Equal("You don't know the word 'ghost'.", One(world, "link ghost to nand1"));
        world.Run("profit = 1");
        // A variable is a node like any other; only the dotted form is
        // nonsense on one.
        Assert.Equal("Linked profit to nand1.ic.", One(world, "link profit to nand1"));
        Assert.Equal("profit has no wires.", One(world, "link profit.o to nand1"));
    }

    [Fact]
    public void LinksAreListedFromEitherEnd()
    {
        var world = new World();
        world.Run("make lever");
        world.Run("make bell");
        world.Run("link lever1 to bell1");
        Assert.Equal("lever1.o to bell1.ia.", One(world, "links from lever1"));
        Assert.Equal("lever1.o to bell1.ia.", One(world, "links to bell1"));
        Assert.Equal("Nothing links to lever1.", One(world, "links to lever1"));
        Assert.Equal("Unlinked.", One(world, "unlink lever1 from bell1"));
        Assert.Equal("They're not linked.", One(world, "unlink lever1 from bell1"));
        Assert.Equal("Nothing links from lever1.", One(world, "links from lever1"));
    }

    [Fact]
    public void PullingIsForLeversInTheRoom()
    {
        var world = new World();
        world.Run("make lever");
        world.Run("make nand");
        Assert.Equal(new[] { "On." }, world.Run("pull lever1"));
        Assert.Equal(new[] { "Off." }, world.Run("pull lever1"));
        Assert.Equal("You can't pull that.", One(world, "pull nand1"));
        Assert.Equal("You don't know the word 'ghost'.", One(world, "pull ghost"));
        world.Run("dig north");
        world.Run("north");
        Assert.Equal("lever1 isn't here.", One(world, "pull lever1"));
    }

    [Fact]
    public void ABellRingsWhenItsWireChanges()
    {
        var world = new World();
        world.Run("make lever");
        world.Run("make bell");
        world.Run("link lever1 to bell1");
        Assert.Equal(new[] { "On.", "bell1 rings." }, world.Run("pull lever1"));
        Assert.Equal(new[] { "Time passes." }, world.Run("z"));
        Assert.Equal(new[] { "Off.", "bell1 rings." }, world.Run("pull lever1"));
    }

    [Fact]
    public void ABellInAnotherRoomRingsUnheard()
    {
        var world = new World();
        world.Run("make lever");
        world.Run("dig north");
        world.Run("north");
        world.Run("make bell");
        world.Run("link lever1 to bell1");
        world.Run("south");
        Assert.Equal(new[] { "On." }, world.Run("pull lever1"));
    }

    [Fact]
    public void AOneInputNandIsAnInverter()
    {
        var world = new World();
        world.Run("make lever");
        world.Run("make nand");
        world.Run("make lamp");
        world.Run("link lever1 to nand1");
        world.Run("link nand1 to lamp1");
        world.Run("z");
        world.Run("z");
        world.Run("z");
        // Lever off: the inverter lights the lamp.
        Assert.Equal("lamp1 is lit.", One(world, "look lamp1"));
        world.Run("pull lever1");
        world.Run("z");
        world.Run("z");
        world.Run("z");
        Assert.Equal("lamp1 is dark.", One(world, "look lamp1"));
    }

    [Fact]
    public void WiresAreReadableInExpressionsButNeverCreatedByReading()
    {
        var world = new World();
        world.Run("make lever");
        Assert.Equal("0", One(world, "lever1.o"));
        world.Run("pull lever1");
        Assert.Equal("-1", One(world, "lever1.o"));
        Assert.Equal("-2", One(world, "lever1.o + lever1.o"));
        Assert.Equal("You see no such wire.", One(world, "lever1.ox"));
        Assert.Equal("lever1 is a thing, not a value.", One(world, "lever1 + 1"));
        world.Run("profit = 1");
        Assert.Equal("You see no such wire.", One(world, "profit.o"));
    }

    [Fact]
    public void ScrappingAThingTakesItsWiresWithIt()
    {
        var world = new World();
        world.Run("make lever");
        world.Run("make bell");
        world.Run("link lever1 to bell1");
        Assert.Equal(new[] { "Scrapped." }, world.Run("scrap lever1"));
        Assert.Equal("Nothing links to bell1.", One(world, "links to bell1"));
        Assert.DoesNotContain(world.Look(), line => line.Contains("lever1"));
    }

    // ── Comparisons ──

    [Fact]
    public void ComparisonsAnswerInTheMaterialConvention()
    {
        var world = new World();
        Assert.Equal("-1", One(world, "3 > 2"));
        Assert.Equal("0", One(world, "2 > 3"));
        Assert.Equal("-1", One(world, "2 >= 2"));
        Assert.Equal("-1", One(world, "2 <= 3"));
        Assert.Equal("-1", One(world, "2 <> 3"));
        Assert.Equal("-1", One(world, "2 == 2"));
        Assert.Equal("-1", One(world, "1.5 < 2"));
        Assert.Equal("-1", One(world, "\"apple\" < \"banana\""));
        Assert.Equal("You can't compare a text to an int.", One(world, "\"a\" > 1"));
    }

    [Fact]
    public void ComparisonsSitBetweenSumsAndGates()
    {
        var world = new World();
        // Sums bind tighter: (1+2) > 2.
        Assert.Equal("-1", One(world, "1 + 2 > 2"));
        // Gates bind looser: (3>2) and (5>4).
        Assert.Equal("-1", One(world, "3 > 2 and 5 > 4"));
        Assert.Equal("0", One(world, "not (3 > 2)"));
    }

    [Fact]
    public void DoubleEqualsIsAComparisonNotADefinition()
    {
        var world = new World();
        world.Run("profit = 42");
        Assert.Equal("-1", One(world, "profit == 42"));
        Assert.Equal("0", One(world, "profit <> 42"));
        // Still a variable holding 42, not redefined.
        Assert.Equal("42", One(world, "profit"));
    }

    // ── Variables in the graph ──

    [Fact]
    public void AVariableLinksToABellAndChangesRingIt()
    {
        var world = new World();
        world.Run("make bell");
        world.Run("profit = 0");
        Assert.Equal("Linked profit to bell1.ia.", One(world, "link profit to bell1"));
        Assert.Equal(new[] { "5", "bell1 rings." }, world.Run("profit = 5"));
        Assert.Equal(new[] { "Time passes." }, world.Run("z"));
    }

    [Fact]
    public void ADrivenVariableRefusesAssignmentUntilUnlinked()
    {
        var world = new World();
        world.Run("make lever");
        world.Run("profit = 1");
        Assert.Equal("Linked lever1.o to profit.", One(world, "link lever1 to profit"));
        Assert.Equal("profit is driven by lever1.o.", One(world, "profit = 2"));
        world.Run("pull lever1");
        Assert.Equal("-1", One(world, "profit"));
        Assert.Equal("Unlinked.", One(world, "unlink lever1 from profit"));
        Assert.Equal("2", One(world, "profit = 2"));
    }

    [Fact]
    public void AVariableLightsALamp()
    {
        var world = new World();
        world.Run("make lamp");
        world.Run("profit = 0");
        world.Run("link profit to lamp1");
        world.Run("z");
        Assert.Equal("lamp1 is dark.", One(world, "look lamp1"));
        world.Run("profit = 7");
        Assert.Equal("lamp1 is lit.", One(world, "look lamp1"));
    }

    [Fact]
    public void ScrappingALinkedVariableDropsItsLinks()
    {
        var world = new World();
        world.Run("make bell");
        world.Run("profit = 0");
        world.Run("link profit to bell1");
        Assert.Equal(new[] { "Scrapped." }, world.Run("scrap profit"));
        Assert.Equal("Nothing links to bell1.", One(world, "links to bell1"));
    }

    [Fact]
    public void VariableLinksAreListedByName()
    {
        var world = new World();
        world.Run("make bell");
        world.Run("profit = 0");
        world.Run("link profit to bell1");
        Assert.Equal("profit to bell1.ia.", One(world, "links from profit"));
    }

    [Fact]
    public void LookingAtAThingReadsItsWires()
    {
        var world = new World();
        world.Run("make nand");
        Assert.Equal("nand1, a nand: no wires yet.", One(world, "look nand1"));
        world.Run("make lever");
        world.Run("link lever1 to nand1");
        world.Run("link nand1 to nand1.ib");
        world.Run("z");
        // ia from the lever (off): 0. ib fed back from o. o settles to
        // whatever the last tick computed; just assert the shape.
        var line = One(world, "look nand1");
        Assert.StartsWith("nand1, a nand: ia 0, ib ", line);
    }

    [Fact]
    public void TheRecordedExchangeStillHolds()
    {
        using var ui = Start();
        ui.RunScenario(Path.Combine("scenarios", "road.srs"));
    }
}
