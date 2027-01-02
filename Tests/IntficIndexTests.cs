using Lightspeed.Core;
using Lightspeed.Intfic;
using Lightspeed.Testing;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The index of an Inform 7 game, on the real compiler: what is
/// in its tree, and going from there to the source.</summary>
[Collection(IntficTemplateTests.Compilers)]
public sealed class IntficIndexTests : IDisposable
{
    private readonly IndexSandbox _sandbox = new();
    private readonly string _home = InformExtension.Home;
    private readonly GameCompiler _compiler;
    private readonly ShellTestUi _ui;

    public IntficIndexTests()
    {
        InformExtension.Home = _sandbox.Path("Inform");
        _compiler = new GameCompiler(_sandbox.Path("data"));
        _ui = new ShellTestUi(IntficProgram.Create(_sandbox.Index, (_, _) => throw new Exception("No MUD here"), null, _ => _compiler));
    }

    public void Dispose()
    {
        InformExtension.Home = _home;
        _ui.Dispose();
        _sandbox.Dispose();
    }

    private const string Cave = """
        "Cave" by Viv Test

        A lamp is a kind of device. A lamp has a number called oil.

        Indoors is a region. The Hall is a room in Indoors. "A grand hall." The torch is a lamp in the Hall. The wick is part of the torch.

        The Kitchen is north of the Hall. It is in Indoors. The table is a supporter in the Kitchen. The pan is on the table.

        The iron door is a door. It is east of the Kitchen and west of the Yard.

        Bob is a man in the Kitchen. He wears a hat. He carries a spoon.

        The sky is a backdrop. It is everywhere. The coin is a thing.

        Polishing is an action applying to one thing. Understand "polish [something]" or "shine [something]" as polishing.

        Check polishing the pan: say "Too hot." instead.

        Report polishing (this is the gleaming rule): say "Shiny." (A).

        Instead of taking the pan during Dinner, say "Hot!"

        Dinner is a scene. Dinner begins when the player is in the Kitchen. Dinner ends when the pan is off-stage. When Dinner begins, say "Gong!"

        Dessert is a scene. Dessert begins when Dinner ends.

        A mood is a kind of value. The moods are glad and sad.

        Before printing the name of the pan, say "hot ".
        """;

    private string Game(string source)
    {
        InformProject.Write(_sandbox.Path("Cave.inform"), source.ReplaceLineEndings("\n"));
        return _sandbox.Path("Cave.inform");
    }

    private GameIndex Compiled(string source)
    {
        var project = Game(source);
        var build = Path.Combine(project, "Build");
        var result = _compiler.Build(new BuildRequest(project, new GameSettings(), build), CancellationToken.None);
        Assert.Equal((null, 0), (result.Failure, result.Problems.Count));
        return GameIndex.Load(BuildRequest.IndexIn(build))!;
    }

    /// <summary>A node and all in it, each level a tab further in, with
    /// the line of the story it goes to.</summary>
    private static string Outline(IndexNode node, int depth = 0) =>
        new string('\t', depth) + node.Value + (node.At is { } at && InformProject.IsSource(at.File) ? $" @{at.Line}" : "")
        + "\n" + string.Concat(node.Children.Select(c => Outline(c, depth + 1)));

    private static IndexNode Find(IEnumerable<IndexNode> nodes, params string[] way)
    {
        IndexNode? node = null;
        foreach (var text in way) node = (node?.Children ?? nodes).First(n => n.Value == text);
        return node!;
    }

    private static void Same(string expected, IndexNode node) =>
        Assert.Equal(expected.ReplaceLineEndings("\n").Replace("    ", "\t") + "\n", Outline(node));

