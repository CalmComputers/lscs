using Lightspeed.Road;
using Lightspeed.Testing;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>Road speaks like interactive fiction, and these assert the
/// exact words: arriving is a look, movement speaks the room entered,
/// and a refusal is a sentence, not an error.</summary>
public sealed class RoadTests : IDisposable
{
    private const string Roadside = "The Roadside";

    private const string RoadsideBlurb =
        "Welcome to your new pocket dimension! This is colloquially known as the"
        + " roadside, but the technical term is (of course) realspace. It is the"
        + " physical abstraction over the computational wiring that sits at the core"
        + " of ROAD. Type `help' for a list of commands, as well as some tricks to try.";

    private readonly IndexSandbox _sandbox = new();

    public void Dispose() => _sandbox.Dispose();

    private ShellTestUi Ui() =>
        new(RoadProgram.Create(_sandbox.Index, _sandbox.Path("presets")));

    private ShellTestUi Start()
    {
        var ui = Ui();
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
        ui.Expect("Untitled, Road", "console input blank");
        ui.Wait(1);
        ui.Expect(Roadside, RoadsideBlurb, "Obvious exits: none.");
    }

    [Fact]
    public void LookSpeaksTheRoomAgain()
    {
        using var ui = Start();
        Enter(ui, "look");
        ui.Expect(Roadside, RoadsideBlurb, "Obvious exits: none.");
    }

    [Fact]
    public void TheShortLookWorksToo()
    {
        using var ui = Start();
        Enter(ui, "l");
        ui.Expect(Roadside, RoadsideBlurb, "Obvious exits: none.");
    }

    [Fact]
    public void TheShortLookTakesAnArgumentToo()
    {
        var world = new World();
        world.Run("profit = 42");
        world.Run("make lever");
        Assert.Equal("profit, an int: 42.", One(world, "l profit"));
        Assert.Equal("lever1, a lever: off.", One(world, "l lever1"));
    }

    [Fact]
    public void HelpListsTheStatementsAndSpendsNoTurn()
    {
        var world = new World();
        var lines = world.Run("help");
        Assert.Equal(5, lines.Count);
        Assert.StartsWith("Statements: look (l), north, east, south, west", lines[0]);
        Assert.StartsWith("Anything else is an expression or a definition", lines[1]);
        Assert.StartsWith("An alias yields to a name", lines[2]);
        Assert.StartsWith("Closer looks: help and a statement", lines[3]);
        Assert.StartsWith("help tricks is the recipe book", lines[4]);
        Assert.Equal(0UL, world.Ticks);
    }

    [Fact]
    public void RenamingKeepsTheGraphAndRelabelsLinks()
    {
        var world = new World();
        world.Run("make lever");
        world.Run("make bell");
        world.Run("link lever1 to bell1");
        Assert.Equal(new[] { "Renamed." }, world.Run("rename lever1 to Master Switch"));
        // The link's spoken label follows the display name, and the
        // wiring still works under the new key.
        Assert.Equal("Master Switch.o to bell1.ia.", One(world, "links from master switch"));
        Assert.Equal(new[] { "On.", "bell1 rings." }, world.Run("pull master switch"));
        // Variables rename too.
        world.Run("profit = 5");
        world.Run("make gauge");
        world.Run("link profit to gauge1");
        world.Run("rename profit to net income");
        Assert.Equal("net income, an int: 5.", One(world, "l net income"));
        Assert.Equal("netincome to gauge1.ia.", One(world, "links to gauge1"));
        // Refusals.
        Assert.Equal("Rename what to what?", One(world, "rename"));
        Assert.Equal("You don't know the word 'ghost'.", One(world, "rename ghost to spirit"));
        Assert.Equal("That name is taken.", One(world, "rename bell1 to gauge1"));
        Assert.Equal("That word is already spoken for.", One(world, "rename bell1 to scale"));
    }

