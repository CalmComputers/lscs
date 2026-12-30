using System.Text.Json;
using Lightspeed.Core;
using Lightspeed.Files;
using Lightspeed.Intfic;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The key lock in Intfic: Tab in the sources and the console,
/// and the names offered while typing.</summary>
[Collection(IntficTemplateTests.Compilers)]
public sealed class IntficLockTests
{
    private sealed class Story : IStoryProcess
    {
        public Queue<StoryEvent> Events { get; } = new();
        public List<string> Sent { get; } = new();
        public bool TryRead(out StoryEvent? item) => Events.TryDequeue(out item);
        public void Send(string json)
        {
            if (JsonDocument.Parse(json).RootElement.TryGetProperty("value", out var value)) Sent.Add(value.GetString()!);
        }
        public void Dispose() { }

        public void Turn(int gen, string wants) => Events.Enqueue(new StoryEvent.Output($$"""
            {"type":"update","gen":{{gen}},"windows":[{"id":1,"type":"buffer","rock":0}],
            "content":[{"id":1,"text":[{"content":[{"style":"normal","text":"Turn {{gen}}."}]}]}],
            "input":[{"id":1,"gen":{{gen}},"type":"{{wants}}","maxlen":256}]}
            """));
    }

    private sealed class Bench : IDisposable
    {
        public IndexSandbox Sandbox { get; } = new();
        public Story Story { get; } = new();
        public ShellTestUi Ui { get; }

        public Bench() => Ui = new ShellTestUi(IntficProgram.Create(Sandbox.Index, (_, _) => throw new Exception("No MUD here"), _ => Story));

        public SourceBox Source => (SourceBox)Ui.Shell.Active!.App.FocusedWidget!;
        public (int, int) At => Source.LineColumnAt(Source.CursorPosition);

        /// <summary>A source open and locked, with the cursor at the "|".</summary>
        public ShellTestUi Open(string name, string marked, bool autocomplete = true)
        {
            var at = marked.IndexOf('|');
            var text = marked.Remove(at, 1);
            var path = Sandbox.Path(name);
            if (name.EndsWith(".inform", StringComparison.Ordinal)) InformProject.Write(path, text);
            else File.WriteAllText(path, text);
            Ui.Shell.Settings.Get("intfic", IntficJson.Default.IntficSettings).Autocomplete = autocomplete;
            Ui.Spawn("Intfic", path);
            Source.CursorPosition = at;
            Ui.Press("ctrl+shift+space"); Ui.Expect("Lock");
            return Ui;
        }

        public void Dispose() { Ui.Dispose(); Sandbox.Dispose(); }
    }

    private const string Parser6 = "Include \"Parser\";\n";

    // ── Tab ──

    [Fact]
    public void TabIndentsWhileTheKeysAreLocked()
    {
        using var bench = new Bench();
        var ui = bench.Open("Cave.inform", "Before:\n|say 1;\n");
        ui.Press("tab"); ui.Expect("1 tab");
        Assert.Equal((1, 1), bench.At);
        ui.Press("tab"); ui.Expect("2 tabs");
        ui.Press("shift+tab"); ui.Press("shift+tab"); ui.Expect("No tabs");
        ui.Press("shift+tab"); ui.Expect("No tabs");
        Assert.Equal("Before:\nsay 1;\n", bench.Source.Text);
        ui.Press("ctrl+shift+space"); ui.Expect("Release");
        ui.Press("tab"); ui.Expect("console input blank");
    }

    [Fact]
    public void TabInsideALineGoesOnToANewOneAndLeavesItWhole()
    {
        using var bench = new Bench();
        var ui = bench.Open("Cave.inform", "Before:\n\tif s|o:\nAfter.");
        ui.Host.Verbosity.Indent = IndentReading.SpeechAndTones;
        ui.Press("tab"); ui.Expect("new line", "2 tabs");
        Assert.Equal(new Indentation(2, IndentUnit.Tab), bench.Source.HeardIndent);
        ui.Type("stop.");
        Assert.Equal("Before:\n\tif so:\n\t\tstop.\nAfter.", bench.Source.Text);
        ui.Press("left"); ui.Press("shift+tab"); ui.Expect("new line", "1 tab");
        ui.Type("x"); ui.Press("shift+tab"); ui.Expect("x new line", "No tabs");
        // With none to take off, it is only a new line.
        ui.Type("y"); ui.Press("shift+tab"); ui.Expect("y new line");
        Assert.Equal("Before:\n\tif so:\n\t\tstop.\n\tx\ny\n\nAfter.", bench.Source.Text);
    }

    [Fact]
    public void TabInAnInform7TableIsATab()
    {
        using var bench = new Bench();
        var ui = bench.Open("Cave.inform", "Table of Fish\nname|\n\"cod\"\n\nBefore:");
        ui.Press("tab"); ui.Expect("name tab");
        ui.Type("size");
        Assert.Equal("Table of Fish\nname\tsize\n\"cod\"\n\nBefore:", bench.Source.Text);
        ui.Press("ctrl+end"); ui.Press("tab"); ui.Expect("new line", "1 tab");
    }

