using System.Diagnostics;
using System.Text.RegularExpressions;
using Lightspeed.Intfic;
using Xunit;
using Xunit.Abstractions;

namespace Lightspeed.Tests;

/// <summary>Completion in the game creator, on the real libraries.</summary>
[Collection(IntficTemplateTests.Compilers)]
public sealed class IntficCompletionTests(ITestOutputHelper output)
{
    private static readonly Completer Inform = new Inform6Language().Completer;
    private static readonly Completer Tads = new Tads3Language().Completer;

    /// <summary>What is offered at the "|" in a source.</summary>
    private static List<CompletionItem> At(Completer completer, string marked, TadsLibrary? library = null, params GameText[] others)
    {
        var at = marked.IndexOf('|');
        return completer.Complete(new([new("Source", null, marked.Remove(at, 1)), .. others], 0, at, null,
            completer == Tads ? TadsProject.New("Game", "Source", library) : null));
    }

    private static string? Said(List<CompletionItem> items, string name) => items.Find(i => i.Name == name)?.Value;

    private const string Game6 = "!% -v8\nConstant Story \"Cave\";\nInclude \"Parser\";\nInclude \"VerbLib\";\n"
        + "Class Room\n  with description \"Plain.\", echo 3,\n  has light;\n"
        + "Room Lab \"Lab\"\n  with n_to Pit, |\n  before [ i; Look: i = 1; ],\n  has light;\n"
        + "Object -> lamp \"lamp\" with name 'lamp';\n[ Initialise;\n  location = Lab;\n];\nInclude \"Grammar\";\n";

    [Fact]
    public void Inform6SaysWhatEachNameIsAndWhereItIsFrom()
    {
        var items = At(Inform, Game6);
        Assert.Equal("location, global variable in parser.h", Said(items, "location"));
        Assert.Equal("light, attribute in linklpa.h", Said(items, "light"));
        Assert.Equal("cant_go, property in linklpa.h", Said(items, "cant_go"));
        Assert.Equal("description, inherited property of Room", Said(items, "description"));
        Assert.Equal("echo, inherited property of Room", Said(items, "echo"));
        Assert.Equal("before, property of Lab", Said(items, "before"));
        Assert.Equal("Lab, Room object", Said(items, "Lab"));
        Assert.Equal("lamp, object", Said(items, "lamp"));
        Assert.Equal("Initialise, routine", Said(items, "Initialise"));
        Assert.Equal("Take, action in grammar.h", Said(items, "Take"));
        Assert.Equal("child, intrinsic function, takes object", Said(items, "child"));
        Assert.Equal("PlayerTo, routine in verblib.h, takes newplace, flag", Said(items, "PlayerTo"));
    }

    [Fact]
    public void Inform6PutsWhatFitsThePlaceFirst()
    {
        string What(string marked) => At(Inform, marked)[0].Value.Split(", ")[1].Split(" in ")[0];
        Assert.Equal("attribute", What(Game6.Replace("|", "").Replace("  has light;\nObject", "  has |light;\nObject")));
        Assert.Equal("attribute", What("Attribute lit;\n[ Main x; if (x has |) return; ];"));
        Assert.Equal("attribute", What("Attribute lit;\n[ Main x; give x ~|; ];"));
        Assert.Equal("local variable", What("[ Main x; |; ];"));
        Assert.Equal("local variable", What("[ Main x; |"));
        Assert.All(At(Inform, "Object lamp with size 3;\n[ Main; return lamp.|; ];"), i => Assert.Contains("property", i.Value));
        Assert.Equal("size, property of lamp", At(Inform, "Object lamp with size 3;\n[ Main; return lamp.|; ];")[0].Value);
        // PunyInform has headers of its own.
        Assert.Equal("reactive, attribute in globals.h", Said(At(Inform, "Include \"globals.h\";\nInclude \"puny.h\";\n|"), "reactive"));
    }