    [Fact]
    public void AllOfAGameIsInItsTree()
    {
        var roots = Compiled(Cave).Roots;
        Assert.Equal(["World", "Actions", "Rules", "Kinds", "Scenes"], roots.Select(r => r.Value));
        Same("""
            World
                Indoors, region @5
                    Hall, start @5
                        north to Kitchen @7
                        yourself, person
                            Properties
                                proper-named; undescribed
                                description: "As good-looking as ever."
                        torch, lamp @5
                            wick, part @5
                        Properties
                            description: "A grand hall."
                    Kitchen @7
                        south to Hall @7
                        east to Yard, through iron door @9
                        iron door, door @9
                        table, supporter @7
                            pan @7
                        Bob, man @11
                            hat, worn @11
                                Properties
                                    portable; wearable
                            spoon @11
                                Properties
                                    portable
                            Properties
                                proper-named
                    Properties
                        proper-named
                Yard @9
                    west to Kitchen, through iron door @9
                    iron door, door @9
                Everywhere
                    sky, backdrop @13
                Nowhere
                    coin @13
            """, roots[0]);

        // The game's own actions are first, and one of the library's has
        // what the game adds to it.
        Same("""
            polishing @15
                polish [something] @15
                shine [something] @15
                Check
                    polishing the pan: say "Too hot."; ... @17
                Report
                    gleaming rule @19
                        A: "Shiny." @19
            """, roots[1].Children[0]);
        var taking = Find(roots, "Actions", "Standard Rules", "Standard actions concerning the actor's possessions", "taking");
        Assert.Equal(["take [things]", "get [things]", "pick up [things]", "pick [things] up", "Instead", "Check", "Carry out", "Report"],
            taking.Children.Take(8).Select(n => n.Value));
        Same("Instead\n    taking the pan during Dinner: say \"Hot!\" @21", taking.Children[4]);
        Assert.Equal("can't take yourself rule", taking.Children[5].Children[0].Value);

        // The rulebooks the game adds to are first too.
        Same("Instead\n    taking the pan during Dinner: say \"Hot!\" @21", roots[2].Children[0]);
        Assert.Equal("the pan: say \"hot \"", Find(roots, "Rules", "Activities").Children[0].Children[0].Children[0].Value);

        Assert.Equal(["room", "thing", "direction", "region", "abstract object", "mood"], roots[3].Children.Take(6).Select(n => n.Value));
        Same("mood @27\n    glad @27\n    sad @27", roots[3].Children[5]);
        Same("lamp @3\n    torch @5\n    Properties\n        Can have oil (number) @3", Find(roots, "Kinds", "thing", "device", "lamp"));

        Same("""
            Scenes
                Dessert @25
                    Begins when Dinner ends @25
                    Never ends
                Dinner @23
                    Begins when the player is in the Kitchen @23
                    When it begins
                        say "Gong!" @23
                    Ends when the pan is off-stage @23
            """, roots[4]);
    }

    /// <summary>The Standard Rules are several files, which Inform reads
    /// as one.</summary>
    [Fact]
    public void ALineOfTheLibraryIsTheRealOne()
    {
        var taking = Find(Compiled("The Hall is a room.").Roots, "Actions", "Standard Rules", "Standard actions concerning the actor's possessions", "taking");
        Assert.Equal("Actions.w", Path.GetFileName(taking.At!.Value.File));
        Assert.StartsWith("Taking is an action", File.ReadLines(taking.At.Value.File).ElementAt(taking.At.Value.Line - 1));
    }

    [Fact]
    public void AStoryWithNoWorldHasAnIndex()
    {
        var project = Game("To begin: say \"Hello.\"\n");
        var build = Path.Combine(project, "Build");
        var result = _compiler.Build(new BuildRequest(project, new GameSettings { Basic = true }, build), CancellationToken.None);
        Assert.Equal((null, 0), (result.Failure, result.Problems.Count));
        Assert.Equal(["Rules", "Kinds"], GameIndex.Load(BuildRequest.IndexIn(build))!.Roots.Select(r => r.Value));
    }

    private void Run(string heard)
    {
        _ui.Press("f5");
        _ui.UntilHeard(s => s.Contains(heard), "the game", timeoutMs: 30000);
        _ui.Spoken();
    }

    [Fact]
    public void ItGoesToTheSourceAndBack()
    {
        _ui.Spawn("Intfic", Game(Cave));
        _ui.Expect("Cave, Intfic", "story.ni edit multi line \"Cave\" by Viv Test with help");
        _ui.Press("ctrl+d"); _ui.Expect("There is no index until your game has compiled. F5 compiles it.");
        Run("A grand hall.");
        _ui.Press("ctrl+d"); _ui.Expect("Popped up index and debug tools");
        _ui.Press("alt+d"); _ui.Expect("Index tree view World (4) with help");
        _ui.Press("right"); _ui.Expect("Indoors, region (3)");
        _ui.Type("tab"); _ui.Expect("table, supporter (1)");
        _ui.Press("enter"); _ui.Expect("story.ni edit multi line The Kitchen is north of the Hall. It is in Indoors. The table is a supporter in the Kitchen. The pan is on the table. with help");

        // The lines have moved since, and it is still the same one.
        _ui.Press("ctrl+home"); _ui.Press("enter"); _ui.Press("enter"); _ui.Spoken();
        _ui.Press("alt+d"); _ui.Expect("Index tree view table, supporter (1) with help");
        _ui.Press("right"); _ui.Expect("pan");
        _ui.Press("enter"); _ui.Expect("story.ni edit multi line The Kitchen is north of the Hall. It is in Indoors. The table is a supporter in the Kitchen. The pan is on the table. with help");

        // The library's rules open to be read, and Escape comes back.
        _ui.Press("alt+d"); _ui.Spoken();
        _ui.Type("can't take scenery"); _ui.Spoken();
        _ui.Press("enter"); _ui.Expect("Actions edit read only multi line Check an actor taking (this is the can't take scenery rule):");
        _ui.Press("escape"); _ui.Expect("Index tree view can't take scenery rule (1) with help");
        _ui.Press("right"); _ui.Expect("A: \"[regarding the noun][They're] hardly portable.\"");

        _ui.Press("ctrl+d");
        Assert.Contains("Packed away index and debug tools", _ui.Spoken());
    }