    [Fact]
    public void ASourceInSpacesIsIndentedInItsOwn()
    {
        using var bench = new Bench();
        var ui = bench.Open("a.inf", "[ Main;\n  if (x) {\n    y();\n  }\n];\n|z();");
        ui.Press("tab"); ui.Expect("2 spaces");
        ui.Press("ctrl+]"); ui.Expect("4 spaces");
        ui.Press("end"); ui.Press("tab"); ui.Expect("new line", "6 spaces");
        ui.Press("ctrl+["); ui.Expect("4 spaces");
        Assert.EndsWith("\n    z();\n    ", bench.Source.Text);
    }

    [Fact]
    public void SeveralLinesAreIndentedAsOneEdit()
    {
        using var bench = new Bench();
        const string text = "a\n\n\tb\nc";
        var ui = bench.Open("Cave.inform", "|" + text);
        ui.Press("shift+down"); ui.Press("shift+down"); ui.Press("shift+down");
        Assert.Equal((0, 6), bench.Source.Selection);
        ui.Press("tab"); ui.Expect("1 tab");
        Assert.Equal("\ta\n\n\t\tb\nc", bench.Source.Text);
        Assert.Equal((0, 8), bench.Source.Selection);
        ui.Press("shift+tab"); ui.Expect("No tabs");
        Assert.Equal(text, bench.Source.Text);
        Assert.Equal((0, 6), bench.Source.Selection);
        ui.Press("tab"); ui.Press("ctrl+z");
        Assert.Equal(text, bench.Source.Text);
    }