    private const string Game3 = "#include <adv3.h>\n#include <en_us.h>\n\nlab: Room 'Lab'\n\t\"Plain. \"\n;\n\n+ lamp: Flashlight, Heavy 'lamp' 'lamp'\n\tglow = 3\n\t|\n;\n\nfoo(a, b)\n{\n}\n";

    [Fact]
    public void TadsSaysWhatIsInheritedAndFromWhat()
    {
        var items = At(Tads, Game3);
        Assert.Equal("brightnessOn, inherited property of LightSource in objects.t", Said(items, "brightnessOn"));
        Assert.Equal("moveInto, inherited method of Thing in thing.t, takes newContainer", Said(items, "moveInto"));
        Assert.Equal("glow, property of lamp", Said(items, "glow"));
        Assert.Equal("Thing, class in thing.t", Said(items, "Thing"));
        Assert.Equal("lab, Room object", Said(items, "lab"));
        Assert.Equal("foo, function, takes a, b", Said(items, "foo"));
        Assert.Equal("gPlayerChar, macro in adv3.h", Said(items, "gPlayerChar"));
        Assert.Equal("Take, action in actions.t", Said(items, "Take"));
        Assert.Equal("north, direction property of Room in travel.t", Said(items, "north"));
        Assert.Equal("toString, intrinsic function in tadsgen.h, takes val, optional radix, optional isSigned", Said(items, "toString"));
        // The object's own and inherited ones are ahead of the others.
        Assert.Equal(0, items.Find(i => i.Name == "moveInto")!.Rank);
        Assert.True(items.Find(i => i.Name == "north")!.Rank > 0);
    }

    [Fact]
    public void TadsPutsWhatFitsThePlaceFirst()
    {
        const string Head = "#include <adv3.h>\n#include <en_us.h>\n\n";
        string First(string marked) => At(Tads, Head + marked)[0].Value;
        Assert.Contains(", class", First("lamp: |"));
        Assert.Contains(", class", First("class Lamp: Thing, |"));
        Assert.Contains(", action", First("lamp: Thing\n\tdobjFor(|"));
        Assert.Equal("action, part of an action handler", First("lamp: Thing\n\tdobjFor(Take)\n\t{\n\t\t|\n\t}\n;\n"));
        Assert.Equal("obj, local variable", First("lamp: Thing\n\thit(obj)\n\t{\n\t\t|"));
        Assert.Equal("n, local variable", First("main(args)\n{\n\tlocal n = 1;\n\t|\n}\n").Replace("args", "n"));
        var members = At(Tads, Head + "lamp: Thing\n;\nmain(args)\n{\n\tlamp.|\n}\n");
        Assert.All(members, i => Assert.Matches("property|method", i.Value));
        Assert.Equal(0, members.Find(i => i.Name == "moveInto")!.Rank);
        // What is above an object that has lost its end is left out of it.
        Assert.Equal("size, property of box", Said(At(Tads, Head + "lamp: Thing\n\thit() {\n\nbox: Thing\n\tsize = 3\n\t|\n;\n"), "size"));
    }

    [Fact]
    public void WhatTwoClassesShareIsLookedForAfterBoth()
    {
        var items = At(Tads, "class A: object x = 1 y = 1;\nclass B: A z = 1;\nclass C: A x = 2;\nthing: B, C\n\t|\n;\n", TadsLibrary.None);
        Assert.Equal("x, inherited property of C", Said(items, "x"));
        Assert.Equal("y, inherited property of A", Said(items, "y"));
        Assert.Equal("z, inherited property of B", Said(items, "z"));
    }

    [Fact]
    public void Adv3LiteAndOtherFilesAreReadToo()
    {
        var items = At(Tads, "#include <tads.h>\n#include <advlite.h>\n\nbooth: Booth 'booth'\n\t|\n;\n", TadsLibrary.Adv3Lite,
            new GameText("rooms.t", null, "lab: Room 'Lab'\n;\n"));
        Assert.Equal("contType, inherited property of Container in extras.t", Said(items, "contType"));
        Assert.Equal("lab, Room object in rooms.t", Said(items, "lab"));
        Assert.Equal("Take, action in actions.t", Said(items, "Take"));
    }