    [Fact]
    public void AZMachineGameHasTheInformationChangerAfterIt()
    {
        var project = Game(Cave);
        InformProject.WriteSettings(project, InformProject.ReadSettings(project) with { Glulx = false });
        _ui.Spawn("Intfic", project);
        _ui.Spoken();
        _ui.Press("alt+c"); _ui.Expect("Press F5 to start your game first.");
        Run("A grand hall.");
        _ui.Press("ctrl+d"); _ui.Expect("Popped up index and debug tools");
        _ui.Press("alt+d"); _ui.Expect("Index tree view World (4) with help");
        _ui.Press("tab");
        _ui.UntilHeard(s => s.Contains("memory, ") && s.Contains(" of 512 KB, "), "the Information Changer");
        _ui.Press("ctrl+d");
        Assert.Contains("Packed away index and debug tools", _ui.Spoken());
    }

    /// <summary>They are in the debug file of Inform 6, or for a variable, in a
    /// comment that Inform 7 writes. A new version of either could change that.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheInformationChangerHasTheNamesInTheSource(bool glulx)
    {
        var project = Game("""
            "Cave"

            The Hall is a room. "A grand hall." The brass lantern is in the Hall. The brass lantern has a number called oil level. The oil level of the brass lantern is 7.
            The secret number is a number that varies. The secret number is 42. The motto is a text that varies. The motto is "Onward".

            """);
        InformProject.WriteSettings(project, InformProject.ReadSettings(project) with { Glulx = glulx });
        _ui.Spawn("Intfic", project);
        _ui.Spoken();
        Run("A grand hall.");
        _ui.Press("alt+c");
        _ui.UntilHeard(s => s.Contains("memory, "), "the Information Changer");
        Find("motto", "motto, \"Onward\"");
        Find("secret", "secret number, 42");
        Find("brass", "brass lantern, object ");
        _ui.Press("right");
        Find("oil", "oil level, 7");
        Find("memory", "memory, ");
        _ui.Press("right");
        Find("inform's heap", "Inform's heap, ");

        void Find(string typed, string heard)
        {
            _ui.Wait(1100); // or it is more of what was typed before
            _ui.Type(typed);
            _ui.UntilHeard(s => s.StartsWith(heard), heard);
            _ui.Spoken();
        }
    }

    [Fact]
    public void AnotherBuildKeepsThePlace()
    {
        _ui.Spawn("Intfic", Game("\"Cave\"\n\nThe Hall is a room. \"A grand hall.\" The torch is in the Hall. The lid is in the Hall.\n"));
        Run("A grand hall.");
        _ui.Press("alt+d"); _ui.Expect("Index tree view World (1) with help");
        _ui.Type("torch"); _ui.Spoken();
        _ui.Press("alt+s"); _ui.Press("ctrl+end");
        _ui.Type("The torch is lit. The torch is a device. The mug is in the Hall."); _ui.Spoken();
        Run("A grand hall.");
        _ui.Press("alt+d"); _ui.Expect("Index tree view torch, device (1) with help");
    }

    /// <summary>It is there from the last time, before anything is
    /// compiled.</summary>
    [Fact]
    public void TheIndexIsKept()
    {
        Compiled("\"Cave\"\n\nThe Hall is a room.\n");
        _ui.Spawn("Intfic", _sandbox.Path("Cave.inform"));
        _ui.Spoken();
        _ui.Press("alt+d"); _ui.Expect("Index tree view World (1) with help");
    }

