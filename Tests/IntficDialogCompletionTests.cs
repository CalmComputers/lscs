using Lightspeed.Core;
using Lightspeed.Files;
using Lightspeed.Intfic;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>Completion in Dialog: objects, variables and predicates, on
/// the real library.</summary>
[Collection(IntficTemplateTests.Compilers)]
public sealed class IntficDialogCompletionTests
{
    private static readonly Completer Dialog = new DialogLanguage().Completer;

    private static readonly GameText Library = new("stdlib.dg", null,
        File.ReadAllText(Path.Combine(DialogProject.Dialog.Tools, DialogProject.Dialog.Library)));

    private static List<CompletionItem> At(string marked)
    {
        var at = marked.IndexOf('|');
        return Dialog.Complete(new([new("game.dg", null, marked.Remove(at, 1)), Library], 0, at, null, null));
    }

    private static string? Said(List<CompletionItem> items, string name) => items.Find(i => i.Name == name)?.Value;

    /// <summary>The one predicate of a name, put in at the "|", with what
    /// is then selected between brackets.</summary>
    private static string Put(string marked, string name)
    {
        var at = marked.IndexOf('|');
        var line = marked.Remove(at, 1);
        var item = Assert.Single(At("($Obj has been bitten)\n\t(fail)\n\n" + marked), i => i.Name == name);
        var put = Dialog.Insert(item, line, Dialog.Target(line, at).Start, at);
        var text = line[..put.From] + put.Text + line[put.To..];
        return text.Insert(put.SelectTo, "]").Insert(put.SelectFrom, "[");
    }

    private const string Game = "#gala\n(name *)\tgala apple\n(apple *)\n\n%% Whether it has a bite out.\n($Obj has been bitten)\n\t(fail)\n\n(descr *(apple $Fruit))\n\t|\n";

    [Fact]
    public void ObjectsVariablesAndPredicatesAreEachWantedInTheirOwnPlace()
    {
        var objects = At(Game.Replace("|", "(#|"));
        Assert.Equal("#gala, object, gala apple", Said(objects, "#gala"));
        Assert.Equal("#in, object in stdlib.dg", Said(objects, "#in"));
        Assert.All(objects, i => Assert.StartsWith("#", i.Name));

        Assert.Equal(["$Fruit"], At(Game.Replace("|", "($|")).Select(i => i.Name));

        var predicates = At(Game.Replace("|", "(|"));
        Assert.Equal("($Obj has been bitten), predicate", Said(predicates, "($Obj has been bitten)"));
        Assert.Equal("($Obj is closed), predicate in stdlib.dg", Said(predicates, "($Obj is closed)"));
        Assert.Equal("($Obj is open), predicate in stdlib.dg", Said(predicates, "($Obj is open)"));
        Assert.Equal("(par), intrinsic", Said(predicates, "(par)"));
        // The game's own come first.
        Assert.True(predicates.FindIndex(i => i.Name == "($Obj has been bitten)") < predicates.FindIndex(i => i.Name == "($Obj is closed)"));
        Assert.Equal("Whether it has a bite out.", predicates.Find(i => i.Name == "($Obj has been bitten)")!.About());
    }

    private const string House = "#attic\n(room *)\n\n#hall\n(room *)\n\n#apple\n(item *)\n(* is #in #hall)\n\n#bowl\n(item *)\n(supporter *)\n(* is #on #table)\n\n"
        + "#shelf\n(supporter *)\n\n#table\n(supporter *)\n(* is #in #hall)\n\n";

    /// <summary>What goes in the same place elsewhere comes first, and what
    /// has a trait of it. The library names no objects in these, but the
    /// relations.</summary>
    [Theory]
    [InlineData("#pear\n(* is #in #|", "#attic #hall")]
    [InlineData("#pear\n(* is #on #|)", "#bowl #shelf #table")]
    [InlineData("(foo)\n\t(now) (#| is #in #attic)", "#apple #bowl #shelf #table")]
    public void ObjectsThatMakeSenseComeFirst(string marked, string first)
    {
        var objects = At(House + marked);
        Assert.Equal(first, string.Join(' ', objects.Where(i => i.Rank == 0 && !i.Value!.Contains("stdlib")).Select(i => i.Name)));
        // Nothing is left out.
        Assert.Contains(objects, i => i.Name == "#apple");
        Assert.Contains(objects, i => i.Name == "#north" && i.Rank == 1);
    }

    [Theory]
    [InlineData("(foo)\n\t(#|")]
    [InlineData("(foo)\n\t(wibble #|)")]
    public void WhereNothingIsKnownObjectsAreByName(string marked) => Assert.All(At(House + marked), i => Assert.Equal(0, i.Rank));

    [Fact]
    public void WhatIsBeingWrittenIsNotAName()
    {
        Assert.Null(Said(At("(#gal|"), "#gal"));
        Assert.Null(Said(At("(foo $Ba|"), "$Ba"));
        Assert.Null(Said(At("(wibble the|)"), "(wibble the)"));
    }