    [Fact]
    public void HelpAnswersStatementsTopicsAndTricks()
    {
        var world = new World();
        // Aliases reach the same entries.
        Assert.Equal(world.Run("help look"), world.Run("help l"));
        Assert.Equal(world.Run("help north"), world.Run("help w"));
        Assert.Equal(world.Run("help wait"), world.Run("help z"));
        Assert.StartsWith("fuse (f) a with b [as name]", world.Run("help fuse")[0]);
        Assert.StartsWith("Truth is material", world.Run("help expressions")[3]);
        // The recipe book: a header and fourteen named tricks, each of
        // which answers with its wiring.
        var tricks = world.Run("help tricks");
        Assert.Equal(15, tricks.Count);
        foreach (var line in tricks.Skip(1))
        {
            var name = line[..line.IndexOf(" - ", StringComparison.Ordinal)];
            Assert.True(world.Run("help " + name).Count > 1, name);
        }
        Assert.Equal(new[] { "There's no help for that." }, world.Run("help xyzzy"));
        // The whole manual is turnless.
        Assert.Equal(0UL, world.Ticks);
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
        ui.Expect(Roadside, RoadsideBlurb, "Obvious exits: north.");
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
        ui.Expect(Roadside, RoadsideBlurb,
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
        ui.Expect(Roadside, "The math from yesterday is stacked in a corner.",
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

    [Fact]
    public void ALoneOperatorIsAValue()
    {
        var world = new World();
        Assert.Equal("+", One(world, "+"));
        Assert.Equal("nand", One(world, "nand"));
        Assert.Equal(">=", One(world, ">="));
        Assert.Equal("not", One(world, "not"));
        Assert.Equal("An operator: *.", One(world, "look *"));
        // Storable like any value, and refused in arithmetic.
        Assert.Equal("+", One(world, "plus = +"));
        Assert.Equal("+", One(world, "plus"));
        Assert.Equal("You can't add an operator to an int.", One(world, "plus + 1"));
        Assert.Equal("You can't compare an operator to an int.", One(world, "plus > 1"));
        Assert.Equal("You can't nand an operator.", One(world, "1 nand plus"));
    }

    [Fact]
    public void ALoneOperatorCollapsesToItsGeneralMachine()
    {
        var world = new World();
        Assert.Equal("Made adder, 571 nands, distilled from 960.",
            One(world, "collapse + as adder"));
        world.Run("a = 30");
        world.Run("b = 12");
        world.Run("link a to adder");
        world.Run("link b to adder");
        Assert.Equal("42", One(world, "adder.o"));
        world.Run("collapse not as inverter");
        Assert.Equal("-1", One(world, "inverter.o"));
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
        ui.Expect(Roadside, RoadsideBlurb, "Obvious exits: none.");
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
    public void AnAliasRunsItsStatement()
    {
        var world = new World();
        Assert.Equal("Made lever1.", One(world, "m lever"));
        Assert.Equal(new[] { "On." }, world.Run("pu lever1"));
        Assert.Equal("Dug north.", One(world, "d north"));
        Assert.StartsWith("Made adder", world.Run("c 2 + 3 as adder")[0]);
        Assert.Equal("Scrapped.", One(world, "sc lever1"));
        // The manual answers the alias too, still turnless.
        var before = world.Ticks;
        Assert.Equal(world.Run("help collapse"), world.Run("help c"));
        Assert.Equal(world.Run("help"), world.Run("h"));
        Assert.Equal(before, world.Ticks);
    }

    [Fact]
    public void AnAliasYieldsToANameAndScrapGivesItBack()
    {
        var world = new World();
        Assert.Equal("You can't go south.", One(world, "s"));
        // A proper definition takes the alias; the full word still
        // walks, and still refuses as a name.
        Assert.Equal("0", One(world, "s = 0"));
        Assert.Equal("0", One(world, "s"));
        Assert.Equal("4", One(world, "s + 4"));
        Assert.Equal("You can't go south.", One(world, "south"));
        Assert.Equal("That word is already spoken for.", One(world, "south = 5"));
        Assert.Equal("Scrapped.", One(world, "scrap s"));
        Assert.Equal("You can't go south.", One(world, "s"));
        // A thing takes an alias too - collapse x as m is the house
        // style - and shadows it the same way while it lives.
        Assert.Equal("Made m.", One(world, "make bell m"));
        Assert.Equal("m is a thing, not a value.", One(world, "m"));
        Assert.Equal("Made lever1.", One(world, "make lever"));
        Assert.Equal("Scrapped.", One(world, "scrap m"));
        Assert.Equal("Made lamp1.", One(world, "m lamp"));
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
        ui.Expect(Roadside, RoadsideBlurb,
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
    public void ABellRingsWhenItsWireLandsOnNonzero()
    {
        var world = new World();
        world.Run("make lever");
        world.Run("make bell");
        world.Run("link lever1 to bell1");
        Assert.Equal(new[] { "On.", "bell1 rings." }, world.Run("pull lever1"));
        Assert.Equal(new[] { "Time passes." }, world.Run("z"));
        // Falling silent to zero is not news.
        Assert.Equal(new[] { "Off." }, world.Run("pull lever1"));
        // One nonzero to another rings again.
        world.Run("profit = 1");
        world.Run("make bell");
        Assert.Equal(new[] { "Linked profit to bell2.ia.", "bell2 rings." },
            world.Run("link profit to bell2"));
        Assert.Equal(new[] { "2", "bell2 rings." }, world.Run("profit = 2"));
        Assert.Equal(new[] { "0" }, world.Run("profit = 0"));
    }

    [Fact]
    public void AButtonReleasesAOneTurnPulse()
    {
        var world = new World();
        world.Run("make button");
        world.Run("make bell");
        world.Run("link button1 to bell1");
        Assert.Equal(new[] { "Click.", "bell1 rings." }, world.Run("press button1"));
        // The pulse ends with its turn; the release is not news.
        Assert.Equal("0", One(world, "button1.o"));
        Assert.Equal(new[] { "Time passes." }, world.Run("z"));
        Assert.Equal("Press what?", One(world, "press"));
        world.Run("make lever");
        Assert.Equal("You can't press that.", One(world, "press lever1"));
        Assert.Equal("You don't know the word 'ghost'.", One(world, "press ghost"));
    }

    [Fact]
    public void APanelIsTheMaterialKeyboard()
    {
        var world = new World();
        world.Run("make panel");
        world.Run("collapse + as m");
        world.Run("link panel1 to m.ia");
        Assert.Equal(new[] { "42" }, world.Run("type 6 * 7 on panel1"));
        Assert.Equal("panel1, a panel: o 42.", One(world, "l panel1"));
        Assert.Equal("42", One(world, "m.o"));
        Assert.Equal("You can't put a text on a panel.", One(world, "type \"hi\" on panel1"));
        Assert.Equal("You can't put a real on a panel.", One(world, "type 1.5 on panel1"));
        world.Run("make lever");
        Assert.Equal("You can't type on that.", One(world, "type 5 on lever1"));
        Assert.Equal("Type what on what?", One(world, "type 5"));
        Assert.Equal("You don't know the word 'ghost'.", One(world, "type 5 on ghost"));
    }

    [Fact]
    public void AGaugeSpeaksWhatItsWireBecomes()
    {
        var world = new World();
        world.Run("make gauge");
        world.Run("x = 1");
        Assert.Equal(new[] { "Linked x to gauge1.ia.", "gauge1: 1." },
            world.Run("link x to gauge1"));
        Assert.Equal(new[] { "5", "gauge1: 5." }, world.Run("x = 5"));
        // The same value again is no change.
        Assert.Equal(new[] { "5" }, world.Run("x = 5"));
        // Unlike the bell, zero is news.
        Assert.Equal(new[] { "0", "gauge1: 0." }, world.Run("x = 0"));
        // Heard in its own room only.
        world.Run("dig north");
        world.Run("north");
        Assert.Equal(new[] { "9" }, world.Run("x = 9"));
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

    // ── Machines: collapse and transcend ──

    [Fact]
    public void CollapsedOperatorsMatchTheBehavioralAnswers()
    {
        var pairs = new (long A, long B)[]
        {
            (7, 3), (-7, 3), (7, -3), (-7, -3), (0, 9), (123456789, -987), (-1, 1),
        };
        var ops = new[]
        {
            "+", "-", "*", "/", "nand", "nor", "and", "or", "xor",
            ">", "<", ">=", "<=", "==", "<>",
        };
        foreach (var (a, b) in pairs)
            foreach (var op in ops)
            {
                var world = new World();
                world.Run($"a = {a}");
                world.Run($"b = {b}");
                var expected = Assert.Single(world.Run($"a {op} b"));
                world.Run($"collapse a {op} b as m");
                Assert.Equal(expected, Assert.Single(world.Run("m.o")));
            }
    }

    [Fact]
    public void AMaterialDividerAnswersAllOnesForZero()
    {
        var world = new World();
        world.Run("a = 5");
        world.Run("b = 0");
        world.Run("collapse a / b as m");
        Assert.Equal("-1", One(world, "m.o"));
    }

    [Fact]
    public void CollapseSpeaksTheNandCount()
    {
        var world = new World();
        world.Run("x = 1");
        world.Run("y = 1");
        Assert.Equal("Made m, 64 nands.", One(world, "collapse x nand y as m"));
        // A literal-only expression folds to a constant emitter.
        Assert.Equal("Made machine1, 0 nands, distilled from 960.",
            One(world, "collapse 1 + 1"));
        Assert.Equal("2", One(world, "machine1.o"));
    }

    [Fact]
    public void AMachineSamplesItsPortsAndCanBeRewired()
    {
        var world = new World();
        world.Run("profit = 10");
        world.Run("collapse profit + 1 as m");
        Assert.Equal("11", One(world, "m.o"));
        // Independence: the machine holds the sample, not the variable.
        world.Run("profit = 99");
        world.Run("z");
        Assert.Equal("11", One(world, "m.o"));
        // Messing with its inputs is the ordinary object command.
        Assert.Equal("Linked profit to m.ia.", One(world, "link profit to m"));
        Assert.Equal("100", One(world, "m.o"));
    }

    [Fact]
    public void ADottedReferenceCollapsesPreLinked()
    {
        var world = new World();
        world.Run("make lever");
        world.Run("collapse lever1.o + 1 as m");
        Assert.Equal("lever1.o to m.ia.", One(world, "links from lever1"));
        Assert.Equal("1", One(world, "m.o"));
        world.Run("pull lever1");
        Assert.Equal("0", One(world, "m.o"));
    }

    [Fact]
    public void OnlyIntsCollapse()
    {
        var world = new World();
        Assert.Equal("You can't collapse a real.", One(world, "collapse 1.5"));
        Assert.Equal("You can't collapse a text.", One(world, "collapse \"hi\""));
        world.Run("r = 2.5");
        Assert.Equal("You can't collapse a real.", One(world, "collapse r + 1"));
        world.Run("make lever");
        Assert.Equal("lever1 is a thing, not a value.", One(world, "collapse lever1 + 1"));
    }

    [Fact]
    public void TranscendingLeavesTheMachineRunningNowhere()
    {
        var world = new World();
        world.Run("collapse 1 + 1 as m");
        Assert.Contains("You perceive m here.", world.Look());
        Assert.Equal(new[] { "Transcended." }, world.Run("transcend m"));
        Assert.DoesNotContain(world.Look(), line => line.Contains("perceive"));
        Assert.Equal("2", One(world, "m.o"));
        Assert.Equal("m, a transcended machine of 0 nands: o 2.", One(world, "look m"));
        Assert.Equal("m has already transcended.", One(world, "transcend m"));
        Assert.Equal(new[] { "Scrapped." }, world.Run("scrap m"));
    }

    [Fact]
    public void OnlyMachinesTranscend()
    {
        var world = new World();
        world.Run("make nand");
        Assert.Equal("You can't transcend that.", One(world, "transcend nand1"));
        world.Run("x = 5");
        Assert.Equal("You can't transcend that.", One(world, "transcend x"));
        Assert.Equal("You don't know the word 'ghost'.", One(world, "transcend ghost"));
    }

    [Fact]
    public void TheAlarmRingsWhenProfitCrossesTheThreshold()
    {
        var world = new World();
        world.Run("make bell");
        world.Run("profit = 0");
        world.Run("collapse profit > 100 as alarm");
        world.Run("link profit to alarm");
        world.Run("link alarm to bell1");
        Assert.Equal(new[] { "50" }, world.Run("profit = 50"));
        Assert.Equal(new[] { "Time passes." }, world.Run("z"));
        // Senses perceive the end of the turn: the bell rings the
        // turn profit truly crossed the line, machine or no machine.
        Assert.Equal(new[] { "150", "bell1 rings." }, world.Run("profit = 150"));
        Assert.Equal(new[] { "Time passes." }, world.Run("z"));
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
        // ia from the lever (off): 0. ib fed back from o, and each
        // driven wire names its driver. o settles to whatever the last
        // tick computed; just assert the shape.
        var line = One(world, "look nand1");
        Assert.StartsWith("nand1, a nand: ia 0 from lever1.o, ib ", line);
    }

    [Fact]
    public void CopyingAMachineDuplicatesItUnwired()
    {
        var world = new World();
        world.Run("x = 20");
        world.Run("collapse x + 1 as m");
        Assert.Equal("21", One(world, "m.o"));
        Assert.Equal(new[] { "Made m2, 317 nands." }, world.Run("copy m as m2"));
        // The same circuit, the wires holding what the original's
        // held, and nothing linked.
        Assert.Equal("m2, a machine of 317 nands: ia 20, o 21.", One(world, "look m2"));
        Assert.Equal("Nothing links to m2.", One(world, "links to m2"));
        // Independent of the original: scrap m, rewire the copy, and
        // it computes on its own.
        world.Run("scrap m");
        world.Run("y = 4");
        world.Run("link y to m2.ia");
        Assert.Equal("5", One(world, "m2.o"));
    }

    [Fact]
    public void FusingAPipelineWeldsTheSeam()
    {
        var world = new World();
        world.Run("collapse + as p");
        world.Run("collapse + as q");
        world.Run("a = 5");
        world.Run("link a to p.ia");
        Assert.Equal(new[] { "Linked p.o to q.ia." }, world.Run("link p to q"));
        // The weld: p's ports come first, q's spliced ia is gone, and
        // the outside link from a follows.
        Assert.Equal(new[] { "Made r, 1142 nands." }, world.Run("fuse p with q as r"));
        Assert.Equal("a to r.ia.", One(world, "links to r"));
        world.Run("b = 7");
        world.Run("link b to r.ib");
        world.Run("c = 9");
        world.Run("link c to r.ic");
        world.Run("z");
        // Both terminals are kept: the seam's value at oa, the whole
        // sum at ob, settled in one tick rather than two.
        Assert.Equal("12", One(world, "r.oa"));
        Assert.Equal("21", One(world, "r.ob"));
        Assert.Equal("r, a machine of 1142 nands: ia 5 from a, ib 7 from b,"
            + " ic 9 from c, oa 12, ob 21.", One(world, "l r"));
    }

    [Fact]
    public void AnUnlinkedFuseIsAUnion()
    {
        var world = new World();
        world.Run("collapse 1 + 1 as m");
        world.Run("collapse 2 + 2 as k");
        // Literal-only collapses fold to constant emitters: 0 nands.
        Assert.Equal(new[] { "Made u, 0 nands." }, world.Run("fuse m with k as u"));
        world.Run("z");
        Assert.Equal("2", One(world, "u.oa"));
        Assert.Equal("4", One(world, "u.ob"));
    }

    [Fact]
    public void AFusedLoopIsMemory()
    {
        var world = new World();
        // The classic SR nand latch: x is Q, st and rt the active-low
        // set and reset levers (s alone is reserved by south).
        world.Run("make nand x");
        world.Run("make nand y");
        world.Run("make lever st");
        world.Run("make lever rt");
        world.Run("link st to x.ia");
        world.Run("link rt to y.ia");
        world.Run("link x to y.ib");
        world.Run("link y to x.ib");
        // Both levers off is both asserted; release reset, then set:
        // the latch lands set (Q = -1).
        world.Run("pull rt");
        world.Run("z");
        world.Run("z");
        world.Run("pull st");
        world.Run("z");
        world.Run("z");
        Assert.Equal("-1", One(world, "x.o"));
        Assert.Equal("0", One(world, "y.o"));
        // The weld carries the held bit, and the loop settles inside
        // the tick instead of across ticks.
        Assert.Equal(new[] { "Made latch, 128 nands." }, world.Run("fuse x with y as latch"));
        Assert.Equal("-1", One(world, "latch.oa"));
        world.Run("z");
        world.Run("z");
        Assert.Equal("-1", One(world, "latch.oa"));
        Assert.Equal("0", One(world, "latch.ob"));
        // Reset still works through the re-pointed lever.
        world.Run("pull rt");
        world.Run("z");
        Assert.Equal("0", One(world, "latch.oa"));
        Assert.Equal("-1", One(world, "latch.ob"));
        // Scaled, the latch is two: replica wires are numbered, the
        // levers follow onto replica 1, and both replicas hold the
        // reset state.
        Assert.Equal(new[] { "Scaled: 256 nands." }, world.Run("scale latch 2"));
        world.Run("z");
        Assert.Equal("0", One(world, "latch.oa1"));
        Assert.Equal("0", One(world, "latch.oa2"));
    }

    [Fact]
    public void FusedMemorySurvivesCopyAndTheDocument()
    {
        var world = new World();
        world.Run("make nand x");
        world.Run("make nand y");
        world.Run("make lever st");
        world.Run("make lever rt");
        world.Run("link st to x.ia");
        world.Run("link rt to y.ia");
        world.Run("link x to y.ib");
        world.Run("link y to x.ib");
        world.Run("pull rt");
        world.Run("z");
        world.Run("z");
        world.Run("pull st");
        world.Run("z");
        world.Run("z");
        world.Run("fuse x with y as latch");
        // A copy carries the memory.
        world.Run("copy latch as twin");
        Assert.Equal(new[] { "Time passes." }, world.Run("z"));
        Assert.Equal("-1", One(world, "twin.oa"));
        // And so does the file: a state-stripped latch would wobble or
        // hum from a cold start, so a quiet turn holding -1 is proof.
        var folder = Path.Combine(Path.GetTempPath(), "road-test-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, "latch.road");
        try
        {
            WorldStore.Save(world, path);
            var (loaded, warning, _) = WorldStore.Open(path);
            Assert.Null(warning);
            Assert.Equal(new[] { "Time passes." }, loaded.Run("z"));
            Assert.Equal("-1", One(loaded, "latch.oa"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void AFusedOscillatorHums()
    {
        var world = new World();
        // A ring of three inverters, welded in two steps.
        world.Run("make nand na");
        world.Run("make nand nb");
        world.Run("make nand nc");
        world.Run("link na to nb");
        world.Run("link nb to nc");
        world.Run("link nc to na");
        Assert.Equal(new[] { "Made m, 128 nands." }, world.Run("fuse na with nb as m"));
        // Closing the ring makes the loop internal: it can't settle,
        // and the hum starts on the same turn.
        Assert.Equal(new[] { "Made osc, 192 nands.", "osc hums." },
            world.Run("fuse m with nc as osc"));
        // Still churning, but the hum is spoken only when it changes.
        Assert.Equal(new[] { "Time passes." }, world.Run("z"));
        Assert.StartsWith("osc, a humming machine of 192 nands: oa ", One(world, "l osc"));
    }

    [Fact]
    public void ScalingReplicatesAMachine()
    {
        var world = new World();
        world.Run("x = 20");
        world.Run("collapse x + 1 as m");
        world.Run("link x to m.ia");
        Assert.Equal(new[] { "Scaled: 951 nands." }, world.Run("scale m 3"));
        // The original's link follows onto replica 1.
        Assert.Equal("x to m.ia1.", One(world, "links to m"));
        world.Run("z");
        Assert.Equal("21", One(world, "m.oa1"));
        // The other replicas hold the same sample and compute on
        // their own wires.
        Assert.Equal("21", One(world, "m.oa2"));
        world.Run("y = 4");
        world.Run("link y to m.ia3");
        Assert.Equal("5", One(world, "m.oa3"));
        Assert.Equal("21", One(world, "m.oa2"));
    }

    [Fact]
    public void ScaleRefusesTheUnscalable()
    {
        var world = new World();
        Assert.Equal("Scale what, and by how much?", One(world, "scale"));
        world.Run("collapse + as m");
        Assert.Equal("Scale what, and by how much?", One(world, "scale m"));
        Assert.Equal("Scale by at least 2.", One(world, "scale m 1"));
        Assert.Equal("That would be too much machine.", One(world, "scale m 90000"));
        world.Run("make nand");
        Assert.Equal("You can't scale that.", One(world, "scale nand1 4"));
        Assert.Equal("You don't know the word 'ghost'.", One(world, "scale ghost 4"));
        world.Run("transcend m");
        Assert.Equal("m isn't here.", One(world, "scale m 4"));
    }

    [Fact]
    public void MaskingIsWidth()
    {
        var world = new World();
        world.Run("x = 200");
        world.Run("y = 100");
        // The optimizer folds the masked-off carry chain away: an
        // 8-bit adder, against 571 for the full collapse +.
        Assert.Equal(new[] { "Made m, 67 nands, distilled from 1088." },
            world.Run("collapse (x + y) and 255 as m"));
        Assert.Equal("44", One(world, "m.o"));
    }

    [Fact]
    public void KnowReadsSimpleMachinesBack()
    {
        var world = new World();
        world.Run("x = 1");
        world.Run("y = 1");
        world.Run("collapse x nand y as m");
        Assert.Equal(new[] { "o = a nand b." }, world.Run("know m"));
        world.Run("collapse x xor y as m2");
        Assert.Equal(new[] { "o = a xor b." }, world.Run("know m2"));
        world.Run("collapse not x as m3");
        Assert.Equal(new[] { "o = not a." }, world.Run("know m3"));
        world.Run("collapse x and y or x as m4");
        Assert.Equal(new[] { "o = (a and b) or a." }, world.Run("know m4"));
        world.Run("collapse 1 + 1 as m5");
        Assert.Equal(new[] { "o = 2." }, world.Run("know m5"));
        // Arithmetic's bits don't rhyme; the honest answer.
        world.Run("collapse + as m6");
        Assert.Equal(new[] { "o is beyond knowing." }, world.Run("know m6"));
        Assert.Equal("Know what?", One(world, "know"));
        Assert.Equal("You can't know that.", One(world, "know x"));
        world.Run("make lever");
        Assert.Equal("You can't know that.", One(world, "know lever1"));
        Assert.Equal("You don't know the word 'ghost'.", One(world, "know ghost"));
    }

    [Fact]
    public void KnowReadsALatchAsItsOwnRecurrence()
    {
        var world = new World();
        world.Run("make nand x");
        world.Run("make nand y");
        world.Run("make lever st");
        world.Run("make lever rt");
        world.Run("link st to x.ia");
        world.Run("link rt to y.ia");
        world.Run("link x to y.ib");
        world.Run("link y to x.ib");
        world.Run("fuse x with y as latch");
        Assert.Equal(new[] { "oa = a nand ob.", "ob = b nand oa." },
            world.Run("know latch"));
    }

    [Fact]
    public void FuseRefusesTheUnweldable()
    {
        var world = new World();
        Assert.Equal("Fuse what with what?", One(world, "fuse"));
        world.Run("collapse 1 + 1 as m");
        Assert.Equal("Fuse what with what?", One(world, "fuse m"));
        Assert.Equal("You can't fuse something with itself.", One(world, "fuse m with m"));
        Assert.Equal("You don't know the word 'ghost'.", One(world, "fuse m with ghost"));
        world.Run("make lever");
        Assert.Equal("You can't fuse lever1.", One(world, "fuse m with lever1"));
        world.Run("x = 5");
        Assert.Equal("You can't fuse x.", One(world, "fuse m with x"));
        world.Run("collapse 2 + 2 as k");
        world.Run("transcend k");
        Assert.Equal("k isn't here.", One(world, "fuse m with k"));
    }

    [Fact]
    public void CopyTakesTheDefaultNameAndRefusesTheUncopyable()
    {
        var world = new World();
        Assert.Equal("Copy what?", One(world, "copy"));
        Assert.Equal("You don't know the word 'ghost'.", One(world, "copy ghost"));
        world.Run("x = 5");
        Assert.Equal("You can't copy that.", One(world, "copy x"));
        world.Run("make nand");
        Assert.Equal("You can't copy that.", One(world, "copy nand1"));
        world.Run("collapse 1 + 1 as m");
        Assert.Equal(new[] { "Made machine1, 0 nands." }, world.Run("copy m"));
        Assert.Equal("That name is taken.", One(world, "copy m as machine1"));
    }

    // ── Persistence ──

    [Fact]
    public void EverythingRoundTripsThroughTheDocument()
    {
        var world = new World();
        world.Run("dig north The Math Room");
        world.Run("describe A place for numbers.");
        world.Run("profit = 2.50");
        world.Run("motto = \"onward\"");
        world.Run("count = 0");
        world.Run("make lever");
        world.Run("make bell");
        world.Run("link lever1 to bell1");
        world.Run("collapse count + 1 as adder");
        world.Run("link count to adder");
        world.Run("collapse 1 + 1 as ghost");
        world.Run("transcend ghost");

        var copy = World.FromDoc(world.ToDoc());
        Assert.Equal(world.Ticks, copy.Ticks);
        Assert.Equal(world.Look(), copy.Look());
        Assert.Equal("2.50", One(copy, "profit"));
        Assert.Equal("onward", One(copy, "motto"));
        Assert.Equal("lever1.o to bell1.ia.", One(copy, "links from lever1"));
        // The bell still rings: links and wires survived.
        Assert.Equal(new[] { "On.", "bell1 rings." }, copy.Run("pull lever1"));
        // The machine still computes: the circuit was decoded, and its
        // input link is live.
        copy.Run("count = 41");
        copy.Run("z");
        Assert.Equal("42", One(copy, "adder.o"));
        // The transcended machine is still nowhere, still running.
        Assert.DoesNotContain(copy.Look(), line => line.Contains("ghost"));
        Assert.Equal("2", One(copy, "ghost.o"));
    }

    [Fact]
    public void SavingThroughTheDialogThenReopeningByArgument()
    {
        using (var ui = Ui())
        {
            // Start the Save dialog in the sandbox, never real Documents.
            ui.Shell.Settings.Replace("road",
                new RoadSettings { LastFolder = _sandbox.Root }, RoadJsonContext.Default.RoadSettings);
            var hosted = ui.Spawn(RoadProgram.ProgramName)!;
            Assert.Equal("Untitled, Road", hosted.Name);
            Enter(ui, "profit = 42");
            // A played untitled world wears the star.
            Assert.Equal("*Untitled, Road", hosted.Name);

            Assert.True(ui.Press("ctrl+s"));
            ui.Press("tab"); // pane -> name field
            ui.Type("fields");
            ui.Press("enter");
            ui.Expect("Saved fields", "console input blank");
            Assert.Equal("fields, Road", hosted.Name);
            Assert.True(File.Exists(_sandbox.Path("fields.road")));

            // Later turns autosave without ceremony.
            Enter(ui, "dig north The Math Room");
            Assert.Equal("fields, Road", hosted.Name);
        }

        using var revisit = Ui();
        var reopened = revisit.Spawn(RoadProgram.ProgramName, _sandbox.Path("fields.road"))!;
        Assert.Equal("fields, Road", reopened.Name);
        Enter(revisit, "profit");
        revisit.Expect("42");
        Enter(revisit, "north");
        revisit.Expect("The Math Room", "Obvious exits: south.");
    }

    [Fact]
    public void OpeningAWorldThroughTheDialog()
    {
        using var ui = Ui();
        ui.Shell.Settings.Replace("road",
            new RoadSettings { LastFolder = _sandbox.Root }, RoadJsonContext.Default.RoadSettings);
        var hosted = ui.Spawn(RoadProgram.ProgramName)!;

        var world = new World();
        world.Run("dig east The Vault");
        WorldStore.Save(world, _sandbox.Path("kept.road"));
        // Written behind the index's back, so tell it, as a program's
        // own save would.
        _sandbox.Index.ApplyCreate(_sandbox.Path("kept.road"), isDirectory: false);

        Assert.True(ui.Press("ctrl+o"));
        ui.Press("enter"); // kept.road is the sandbox's only entry
        Assert.Equal("kept, Road", hosted.Name);
        Enter(ui, "east");
        ui.Expect("The Vault", "Obvious exits: west.");
    }

    [Fact]
    public void ClosingAPlayedUntitledWorldAsksFirst()
    {
        using var ui = Start();
        var hosted = ui.Shell.Active!;
        Enter(ui, "z");

        Assert.True(ui.Press("ctrl+w"));
        ui.Expect("Untitled has unsaved changes. Save button");
        ui.Tick();
        Assert.False(hosted.IsClosed);

        ui.Press("tab"); // Save -> Don't Save
        ui.Press("enter");
        Assert.True(hosted.IsClosed);
    }

    [Fact]
    public void ACleanWorldClosesWithoutCeremony()
    {
        using var ui = Start();
        var hosted = ui.Shell.Active!;
        ui.Press("ctrl+w");
        ui.Tick();
        Assert.True(hosted.IsClosed);
    }

    [Fact]
    public void TheRoadExtensionIsTheDefault()
    {
        Assert.Equal(@"C:\x\fields.road", RoadProgram.DefaultRoadExtension(@"C:\x\fields"));
        Assert.Equal(@"C:\x\fields.zip", RoadProgram.DefaultRoadExtension(@"C:\x\fields.zip"));
    }

    [Fact]
    public void ACorruptWorldFileIsSetAsideNotClobbered()
    {
        var folder = Path.Combine(Path.GetTempPath(), "road-test-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, "world.json");
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(path, "not json at all {");
            var (world, warning, canSave) = WorldStore.Open(path);
            Assert.Equal("The world file couldn't be read; it was set aside, and this is a fresh one.",
                warning);
            Assert.True(canSave);
            Assert.Equal(0UL, world.Ticks);
            Assert.False(File.Exists(path));
            Assert.Single(Directory.GetFiles(folder, "world.json.bad-*"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void ANewerWorldFileIsLeftAloneAndNeverSavedOver()
    {
        var folder = Path.Combine(Path.GetTempPath(), "road-test-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, "world.json");
        try
        {
            Directory.CreateDirectory(folder);
            var futureWorld = "{\"Version\":99}";
            File.WriteAllText(path, futureWorld);
            var (_, warning, canSave) = WorldStore.Open(path);
            Assert.Equal("This world was written by a newer Road; nothing here will be saved.",
                warning);
            Assert.False(canSave);
            Assert.Equal(futureWorld, File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void AssigningAWireDrivesItEphemerally()
    {
        var world = new World();
        world.Run("collapse + as m");
        Assert.Equal(new[] { "5" }, world.Run("m.ia = 5"));
        Assert.Equal(new[] { "7" }, world.Run("m.ib = 3 + 4"));
        Assert.Equal("12", One(world, "m.o"));
        // Ephemeral: no link exists, and a real driver takes over.
        Assert.Equal("Nothing links to m.", One(world, "links to m"));
        world.Run("x = 9");
        world.Run("link x to m.ia");
        Assert.Equal("m.ia is driven by x.", One(world, "m.ia = 1"));
        Assert.Equal("You can't drive an output.", One(world, "m.o = 5"));
        // A sense hears a hand-written value the turn it lands.
        world.Run("make bell");
        Assert.Equal(new[] { "3", "bell1 rings." }, world.Run("bell1.ia = 3"));
        world.Run("v = 5");
        Assert.Equal("v has no wires.", One(world, "v.ia = 1"));
        Assert.Equal("A wire's name starts with i or o.", One(world, "m.qa = 1"));
    }

    [Fact]
    public void OrderArrangesSpeechAndListings()
    {
        var world = new World();
        world.Run("make gauge");
        world.Run("make gauge");
        world.Run("x = 1");
        world.Run("link x to gauge1");
        world.Run("link x to gauge2");
        Assert.Equal(new[] { "5", "gauge1: 5.", "gauge2: 5." }, world.Run("x = 5"));
        Assert.Equal(new[] { "Ordered." }, world.Run("order gauge2 before gauge1"));
        Assert.Equal(new[] { "9", "gauge2: 9.", "gauge1: 9." }, world.Run("x = 9"));
        Assert.Contains("You perceive gauge2 and gauge1 here.", world.Run("look"));
        Assert.Equal(new[] { "Ordered." }, world.Run("order gauge2 after gauge1"));
        Assert.Equal(new[] { "0", "gauge1: 0.", "gauge2: 0." }, world.Run("x = 0"));
        Assert.Equal("Order what, before or after what?", One(world, "order"));
        Assert.Equal("You can't order something against itself.",
            One(world, "order gauge1 before gauge1"));
        Assert.Equal("You can't order that.", One(world, "order x before gauge1"));
        Assert.Equal("You don't know the word 'ghost'.",
            One(world, "order ghost before gauge1"));
    }

    [Fact]
    public void AMachineRoundTripsThroughAFile()
    {
        var world = new World();
        world.Run("x = 1");
        world.Run("y = 1");
        world.Run("collapse x nand y as m");
        var (doc, refusal) = world.ExportMachine("m", "Export");
        Assert.Null(refusal);
        var folder = Path.Combine(Path.GetTempPath(), "road-test-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, "m.rm");
        try
        {
            MachineStore.Save(doc!, path);
            var (loaded, openRefusal) = MachineStore.Open(path);
            Assert.Null(openRefusal);
            var world2 = new World();
            Assert.Equal(new[] { "Imported m, 64 nands." }, world2.ImportMachine(loaded!));
            // The circuit, the wires, and nothing linked.
            Assert.Equal(new[] { "o = a nand b." }, world2.Run("know m"));
            Assert.Equal("1", One(world2, "m.ia"));
            Assert.Equal("Nothing links to m.", One(world2, "links to m"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void AnExportedLatchCarriesItsMemory()
    {
        var world = new World();
        world.Run("make nand x");
        world.Run("make nand y");
        world.Run("make lever st");
        world.Run("make lever rt");
        world.Run("link st to x.ia");
        world.Run("link rt to y.ia");
        world.Run("link x to y.ib");
        world.Run("link y to x.ib");
        world.Run("pull rt");
        world.Run("z");
        world.Run("z");
        world.Run("pull st");
        world.Run("z");
        world.Run("z");
        world.Run("fuse x with y as latch");
        var (doc, _) = world.ExportMachine("latch", "Export");
        var world2 = new World();
        world2.ImportMachine(doc!);
        // Held state crossed the file boundary: a quiet turn, still set.
        Assert.Equal(new[] { "Time passes." }, world2.Run("z"));
        Assert.Equal("-1", One(world2, "latch.oa"));
    }

    [Fact]
    public void TheShellVerbsAndTheShelfWork()
    {
        using var ui = Start();
        Enter(ui, "export");
        ui.Expect("Export what?");
        Enter(ui, "export ghost");
        ui.Expect("You don't know the word 'ghost'.");
        Enter(ui, "x = 1");
        ui.Drain();
        Enter(ui, "export x");
        ui.Expect("You can't export that.");
        Enter(ui, "y = 1");
        ui.Drain();
        Enter(ui, "collapse x nand y as m");
        ui.Drain();
        Enter(ui, "keep m as my gate");
        ui.Expect("Kept.");
        // The shelf: built-ins first, the kept one among them.
        Assert.True(ui.Press("alt+p"));
        ui.Expect("Presets list adder, 571 nands alt p");
        ui.Press("end");
        ui.Expect("my gate, 64 nands, saved");
        ui.Press("enter");
        ui.Expect("Imported my gate, 64 nands.");
        // A built-in refuses deletion; the kept one goes behind a
        // confirm.
        ui.Press("home");
        ui.Expect("adder, 571 nands");
        ui.Press("delete");
        ui.Expect("That one is built in.");
        ui.Press("end");
        ui.Expect("my gate, 64 nands, saved");
        ui.Press("delete");
        ui.Expect("Delete my gate? Delete button");
        ui.Press("enter");
        // The shelf refreshed before the dialog closed, so the focus
        // lands on a list already telling the truth.
        ui.Expect("Deleted.", "Presets list latch, 128 nands alt p");
    }

    [Fact]
    public void TheRecordedExchangeStillHolds()
    {
        using var ui = Start();
        ui.RunScenario(Path.Combine("scenarios", "road.srs"));
    }

    [Fact]
    public void ACircuitCarriesNamedOutputsThroughEncoding()
    {
        // One port, two named outputs: ia passed through, and inverted.
        var nodes = new List<MachineCircuit.Node>();
        var pass = new int[64];
        var inverted = new int[64];
        for (var bit = 0; bit < 64; bit++)
        {
            nodes.Add(new MachineCircuit.Node.Port(0, bit));
            pass[bit] = nodes.Count - 1;
        }
        for (var bit = 0; bit < 64; bit++)
        {
            nodes.Add(new MachineCircuit.Node.Gate(pass[bit], pass[bit]));
            inverted[bit] = nodes.Count - 1;
        }
        var circuit = new MachineCircuit(nodes,
            new[] { new OutputSpec("oa", pass), new OutputSpec("ob", inverted) },
            new[] { "ia" });
        var (pairs, outputs, ports) = circuit.Encode();
        var decoded = MachineCircuit.Decode(pairs, outputs, ports);
        Assert.Equal(new[] { 12L, ~12L }, decoded.Eval(new[] { 12L }));
        // Unchanged inputs still answer null: nothing can have moved.
        Assert.Null(decoded.Eval(new[] { 12L }));
    }

    [Fact]
    public void AVersionOneWorldsBareOutputStillOpens()
    {
        // A version 1 file spelled a machine's single output as the
        // bare Output array; it must keep opening, read as o. The
        // circuit here passes ia straight through.
        var pairs = new int[128];
        var output = new int[64];
        for (var bit = 0; bit < 64; bit++)
        {
            pairs[bit * 2] = -2;
            pairs[bit * 2 + 1] = bit;
            output[bit] = bit;
        }
        var json = "{\"Version\":1,\"Ticks\":0,\"Here\":0,"
            + "\"Rooms\":[{\"Name\":\"The Roadside\",\"Exits\":{}}],"
            + "\"Variables\":[],"
            + "\"Things\":[{\"Key\":\"m\",\"Display\":\"m\",\"Kind\":\"machine\",\"Home\":0,"
            + "\"Signals\":[{\"Name\":\"ia\",\"Value\":{\"K\":\"i\",\"V\":\"7\"}},"
            + "{\"Name\":\"o\",\"Value\":{\"K\":\"i\",\"V\":\"0\"}}],"
            + "\"Circuit\":{\"Nodes\":[" + string.Join(',', pairs) + "],"
            + "\"Output\":[" + string.Join(',', output) + "],"
            + "\"Ports\":[\"ia\"]}}],"
            + "\"Links\":[]}";
        var folder = Path.Combine(Path.GetTempPath(), "road-test-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, "world.road");
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(path, json);
            var (world, warning, canSave) = WorldStore.Open(path);
            Assert.Null(warning);
            Assert.True(canSave);
            world.Run("z");
            Assert.Equal(new[] { "7" }, world.Run("m.o"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