    /// <summary>What comes with Intfic for a game that isn't compiled yet is
    /// what the compiler that comes with it says. When this fails, run
    /// native\build-standard-index.ps1.</summary>
    [Theory]
    [InlineData(false, "The Hall is a room.")]
    [InlineData(true, "To begin: say \"x\".")]
    public void AnUncompiledGameHasInformsOwnNames(bool basic, string source)
    {
        var project = Game($"\"Cave\"\n\n{source}\n");
        var build = Path.Combine(project, "Build");
        var result = _compiler.Build(new BuildRequest(project, new GameSettings { Basic = basic }, build), CancellationToken.None);
        Assert.Equal((null, 0), (result.Failure, result.Problems.Count));
        var standard = GameIndex.Standard(basic)!;
        Assert.Equal(GameIndex.Load(BuildRequest.IndexIn(build))!.Items.Where(i => i.Rank > 0).Select(i => i.Value), standard.Items.Select(i => i.Value));
        Assert.All(standard.Files, f => Assert.True(f.Contains(@":\Internal\Extensions\") || f.EndsWith(@":\story.ni"), f));
    }

    [Fact]
    public void InformsPhrasesAreOfferedBeforeABuild()
    {
        _ui.Spawn("Intfic", Game("\"Cave\"\n\nThe Hall is a room. The glory is a number that varies.\n\n"));
        _ui.Spoken();
        Assert.StartsWith("list decrease (a stored value) by (value), phrase 1 of ", Listed("After jumping: decrea"));
        Assert.StartsWith("list glory, variable, number 1 of ", Listed("After jumping: now the glo"));
        // The room it was made with is nobody's.
        Assert.DoesNotContain("Standard Place", Listed("In the standard"));
        // It is not the game's own index.
        _ui.Press("ctrl+d"); _ui.Expect("There is no index until your game has compiled. F5 compiles it.");
    }

    /// <summary>What Shift+Space lists for some words at the end of the
    /// source, which are then taken out again.</summary>
    private string Listed(string typed)
    {
        _ui.Press("ctrl+end"); _ui.Type(typed); _ui.Spoken();
        _ui.Press("shift+space");
        var said = string.Join(" ", _ui.Spoken());
        _ui.Press("escape");
        foreach (var _ in typed) _ui.Press("backspace");
        _ui.Spoken();
        return said;
    }

    /// <summary>A name that is changed in the source is not offered as it
    /// was, even when the game was closed since; the build is still what
    /// knows of names that no sentence gives.</summary>
    [Fact]
    public void ARenamedThingLosesItsOldName()
    {
        const string first = "\"Cave\"\n\nThe Hall is a room. \"A grand hall.\" The zinc pot is a container in the Hall. Bob is a man in the Hall. A zither is a kind of thing. A zither is part of every person.\n\n";
        var project = Game(first);
        _ui.Spawn("Intfic", project);
        // A name is one before anything is compiled.
        _ui.Expect("Cave, Intfic", "story.ni edit multi line \"Cave\" with help");
        Assert.Equal("list zinc pot, container 1 of 1 filter zinc", Listed("On the zinc"));
        Assert.Equal("No names match bob's", Listed("On bob's"));
        Run("A grand hall.");
        _ui.Press("alt+s"); _ui.Spoken();
        Assert.Equal("list zinc pot, container 1 of 1 filter zinc", Listed("On the zinc"));
        Assert.Equal("list Bob's zither, zither 1 of 1 filter bob's", Listed("On bob's"));

        InformProject.Write(project, first.Replace("zinc pot is a container", "tin pot is a supporter"));
        _ui.Spawn("Intfic", project); _ui.Spoken();
        Assert.Equal("No names match zinc", Listed("On the zinc"));
        Assert.StartsWith("list tin pot, supporter 1 of ", Listed("On the tin"));
        Assert.Equal("list Bob's zither, zither 1 of 1 filter bob's", Listed("On bob's"));
    }

    [Fact]
    public void AnExtensionHasOne()
    {
        var path = _sandbox.Path("Lamps.i7x");
        File.WriteAllText(path, "Version 1 of Lamps by Viv Test begins here.\n\nA lamp is a kind of device.\n\nLamps ends here.\n\n---- DOCUMENTATION ----\n\nExample: * Hall - A lamp in a hall.\n\n\t*: \"Hall\"\n\n\tInclude Lamps by Viv Test.\n\n\tThe Hall is a room. \"A grand hall.\"\n\tThe torch is a lamp in the Hall.\n");
        _ui.Spawn("Intfic", path);
        Run("A grand hall.");
        _ui.Press("alt+d"); _ui.Spoken();
        _ui.Type("torch"); _ui.Expect("torch, lamp");
        _ui.Press("enter");
        Assert.Contains(_ui.Spoken(), s => s.Contains("The torch is a lamp in the Hall."));
        _ui.Press("alt+d"); _ui.Spoken();
        _ui.Type("lamp"); _ui.Spoken();
        _ui.Press("enter");
        Assert.Contains(_ui.Spoken(), s => s.Contains("A lamp is a kind of device."));
    }
}