    [Theory]
    [InlineData("x = \"I |AM\"; ", true)]
    [InlineData("x = 3; // I|", true)]
    [InlineData("/* I| */ x", true)]
    [InlineData("\"The <<l|>> is\";", false)]
    [InlineData("\"The <<l>> i|s\";", true)]
    [InlineData("'a' |", false)]
    [InlineData("'a'|", false)]
    [InlineData("'a|", true)]
    public void AStringOrACommentIsText(string marked, bool text)
    {
        var at = marked.IndexOf('|');
        Assert.Equal(text, Tads.InText(marked.Remove(at, 1), at));
    }

    /// <summary>The definitions a plain search finds at the margin of the
    /// library, against what the parser made of the same files: a string
    /// or a brace taken wrongly loses all that comes after it.</summary>
    [Fact]
    public void NothingInTheLibrariesIsLost()
    {
        foreach (var (library, folder, include) in new[]
        {
            (TadsLibrary.Adv3, Path.Combine(TadsCompiler.LibraryFolder, "adv3"), "adv3.h"),
            (TadsLibrary.Adv3Lite, Path.Combine(TadsCompiler.UserLibraryFolder, "adv3Lite"), "advlite.h"),
        })
        {
            var known = At(Tads, $"#include <{include}>\n|", library).Select(i => i.Name).ToHashSet();
            var named = Directory.GetFiles(folder, "*.t").Where(f => Path.GetFileName(f) is not ("debug_dynfunc.t" or "browser.t" or "console.t" or "menuweb.t"))
                .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"^(?:class )?(\w+): \w+", RegexOptions.Multiline).Select(m => m.Groups[1].Value)).ToHashSet();
            Assert.InRange(named.Count, 300, 5000);
            Assert.Empty(named.Where(n => !n.Contains("__") && !known.Contains(n)));
        }
        var inform = At(Inform, Game6).Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var routines = new[] { "parser.h", "verblib.h", "english.h" }.SelectMany(f => Regex.Matches(File.ReadAllText(Path.Combine(GameCompiler.Library6For(""), f)),
            @"^\[ (\w+)[^\n]*;", RegexOptions.Multiline).Select(m => m.Groups[1].Value)).ToHashSet();
        Assert.InRange(routines.Count, 200, 2000);
        Assert.Empty(routines.Where(n => !n.Contains("__") && !inform.Contains(n)));
    }

    [Fact]
    public void ACallKnowsItsFirstParameterAndItsComment()
    {
        var items = At(Tads, Game3);
        CompletionItem Item(string name) => items.Find(i => i.Name == name)!;
        Assert.Equal("newContainer", Item("moveInto").Call!.Spoken);
        Assert.StartsWith("Move this object to a new container. ", Item("moveInto").About());
        Assert.EndsWith("containment trees, respectively.", Item("moveInto").About());
        Assert.Equal("a, b", Item("foo").Call!.Spoken);
        Assert.Null(Item("foo").About());
        Assert.Equal("val, optional radix, optional isSigned", Item("toString").Call!.Spoken);
        Assert.Equal("any number of values", Item("rand").Call!.Spoken);
        Assert.StartsWith("Select a random number or a random value. ", Item("rand").About());
        Assert.Contains("\nIf no arguments are supplied, ", Item("rand").Comment);
        Assert.Equal("val1, any number more", Item("max").Call!.Spoken);
        // A method that takes nothing is written as a property is.
        Assert.Null(Item("roomDarkDesc").Call);
        Assert.Null(Item("Thing").Call);
        Assert.All(At(Tads, "foo(a)\n{\n}\nlamp: object\n\tx = &|\n;\n", TadsLibrary.None), i => Assert.Null(i.Call));
        Assert.Empty(At(Tads, "foo()\n{\n}\nmain(args)\n{\n\t|\n}\n", TadsLibrary.None).Find(i => i.Name == "foo")!.Call!.Parameters);
        Assert.Equal("optional b = [1, 2], any number of rest", At(Tads, "foo(b = [1, 2], [rest])\n{\n}\nmain(args)\n{\n\t|\n}\n", TadsLibrary.None).Find(i => i.Name == "foo")!.Call!.Spoken);
        // The comment of a line before it is that line's.
        Assert.Null(At(Tads, "x: object\n\ta = 1 // one\n\tb(c) { }\n\t|\n;\n", TadsLibrary.None).Find(i => i.Name == "b")!.About());
        Assert.Equal("object", At(Inform, "[ Main x; |").Find(i => i.Name == "child")!.Call!.Spoken);
        // A property and a class have their comments too.
        Assert.Equal("Big.", At(Tads, "// Big.\nclass Box: object\n\t// How big.\n\tsize = 1\n\t|\n;\n", TadsLibrary.None).Find(i => i.Name == "Box")!.About());
        Assert.Equal("How big.", At(Tads, "// Big.\nclass Box: object\n\t// How big.\n\tsize = 1\n\t|\n;\n", TadsLibrary.None).Find(i => i.Name == "size")!.About());
        Assert.Equal("Turns left.", At(Inform, "! Turns left.\nGlobal turns;\n[ Main x; |").Find(i => i.Name == "turns")!.About());
        output.WriteLine(string.Join("\n", items.Where(i => i.About() is not null).Take(4000).Where((_, i) => i % 60 == 0).Select(i => $"{i.Name}: {i.About()}")));
    }

    private static CompletionRequest Request(Completer completer, string marked)
    {
        var at = marked.IndexOf('|');
        return new([new("Source", null, marked.Remove(at, 1))], 0, at, null, completer == Tads ? TadsProject.New("Game", "Source", TadsLibrary.None) : null);
    }

    [Theory]
    [InlineData("foo(|")]
    [InlineData("foo(b|;\n\tfoo(2);")]
    [InlineData("if (foo(|) { foo(1); }")]
    [InlineData("foo({x: x + |}")]
    [InlineData("for (local i = |0; i < 3; ++i) { foo(i); }")]
    [InlineData("for (local i = foo(|; i < 3; ++i) { foo(i); }")]
    [InlineData("foo(|function(x) { foo(x); }, 2);")]
    [InlineData("foo('a; b', | /* ; */ 2);")]
    public void AnOpenParenthesisHidesNothingBelowIt(string marked)
    {
        var items = At(Tads, "box: object\n\thit(who)\n\t{\n\t\t" + marked + "\n\t}\n\tsize = 3\n;\nbelow(a)\n{\n}\nlast: object\n;\n", TadsLibrary.None);
        Assert.Equal("size, property of box", Said(items, "size"));
        Assert.Equal("below, function, takes a", Said(items, "below"));
        Assert.Equal("last, object", Said(items, "last"));
        Assert.Equal("who, local variable", Said(items, "who"));
    }

    private const string Tads3 ="class Fuse: object\n\tconstruct(obj, prop, turns) { }\n\thit(who, how?) { }\n;\nclass Bomb: Fuse\n\thit(who, how?) { @ }\n;\nfoo(a, b?, [c])\n{\n}\nnone()\n{\n}\n";

    [Theory]
    [InlineData("foo(|)", "a")]
    [InlineData("foo(|", "a")]
    [InlineData("foo(1,|)", "optional b")]
    [InlineData("foo('x, (', [1, 2],|)", "any number of c")]
    [InlineData("foo(1, /* , */\n\t\t2,|)", "any number of c")]
    [InlineData("foo(1, 2, 3,|)", null)]
    [InlineData("foo([1,|])", null)]
    [InlineData("foo(foo(1, 2),|)", "optional b")]
    [InlineData("none(|)", null)]
    [InlineData("if (|)", null)]
    [InlineData("local a,|", null)]
    [InlineData("\"foo(|)\"", null)]
    [InlineData("\"It's <<foo(1,|)>>.\"", "optional b")]
    [InlineData("inherited(|)", "who")]
    [InlineData("new Bomb(|)", "obj")]
    [InlineData("new Nothing(|)", null)]
    [InlineData("self.hit(1,|)", "optional how")]
    public void ACallSaysWhatGoesNextInTads(string marked, string? said) =>
        Assert.Equal(said, Tads.Wanted(Request(Tads, Tads3.Replace("@", marked))));

    [Theory]
    [InlineData("Foo(|)", "a")]
    [InlineData("Foo(1,|)", "b")]
    [InlineData("random(|)", "range")]
    [InlineData("print (Foo) x,|", null)]
    [InlineData("lamp.hit(|)", "who")]
    [InlineData("lamp.size(|)", null)]
    [InlineData("while (|)", null)]
    public void ACallSaysWhatGoesNextInInform6(string marked, string? said) =>
        // Those that are given a value before they are read are not parameters.
        Assert.Equal(said, Inform.Wanted(Request(Inform,
            "[ Foo a b i j;\n  if (a == b) return;\n  for (i = 0 : i < 5 : i++) j = i;\n];\nObject lamp with size 3, hit [ who i; i = who; ];\n[ Main; " + marked + "; ];\n")));

    [Fact]
    public void F1ExplainsTheNameAndTheCallItIsIn()
    {
        string? Tell(string marked) => Tads.Explain(Request(Tads, "// Adds.\n//\n// Slowly.\nfoo(a, b?)\n{\n}\nlamp: object\n;\nmain(args)\n{\n\t" + marked + "\n}\n"));
        Assert.Equal("foo, function, takes a, optional b\nAdds.\nSlowly.", Tell("fo|o"));
        Assert.Equal("foo, function, takes a, optional b\nAdds.\nSlowly.", Tell("|foo"));
        Assert.Equal("foo, function, takes a, optional b\nNow at: optional b\nAdds.\nSlowly.", Tell("foo(1, [2, |])"));
        Assert.Equal("lamp, object\n\nfoo, function, takes a, optional b\nNow at: a\nAdds.\nSlowly.", Tell("foo(la|mp)"));
        // A local variable needs no explaining.
        Assert.Equal("foo, function, takes a, optional b\nNow at: a\nAdds.\nSlowly.", Tell("foo(args|)"));
        Assert.Equal("args, local variable", Tell("ar|gs = 1"));
        Assert.Null(Tell("return |"));
        Assert.Null(Tell("'foo|'"));
    }

    [Theory]
    // Ahead on the line, then behind, then the next line, then the last.
    [InlineData("| foo;", "foo")]
    [InlineData("lamp |  = foo;", "foo")]
    [InlineData("foo(args);  |", "foo")]
    [InlineData("foo;\n\t|\n\tlamp;", "lamp")]
    [InlineData("foo;\n\t|\n\n\tlamp;", "foo")]
    [InlineData("foo;\n\n\t|\n\n\tlamp;", null)]
    // Past words, strings, and comments, and out of them.
    [InlineData("return | 'foo' /* foo */ + lamp;", "lamp")]
    [InlineData("foo = 'the lamp i|s lit'; // lamp", "foo")]
    [InlineData("\"The lamp |is <<foo>>.\";", "foo")]
    [InlineData("nothng| + foo;", "foo")]
    // On a name it is about that, and a local variable is one.
    [InlineData("lam|p = foo;", "lamp")]
    [InlineData("ar|gs = foo;", "args")]
    public void F1FindsTheNearestThing(string marked, string? name) =>
        Assert.Equal(name, Tads.Nearest(Request(Tads, "foo(a)\n{\n}\nlamp: object\n;\nmain(args)\n{\n\n\t" + marked + "\n\n}\n"))?.Split(", ")[0]);

    [Fact]
    public void F1IsQuickWhereThereIsMuchToLookAt()
    {
        var line = string.Concat(Enumerable.Repeat("'Thing location Room lamp desc name' + 3 + ", 30)) + "3";
        var request = Request(Tads, Game3.Replace("|", "a = " + line + "\n\tb = |" + line + "\n\tc = " + line)) with { Makefile = TadsProject.New("Game", "Source", TadsLibrary.Adv3) };
        Tads.Nearest(request);
        var watch = Stopwatch.StartNew();
        Assert.StartsWith("b, property of lamp", Tads.Nearest(request));
        output.WriteLine($"{watch.ElapsedMilliseconds} ms");
        Assert.InRange(watch.ElapsedMilliseconds, 0, 1000);
    }

    private static List<string> Names(List<CompletionItem> items, params string[] of) => [.. items.Select(i => i.Name).Where(of.Contains)];

    [Fact]
    public void AnObjectsOwnPropertiesAreFirstAndLastWhereTheyAreGiven()
    {
        const string source = "class Base: object\n\tbb = 1\n;\nother: object\n\taa = 1\n;\nbox: Base\n\tzz = 1\n\t@\n;\naaa() { }\n";
        List<CompletionItem> In(string marked) => At(Tads, source.Replace("@", marked), TadsLibrary.None);
        // Bare in code, after a full stop, and where one is being named.
        Assert.Equal(["zz", "bb", "aaa", "aa"], Names(In("hit() { | }"), "zz", "bb", "aa", "aaa"));
        Assert.Equal(["zz", "bb", "aa"], Names(In("hit() { self.| }"), "zz", "bb", "aa"));
        Assert.Equal(["bb", "aa", "zz"], Names(In("|"), "zz", "bb", "aa"));
        // One with no name has its own too, and not those of another.
        var unnamed = At(Tads, "+ object\n\taa = 1\n;\n+ object\n\tzz = 1\n\thit() { self.| }\n;\n", TadsLibrary.None);
        Assert.Equal(["zz", "aa"], Names(unnamed, "zz", "aa"));
        Assert.Equal("zz, property of an unnamed object", Said(unnamed, "zz"));
        Assert.Equal(["Zz", "Aa"], Names(At(Inform, "Object with Aa 1;\nObject with Zz 1, hit [; self.|; ];"), "Zz", "Aa"));
        // A class that is changed still has all its properties to give.
        Assert.Equal(0, At(Tads, Game3.Replace("\t|\n", "") + "modify Thing\n\t|\n;\n").Find(i => i.Name == "desc")!.Rank);
    }

    [Theory]
    [InlineData("x = object: Base { @ }")]
    [InlineData("x =\n\t\tobject: Base\n\t\t{\n\t\t\t@\n\t\t}")]
    [InlineData("x: Base { @ }")]
    [InlineData("x = [1, object: Base { @ }]")]
    [InlineData("hit(a) { local b = object: Base { @ }; foo(b); }")]
    [InlineData("hit(a) { foo(object: Base { @ }); }")]
    [InlineData("dobjFor(Take) { action() { foo(object: Base { @ }); } }")]
    public void AnInlineObjectIsAnObject(string inline)
    {
        List<CompletionItem> In(string marked) => At(Tads, "class Base: object\n\tbb = 1\n;\nbox: object\n\taa = 1\n\t"
            + inline.Replace("@", "zz = 1; " + marked) + "\n\tcc = 1\n;\nfoo(a) { }\n", TadsLibrary.None);
        var items = In("yy() { self.| }");
        Assert.Equal("zz, property of an unnamed Base", Said(items, "zz"));
        Assert.Equal(0, items.Find(i => i.Name == "zz")!.Rank);
        Assert.Equal("bb, inherited property of Base", Said(items, "bb"));
        Assert.Equal("aa, property of box", Said(items, "aa"));
        Assert.Equal(1, items.Find(i => i.Name == "aa")!.Rank);
        Assert.Equal("cc, property of box", Said(items, "cc"));
        Assert.Equal(0, In("yy() { lexicalParent.| }").Find(i => i.Name == "cc")!.Rank);
        // Where a property is named, what it has is before what it lacks.
        Assert.Equal(["bb", "aa"], Names(In("|"), "aa", "bb"));
    }

    [Fact]
    public void TheObjectActedOnIsTheOneThatSaysWhatHappens()
    {
        var items = At(Tads, "box: object\n\tzz = 1\n\tdobjFor(Take) { action() { gDobj.|; } }\n;\n", TadsLibrary.None);
        Assert.Equal(0, items.Find(i => i.Name == "zz")!.Rank);
    }

    [Fact]
    public void AnInform6ObjectsAttributesSayWhatSuitsIt()
    {
        const string head = "Include \"Parser\";\nInclude \"VerbLib\";\nClass Chest has container lockable;\n";
        int Rank(string marked, string name) => At(Inform, head + marked).Find(i => i.Name == name)!.Rank;
        Assert.Equal(0, Rank("Object box with | has container;", "capacity"));
        Assert.Equal(1, Rank("Object box with | has container;", "door_to"));
        Assert.Equal(1, Rank("Object box with | has ~container;", "capacity"));
        Assert.Equal(0, Rank("Chest box with |;", "with_key"));
        Assert.Equal(0, Rank("Object lab with n_to 0, |;", "s_to"));
        Assert.Equal(1, Rank("Object lab with number 0, |;", "s_to"));
        // Given already, it is after all that could be.
        Assert.Equal(2, Rank("Object box with capacity 3, | has container;", "capacity"));
        Assert.Equal(0, Rank("Object box with capacity 3; [ Main; if (box provides |) ; ];", "capacity"));
    }

    [Fact]
    public void WhatTheLibrarySetsMostIsOfferedFirst()
    {
        var items = At(Tads, Game3).FindAll(i => i.Kind == SymbolKind.Member && i.Name.StartsWith("des", StringComparison.Ordinal));
        output.WriteLine(string.Join(", ", items.Select(i => i.Name)));
        Assert.Equal("desc", items[0].Name);
    }

    [Fact]
    public void AHalfTypedNameIsNotOffered()
    {
        static List<CompletionItem> Offer(Completer completer, string marked)
        {
            var at = marked.IndexOf('|');
            return completer.Offer(new([new("Source", null, marked.Remove(at, 1))], 0, at, null, completer == Tads ? TadsProject.New("Game", "Source", TadsLibrary.None) : null));
        }
        // What is being named is new, unless it is a property.
        Assert.Empty(Offer(Inform, "Object lam|;\nObject lamp;"));
        var properties = Offer(Inform, "Object lamp with siz|;\nObject box with size 3;");
        Assert.Contains(properties, i => i.Name == "size");
        Assert.DoesNotContain(properties, i => i.Name == "siz");
        // Named elsewhere, it is a name.
        Assert.Contains(Offer(Inform, "Object box with siz|;\nObject lamp with siz 3;"), i => i.Name == "siz");
        Assert.Empty(Offer(Tads, "x = 'lam|'"));
    }

    [Fact]
    public void ItIsQuick()
    {
        At(Tads, Game3);
        var watch = Stopwatch.StartNew();
        var count = At(Tads, Game3).Count;
        output.WriteLine($"{count} names in {watch.ElapsedMilliseconds} ms");
        Assert.InRange(watch.ElapsedMilliseconds, 0, 500);
    }
}

internal static class CompletionItemExtensions
{
    /// <summary>The first paragraph of its comment.</summary>
    public static string? About(this CompletionItem item) => item.Comment?.Split('\n')[0];
}
