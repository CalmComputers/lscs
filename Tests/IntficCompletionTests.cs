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
        Assert.Equal("child, intrinsic function", Said(items, "child"));
        Assert.Equal("PlayerTo, routine in verblib.h, takes newplace flag", Said(items, "PlayerTo"));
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
        Assert.Equal("toString, intrinsic function in tadsgen.h, takes val, radix?, isSigned?", Said(items, "toString"));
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
        Assert.Equal(new Call("newContainer"), Item("moveInto").Call);
        Assert.StartsWith("Move this object to a new container. ", Item("moveInto").About);
        Assert.EndsWith("containment trees, respectively.", Item("moveInto").About);
        Assert.Equal(new Call("a"), Item("foo").Call);
        Assert.Null(Item("foo").About);
        Assert.Equal(new Call("val"), Item("toString").Call);
        // A method that takes nothing is written as a property is.
        Assert.Null(Item("roomDarkDesc").Call);
        Assert.Null(Item("Thing").Call);
        Assert.All(At(Tads, "foo(a)\n{\n}\nlamp: object\n\tx = &|\n;\n", TadsLibrary.None), i => Assert.Null(i.Call));
        Assert.Equal(new Call(null), At(Tads, "foo()\n{\n}\nmain(args)\n{\n\t|\n}\n", TadsLibrary.None).Find(i => i.Name == "foo")!.Call);
        // The comment of a line before it is that line's.
        Assert.Null(At(Tads, "x: object\n\ta = 1 // one\n\tb(c) { }\n\t|\n;\n", TadsLibrary.None).Find(i => i.Name == "b")!.About);
        Assert.Equal(new Call(""), At(Inform, "[ Main x; |").Find(i => i.Name == "child")!.Call);
        output.WriteLine(string.Join("\n", items.Where(i => i.About is not null).Take(4000).Where((_, i) => i % 60 == 0).Select(i => $"{i.Name}: {i.About}")));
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
