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
    public void TabIndentsTheLineFromAnywhereInIt()
    {
        using var bench = new Bench();
        var ui = bench.Open("Cave.inform", "Before:\n\tif s|o:\nAfter.");
        ui.Host.Verbosity.Indent = IndentReading.SpeechAndTones;
        ui.Press("tab"); ui.Expect("2 tabs");
        Assert.Equal(new Indentation(2, IndentUnit.Tab), bench.Source.HeardIndent);
        Assert.Equal((1, 6), bench.At);
        ui.Press("shift+tab"); ui.Press("shift+tab"); ui.Expect("No tabs");
        Assert.Equal("Before:\nif so:\nAfter.", bench.Source.Text);
    }

    // ── Enter ──

    [Fact]
    public void ShiftEnterIndentsAsEnterAtTheEndOfTheLineWould()
    {
        using var bench = new Bench();
        var ui = bench.Open("Cave.inform", "Before:\n\tif s|o:\nAfter.");
        ui.Press("shift+enter"); ui.Expect("new line", "2 tabs");
        Assert.Equal((2, 2), bench.At);
        ui.Type("stop."); ui.Press("left"); ui.Press("shift+enter"); ui.Expect("new line");
        Assert.Equal("Before:\n\tif so:\n\t\tstop.\n\t\t\nAfter.", bench.Source.Text);
        // On a line of only its indentation, it ends the paragraph.
        ui.Press("shift+enter"); ui.Expect("new line", "No tabs");
        Assert.Equal("Before:\n\tif so:\n\t\tstop.\n\n\nAfter.", bench.Source.Text);
        Assert.Equal((4, 0), bench.At);
        ui.Press("ctrl+z");
        Assert.Equal("Before:\n\tif so:\n\t\tstop.\n\t\t\nAfter.", bench.Source.Text);
    }

    [Fact]
    public void ShiftEnterGoesBackAfterWhatEndsABlock()
    {
        using var bench = new Bench();
        var ui = bench.Open("Cave.inf", "[ Main;\n\tprint \"Hi\";\n];\nObject Lamp \"lamp\"\n\twith name 'lamp',\n\thas li|ght;\n");
        ui.Press("shift+enter"); ui.Expect("new line", "No tabs");
        Assert.EndsWith("\thas light;\n\n", bench.Source.Text);
    }

    [Fact]
    public void ShiftEnterKeepsTheIndentWhenIndentingIsOff()
    {
        using var bench = new Bench();
        var ui = bench.Open("Cave.inform", "Before:\n\tif s|o:\nAfter.");
        ui.Shell.Settings.Get("intfic", IntficJson.Default.IntficSettings).AutoIndent = false;
        ui.Press("shift+enter"); ui.Expect("new line");
        Assert.Equal((2, 1), bench.At);
        ui.Type("x"); ui.Press("shift+enter"); ui.Expect("x new line");
        Assert.Equal("Before:\n\tif so:\n\tx\n\t\nAfter.", bench.Source.Text);
        ui.Press("ctrl+z");
        Assert.Equal("Before:\n\tif so:\n\tx\nAfter.", bench.Source.Text);
        // Without the lock too.
        ui.Press("ctrl+shift+space");
        ui.Press("home"); ui.Press("shift+enter");
        Assert.Equal("Before:\n\tif so:\n\tx\n\t\nAfter.", bench.Source.Text);
    }

    [Fact]
    public void EnterAndShiftEnterCanBeSwapped()
    {
        using var bench = new Bench();
        var ui = bench.Open("Cave.inform", "say| 1;\nAfter.");
        ui.Press("ctrl+shift+enter"); ui.Expect("Alternate newline mode");
        Assert.True(ui.Shell.Settings.Get("intfic", IntficJson.Default.IntficSettings).AlternateNewline);
        ui.Press("enter");
        Assert.Equal("say 1;\n\nAfter.", bench.Source.Text);
        ui.Press("up"); ui.Press("end"); ui.Press("left"); ui.Press("shift+enter");
        Assert.Equal("say 1\n;\n\nAfter.", bench.Source.Text);
        // A new instance has it too.
        ui.Press("ctrl+s");
        ui.Spawn("Intfic", bench.Sandbox.Path("Cave.inform"));
        bench.Source.CursorPosition = 1;
        ui.Press("enter");
        Assert.StartsWith("say 1\n\n;", bench.Source.Text);
        ui.Press("ctrl+shift+enter"); ui.Expect("Normal newline mode");
        ui.Press("enter");
        Assert.StartsWith("say 1\n\n\n;", bench.Source.Text);
    }

    [Fact]
    public void TabInAnInform7TableIsATab()
    {
        using var bench = new Bench();
        var ui = bench.Open("Cave.inform", "Table of Fish\nname|\n\"cod\"\n\nBefore:");
        ui.Press("tab"); ui.Expect("name tab");
        ui.Type("size");
        Assert.Equal("Table of Fish\nname\tsize\n\"cod\"\n\nBefore:", bench.Source.Text);
        ui.Press("ctrl+end"); ui.Press("tab"); ui.Expect("1 tab");
    }

    [Fact]
    public void ASourceInSpacesIsIndentedInItsOwn()
    {
        using var bench = new Bench();
        var ui = bench.Open("a.inf", "[ Main;\n  if (x) {\n    y();\n  }\n];\n|z();");
        ui.Press("tab"); ui.Expect("2 spaces");
        ui.Press("ctrl+]"); ui.Expect("4 spaces");
        ui.Press("end"); ui.Press("tab"); ui.Expect("6 spaces");
        ui.Press("ctrl+["); ui.Expect("4 spaces");
        Assert.EndsWith("\n    z();", bench.Source.Text);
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
        Palette(); ui.Expect("Lock", "story.ni edit multi line \tsay 1; with help");
        ui.Press("tab"); ui.Expect("2 tabs");
        ui.Press("alt+i");
        Palette(); ui.Expect("Release", "input blank");
        ui.Press("tab");
        Assert.NotSame(input, ui.Shell.Active!.App.FocusedWidget);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LocksAreRememberedOnlyWithTheSettingOn(bool remember)
    {
        using var bench = new Bench();
        var ui = bench.Open("Cave.inform", "|say 1;", autocomplete: false);
        ui.Press("alt+i"); ui.Expect("console input blank");
        ui.Press("ctrl+shift+space"); ui.Expect("Lock");
        // Turned on after locking, it still remembers what is locked.
        ui.Shell.Settings.Get("intfic", IntficJson.Default.IntficSettings).RememberLocks = remember;
        // A new instance has a console and an editor of its own.
        ui.Spawn("Intfic", bench.Sandbox.Path("Cave.inform"));
        bench.Source.CursorPosition = 0;
        ui.Press("tab");
        if (remember)
        {
            ui.Expect("1 tab");
            ui.Press("alt+i");
            var input = ui.Shell.Active!.App.FocusedWidget;
            ui.Press("tab");
            Assert.Same(input, ui.Shell.Active!.App.FocusedWidget);
        }
        else
        {
            ui.Expect("console input blank");
            var input = ui.Shell.Active!.App.FocusedWidget;
            ui.Press("tab");
            Assert.NotSame(input, ui.Shell.Active!.App.FocusedWidget);
        }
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
        ui.Press("backspace"); ui.Expect("e", "e");
        ui.Type("e"); ui.Type("x"); ui.Expect("x");
        // Enter is a new line whatever is offered.
        ui.Press("backspace"); ui.Press("backspace"); ui.Expect("e", "e");
        ui.Press("enter"); ui.Expect("wibbl new line");
    }

    [Fact]
    public void EscapeIsForTheOneWord()
    {
        using var bench = new Bench();
        var ui = bench.Open("a.inf", Parser6 + "Global wibble;\n[ Main;\n|\n];\n");
        ui.Type("wi"); ui.Type("b"); ui.Expect("b", "ble");
        ui.Press("escape"); ui.ExpectNoSpeech();
        ui.Type("b"); ui.Expect("b");
        ui.Press("backspace"); ui.Expect("b");
        // The next word, and the same one begun again, are offered.
        ui.Type(" wi"); ui.Type("b"); ui.Expect("b", "ble");
        ui.Press("escape");
        ui.Press("backspace"); ui.Expect("b");
        ui.Type("b"); ui.Expect("b", "ble");
    }

    [Fact]
    public void BackspaceIntoAWordOffersTheRestOfIt()
    {
        using var bench = new Bench();
        var ui = bench.Open("a.inf", Parser6 + "Global wibble;\n[ Main;\nwibb |\n];\n");
        ui.Press("backspace"); ui.Expect("space", "le");
        ui.Press("tab"); ui.Expect("wibble");
        ui.Press("backspace"); ui.Expect("e", "e");
        ui.Type(" xyzzy");
        ui.Press("ctrl+backspace"); ui.Press("backspace"); ui.Expect("space", "e");
    }

    [Fact]
    public void AWholeNameThatIsCalledTakesTab()
    {
        using var bench = new Bench();
        var ui = bench.Open("a.t", "#include <tads.h>\nmain(args)\n{\n\t|\n}\n");
        ui.Type("rand");
        ui.Press("tab");
        ui.Expect("any number of values, inside autoparen");
        Assert.Contains("\n\trand()\n", bench.Source.Text);
        ui.Type("5"); ui.Type(")"); ui.Expect("5 right paren");
        // Tab goes past it too, and after that is the line's.
        ui.Type("; rand"); ui.Press("tab"); ui.Spoken();
        ui.Type("6"); ui.Press("tab"); ui.Expect("after autoparen");
        ui.Press("tab"); ui.Expect("2 tabs"); ui.Press("shift+tab");
        // By hand, it is said as the parenthesis is.
        ui.Type("; toString"); ui.Type("("); ui.Expect("toString left paren", "val");
        ui.Type("1"); ui.Type(","); ui.Expect("1 comma", "optional radix");
        ui.Type(" 2"); ui.Type(","); ui.Expect("2 comma", "optional isSigned");
        ui.Type(" 3"); ui.Type(","); ui.Expect("3 comma");
    }

    [Fact]
    public void MovingIntoEmptyParenthesesSaysWhatGoesThere()
    {
        using var bench = new Bench();
        var ui = bench.Open("a.t", "#include <tads.h>\nmain(args)\n{\n\ttoString()|;\n}\n");
        ui.Press("left"); ui.Expect("right paren", "val");
        ui.Press("left"); ui.Expect("left paren");
        ui.Press("right"); ui.Expect("right paren", "val");
        ui.Press("ctrl+shift+space");
        ui.Press("left"); ui.Press("right"); ui.Expect("right paren");
    }

    [Fact]
    public void F1OpensABoxAboutTheNameAndTheListIsStillThereAfterIt()
    {
        using var bench = new Bench();
        var ui = bench.Open("a.inf", Parser6 + "! How odd.\nGlobal wibble;\n! Odder.\nGlobal wibbling;\n[ Main;\n|\n];\n");
        ui.Type("wibb"); ui.Press("down");
        ui.Press("f1"); ui.Expect("edit read only multi line wibbling, global variable");
        ui.Press("down"); ui.Expect("Odder.");
        ui.Press("escape");
        ui.Press("tab"); ui.Expect("wibbling");
        // In the list, and without the lock.
        ui.Press("ctrl+shift+space");
        ui.Press("shift+space");
        ui.Press("f1"); ui.Expect("edit read only multi line wibbling, global variable");
        ui.Press("escape"); ui.Press("escape");
        ui.Press("f1"); ui.Expect("edit read only multi line wibbling, global variable");
        ui.Press("escape");
        // With nothing at the cursor, it is about the nearest thing.
        ui.Press("end"); ui.Type(" ! x "); ui.Press("f1"); ui.Expect("edit read only multi line wibbling, global variable");
        ui.Press("escape");
        ui.Press("shift+f1");
        Assert.StartsWith("Help", ui.Spoken()[0]);
        ui.Press("escape");
        ui.Press("ctrl+end"); for (var i = 0; i < 4; i++) ui.Press("enter");
        ui.Press("f1");
        Assert.Equal("Nothing to explain", ui.Spoken()[^1]);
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
            + "! Weighs a thing, and\n! all that is in it.\n!\n! Slowly.\n[ WeighAll thing i;\n  i = thing;\n];\n\n[ WeighNone;\n];\n[ Main;\n|\n];\n");
        ui.Type("weigh"); ui.Type("a"); ui.Expect("a", "ll");
        ui.Press("tab"); ui.Expect("thing, inside autoparen");
        ui.Type("x"); ui.Type(")"); ui.Expect("x right paren");
        ui.Type("; weighn"); ui.Press("tab"); ui.Expect("after autoparen");
        ui.Type(";");
        Assert.Contains("[ Main;\nWeighAll(x); WeighNone();\n", bench.Source.Text);
        // As a value it is its name.
        ui.Type(" print (weighn"); ui.Press("tab");
        ui.Type(") x;");
        Assert.Contains(" print (WeighNone) x;\n", bench.Source.Text);
    }

    [Fact]
    public void AnOpcodeIsOfferedAndSaysWhatItTakes()
    {
        using var bench = new Bench();
        var ui = bench.Open("a.inf", "[ Main key;\n|\n.again;\n];\n");
        ui.Type("@read"); ui.Type("_"); ui.Expect("read line", "char");
        ui.Press("tab"); ui.Expect("device");
        ui.Type("1"); ui.Type(" "); ui.Expect("1 space", "optional time");
        ui.Type("-> "); ui.Spoken();
        ui.Type("ke"); ui.Type("y"); ui.Expect("y");
        ui.Type("; @jz key ?ag"); ui.Spoken(); ui.Type("a"); ui.Expect("a", "in");
        ui.Press("tab"); ui.Expect("again");
        ui.Type("; @new"); ui.Spoken(); ui.Press("tab"); ui.Expect("new_line");
        ui.Type(";");
        Assert.Equal("[ Main key;\n@read_char 1 -> key; @jz key ?again; @new_line;\n.again;\n];\n", bench.Source.Text);
    }

    [Fact]
    public void TheListOfNamesPutsInACallAsTabDoes()
    {
        using var bench = new Bench();
        var ui = bench.Open("a.inf", Parser6
            + "! Weighs a thing.\n[ WeighAll thing;\n];\n[ WeighNone;\n];\n[ Main;\n|\n];\n");
        ui.Press("ctrl+shift+space");
        ui.Type("weighall"); ui.Press("shift+space"); ui.Press("enter");
        ui.Expect("thing, inside autoparen", "a.inf edit multi line WeighAll() with help");
        ui.Type("x"); ui.Type(")"); ui.Expect("x right paren");
        ui.Type("; weighn"); ui.Press("shift+space"); ui.Press("enter");
        ui.Expect("after autoparen", "a.inf edit multi line WeighAll(x); WeighNone() with help");
        ui.Type(";");
        Assert.Contains("[ Main;\nWeighAll(x); WeighNone();\n", bench.Source.Text);
        // From inside a name that has its parentheses, only the name goes.
        for (var i = 0; i < 6; i++) ui.Press("left");
        ui.Press("shift+space"); ui.Press("enter");
        Assert.Contains("[ Main;\nWeighAll(x); WeighNone();\n", bench.Source.Text);
        // A parenthesis of their own is typed as ever.
        ui.Press("home"); ui.Type("(y)");
        Assert.Contains("[ Main;\n(y)WeighAll(x); WeighNone();\n", bench.Source.Text);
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