    [Theory]
    [InlineData("\t(bitt|", "\t([$Obj] has been bitten)")]
    [InlineData("\t(#gala has be|", "\t(#gala has been bitten)[]")]
    [InlineData("\t($X has been|) x", "\t($X has been bitten)[] x")]
    public void APredicateGoesInWholeAroundItsArguments(string marked, string expected) =>
        Assert.Equal(expected, Put(marked, "($Obj has been bitten)"));

    [Fact]
    public void APlaceAfterAnArgumentIsSelected() =>
        Assert.Equal("(from #hall go [$Dir] to room $Obj)", Put("(from #hall go|", "(from $Room go $Dir to room $Obj)"));

    [Theory]
    [InlineData("(glob|", "(global variable ($))", "(global variable ([$]))")]
    [InlineData("(interf|)", "(interface ($))", "(interface ([$]))")]
    [InlineData("(gener|", "(generate $Count ($))", "(generate [$Count] ($))")]
    [InlineData("(generate 5|", "(generate $Count ($))", "(generate 5 ([$]))")]
    [InlineData("(style|", "(style class @name)", "(style class @[name])")]
    [InlineData("(remov|", "(removable word endings)", "(removable word endings)[]")]
    public void ADeclarationIsAnIntrinsicOfferedOnlyAtTheMargin(string marked, string name, string expected)
    {
        Assert.Equal(name + ", intrinsic", Said(At(marked), name));
        Assert.Equal(expected, Put(marked, name));
        Assert.Null(Said(At("(foo)\n\t" + marked), name));
        Assert.Null(Said(At("(foo " + marked), name));
    }

    [Theory]
    [InlineData("Some te|", true)]
    [InlineData("%% (is|", true)]
    [InlineData("(par) Some te|", true)]
    [InlineData("\\(not a que|", true)]
    [InlineData("(is|", false)]
    [InlineData("The #ga|", false)]
    [InlineData("You see $Ob|", false)]
    public void ProseIsText(string marked, bool text)
    {
        var at = marked.IndexOf('|');
        Assert.Equal(text, Dialog.InText(marked.Remove(at, 1), at));
    }

    [Theory]
    [InlineData("\t(#gala has be|en bitten)", "($Obj has been bitten), predicate\nWhether it has a bite out.")]
    [InlineData("\t(#gala has been bitten|", "($Obj has been bitten), predicate\nWhether it has a bite out.")]
    [InlineData("\t(#ga|la has been bitten)", "#gala, object, gala apple")]
    [InlineData("\t($Fr|uit has been bitten)", "($Obj has been bitten), predicate\nNow at: $Obj\nWhether it has a bite out.")]
    [InlineData("\t|(par)", "(par), intrinsic")]
    [InlineData("\tSome te|xt", null)]
    [InlineData("\t%% (par|)", null)]
    [InlineData("\t(nonsen|se)", null)]
    public void F1ExplainsAPredicateOrAnObject(string marked, string? said)
    {
        var text = Game.Replace("\t|", marked);
        var at = text.IndexOf('|');
        Assert.Equal(said, Dialog.Explain(new([new("game.dg", null, text.Remove(at, 1)), Library], 0, at, null, null)));
    }

    // ── As it is typed ──

    private sealed class Story : IStoryProcess
    {
        public bool TryRead(out StoryEvent? item) { item = null; return false; }
        public void Send(string json) { }
        public void Dispose() { }
    }

    [Fact]
    public void PredicatesAndObjectsAreOfferedAsTheyAreTyped()
    {
        using var sandbox = new IndexSandbox();
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (_, _) => throw new Exception("No MUD here"), _ => new Story()));
        ui.Shell.Settings.Get("intfic", IntficJson.Default.IntficSettings).Autocomplete = true;
        var path = sandbox.Path("apple.dg");
        File.WriteAllText(path, "#gala\n(apple *)\n\n($Obj has been bitten)\n\t(fail)\n\n(program entry point)\n\t\n");
        ui.Spawn("Intfic", path);
        var source = (SourceBox)ui.Shell.Active!.App.FocusedWidget!;
        source.CursorPosition = source.Text.Length - 1;
        ui.Press("ctrl+shift+space"); ui.Expect("Lock");

        ui.Type("(bitt"); ui.Spoken(); ui.Press("tab"); ui.Expect("$Obj, inside autoparen");
        ui.Type("#ga"); ui.Press("tab");
        Assert.EndsWith("\t(#gala has been bitten)\n", source.Text);
        // All its words typed, Tab still closes it, as the shorter of two.
        ui.Press("end"); ui.Type(" (par"); ui.Press("tab"); ui.Expect("after autoparen");
        Assert.EndsWith("\t(#gala has been bitten) (par)\n", source.Text);
    }
}