    [Fact]
    public void InTheConsoleTabStaysAndGoesToAStoryThatWantsAKey()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        var path = bench.Sandbox.Path("a.z5");
        File.WriteAllText(path, "");
        ui.Spawn("Intfic", path);
        ui.Wait(1);
        bench.Story.Turn(1, "line"); ui.Wait(50);
        var input = ui.Shell.Active!.App.FocusedWidget;
        ui.Press("ctrl+shift+space"); ui.Expect("Lock");
        ui.Press("tab"); ui.ExpectNoSpeech();
        ui.Press("shift+tab"); ui.ExpectNoSpeech();
        Assert.Same(input, ui.Shell.Active!.App.FocusedWidget);
        ui.Type("look"); ui.Press("enter");
        // The lock and the story's own hold on the keys are two things.
        bench.Story.Turn(2, "char"); ui.Wait(50);
        ui.Press("tab"); ui.Wait(1);
        Assert.Equal(["look", "tab"], bench.Story.Sent);
        bench.Story.Turn(3, "char"); ui.Wait(50);
        ui.Press("ctrl+shift+space"); ui.Expect("Release");
        ui.Press("a"); ui.Wait(1);
        Assert.Equal(["look", "tab", "a"], bench.Story.Sent);
        bench.Story.Turn(4, "char"); ui.Wait(50);
        ui.Press("tab");
        Assert.NotSame(input, ui.Shell.Active!.App.FocusedWidget);
    }

    [Fact]
    public void TheSourceAndTheConsoleHaveALockEach()
    {
        using var bench = new Bench();
        var ui = bench.Open("Cave.inform", "|say 1;");
        var source = bench.Source;
        // The source is locked and the console is not: Tab leaves it.
        ui.Press("alt+i"); ui.Expect("console input blank");
        var input = ui.Shell.Active!.App.FocusedWidget;
        ui.Press("tab");
        Assert.NotSame(input, ui.Shell.Active!.App.FocusedWidget);
        ui.Press("alt+i"); ui.Expect("input blank");
        ui.Press("ctrl+shift+space"); ui.Expect("Lock");
        ui.Press("tab"); ui.ExpectNoSpeech();
        // Releasing the source leaves the console locked.
        ui.Press("alt+s");
        ui.Press("tab"); ui.Expect("1 tab");
        ui.Press("ctrl+shift+space"); ui.Expect("Release");
        Assert.Same(source, ui.Shell.Active!.App.FocusedWidget);
        ui.Press("tab"); ui.Expect("console input blank");
        ui.Press("tab"); ui.ExpectNoSpeech();
        Assert.Same(input, ui.Shell.Active!.App.FocusedWidget);
        // From the palette too, it is the lock of the box that was left.
        void Palette() { ui.Press("ctrl+shift+p"); ui.Type("Lock Keys"); ui.Press("enter"); }
        ui.Press("alt+s");
        Palette(); ui.Expect("Lock", "Source edit multi line \tsay 1; with help");
        ui.Press("tab"); ui.Expect("2 tabs");
        ui.Press("alt+i");
        Palette(); ui.Expect("Release", "input blank");
        ui.Press("tab");
        Assert.NotSame(input, ui.Shell.Active!.App.FocusedWidget);
    }

    // ── Names ──

    [Fact]
    public void NamesAreOfferedAsTheyAreTyped()
    {
        using var bench = new Bench();
        var ui = bench.Open("a.inf", Parser6 + "Global wibble;\nGlobal wibbling;\n[ Main;\n|\n];\n");
        ui.Type("w"); ui.Expect("w");
        ui.Type("i"); ui.Expect("i");
        ui.Type("b"); ui.Expect("b", "ble");
        ui.Type("b"); ui.Expect("b", "le");
        ui.Press("down"); ui.Expect("wibbling, global variable");
        ui.Press("down"); ui.Expect("bottom, wibbling, global variable");
        ui.Press("up"); ui.Expect("wibble, global variable");
        ui.Press("up"); ui.Expect("top, wibble, global variable");
        ui.Press("down"); ui.Press("tab"); ui.Expect("wibbling");
        Assert.Contains("[ Main;\nwibbling\n", bench.Source.Text);
        // One undo gives back what was typed.
        ui.Press("ctrl+z");
        Assert.Contains("[ Main;\nwibb\n", bench.Source.Text);
    }

    [Fact]
    public void AWholeNameGivesTheArrowsBackAndMoreOfItTakesThem()
    {
        using var bench = new Bench();
        var ui = bench.Open("a.inf", Parser6 + "Global wibble;\nGlobal wibbles;\n[ Main;\n|\n];\n");
        ui.Type("wibb"); ui.Type("l"); ui.Expect("l", "e");
        ui.Type("e"); ui.Expect("e");
        ui.Press("backspace"); ui.Expect("e", "e");
        ui.Type("e");
        ui.Press("down"); ui.Expect("];");
        ui.Press("up"); ui.Expect("wibble");
        ui.Press("backspace"); ui.Expect("e");
        ui.Type("e"); ui.Type("x"); ui.Expect("x");
        // Enter is a new line whatever is offered.
        ui.Press("backspace"); ui.Press("backspace"); ui.Expect("e", "e");
        ui.Press("enter"); ui.Expect("wibbl new line");
    }

    [Fact]
    public void EscapeIsForTheRestOfTheLine()
    {
        using var bench = new Bench();
        var ui = bench.Open("a.inf", Parser6 + "Global wibble;\n[ Main;\n|\n];\n");
        ui.Type("wi"); ui.Type("b"); ui.Expect("b", "ble");
        ui.Press("escape"); ui.ExpectNoSpeech();
        ui.Type("b"); ui.Expect("b");
        ui.Type(" wi"); ui.Type("b"); ui.Expect("b");
        ui.Press("down"); ui.Press("up"); ui.Press("end");
        ui.Type(" wi"); ui.Type("b"); ui.Expect("b", "ble");
    }

    [Fact]
    public void NothingIsOfferedWhereItWouldBeWrong()
    {
        using var bench = new Bench();
        var ui = bench.Open("a.inf", Parser6 + "Global wibble;\nObject |;\n[ Main;\n\n];\n");
        // A new name, and then the same letters in a string, a comment,
        // the middle of a word, and a number.
        ui.Type("wi"); ui.Type("b"); ui.Expect("b");
        ui.Press("down"); ui.Press("down");
        ui.Type("\"wi"); ui.Type("b"); ui.Expect("b");
        ui.Type("\" ! wi"); ui.Type("b"); ui.Expect("b");
        ui.Press("home"); ui.Press("enter"); ui.Press("up");
        ui.Type("xble"); ui.Press("home"); ui.Press("delete");
        ui.Type("wi"); ui.Type("b"); ui.Expect("b");
        ui.Press("end"); ui.Type(" 10"); ui.Type("0"); ui.Expect("0");
        // Nor when it is off, nor without the lock.
        ui.Press("ctrl+shift+space"); ui.Type(" wi"); ui.Type("b"); ui.Expect("b");
        ui.Press("ctrl+shift+space");
        ui.Shell.Settings.Get("intfic", IntficJson.Default.IntficSettings).Autocomplete = false;
        ui.Type(" wi"); ui.Type("b"); ui.Expect("b");
    }

    [Fact]
    public void ACallGetsItsParenthesesAndSaysWhatItTakes()
    {
        using var bench = new Bench();
        var ui = bench.Open("a.inf", Parser6
            + "! Weighs a thing, and\n! all that is in it.\n!\n! Slowly.\n[ WeighAll thing i;\n];\n\n[ WeighNone;\n];\n[ Main;\n|\n];\n");
        ui.Type("weigh"); ui.Type("a"); ui.Expect("a", "ll");
        ui.Press("tab"); ui.Expect("WeighAll, thing, Weighs a thing, and all that is in it.");
        ui.Type("x"); ui.Type(")"); ui.Expect("x right paren");
        ui.Type("; weighn"); ui.Press("tab"); ui.Expect("WeighNone");
        ui.Type(";");
        Assert.Contains("[ Main;\nWeighAll(x); WeighNone();\n", bench.Source.Text);
        // As a value it is its name.
        ui.Type(" print (weighn"); ui.Press("tab");
        ui.Type(") x;");
        Assert.Contains(" print (WeighNone) x;\n", bench.Source.Text);
    }

    [Fact]
    public void TheListGoesWithTheFocus()
    {
        using var bench = new Bench();
        var ui = bench.Open("a.inf", Parser6 + "Global wibble;\n[ Main;\n|\n];\n");
        ui.Type("wib");
        ui.Press("alt+o"); ui.Press("alt+s");
        ui.Press("down"); ui.Expect("];");
    }
}
