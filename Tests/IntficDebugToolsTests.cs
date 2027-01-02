using System.Diagnostics;
using Lightspeed.Core;
using Lightspeed.Files;
using Lightspeed.Intfic;
using Lightspeed.Testing;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The debug tools, on the real library: what they say about a
/// game, and what changing it does.</summary>
[Collection(IntficTemplateTests.Compilers)]
public sealed class IntficDebugToolsTests
{
    private const string Cave = """
        use stdlib.cai
        story title is "Cave"
        gold is 2
        names is ["Ann", 3]
        who is a text

        The lab is a room
        play begins here
        The box is a container in the lab
        The lamp is an item in the lab
        when gold becomes 0, say "You're broke."
        when typing "ask" {
          who is @input()
          say "Hello, [who]."
        }

        """;

    private const string Changer = "Information Changer tree view ";
    private const string Incomplete = " with help The Pattern Pile might be incomplete, because this game wasn't compiled with the debug tools open";

    /// <summary>The game above, open in the editor.</summary>
    private sealed class Bench : IDisposable
    {
        public IndexSandbox Sandbox { get; } = new();
        public ShellTestUi Ui { get; }

        public Bench()
        {
            Ui = new ShellTestUi(IntficProgram.Create(Sandbox.Index, (_, _) => throw new Exception("No MUD here"), null, _ => new GameCompiler(Sandbox.Path("data"))));
            File.WriteAllText(Sandbox.Path("Cave.cas"), Cave.ReplaceLineEndings("\n"));
            Ui.Spawn("Intfic", Sandbox.Path("Cave.cas"));
        }

        /// <summary>Compile it and play it, with the debug tools up
        /// before then or only after, and go to the Information Changer.</summary>
        public void Start(bool whole)
        {
            if (whole) Hear("ctrl+d", "Popped up debug tools");
            Ui.Press("f5");
            Ui.UntilHeard(s => s == "You can see a box and a lamp here.", "the game to start", timeoutMs: 30000);
            Go(whole ? [] : ["ctrl+d"]);
            Hear("tab", "output You can see a box and a lamp here.");
            Hear("tab", $"{Changer}variable pile (#){(whole ? " with help" : Incomplete)}");
        }

        /// <summary>Press a key, or type what is after a colon, and hear
        /// exactly this, though some of it waits for ca. How many things
        /// the library puts in a pile changes all the time, so that is
        /// heard as "(#)".</summary>
        public void Hear(string key, params string[] expected)
        {
            Do(key);
            var heard = Ui.Spoken();
            var time = Stopwatch.StartNew();
            for (var quiet = 0; quiet < 5 || heard.Count < expected.Length && time.ElapsedMilliseconds < 10000; quiet++)
            {
                Thread.Sleep(5);
                Ui.Wait(10);
                heard.AddRange(Ui.Spoken());
            }
            Assert.Equal(expected, heard.Select(s => System.Text.RegularExpressions.Regex.Replace(s, @"\b(variable pile|pattern pile|command) \(\d+\)", "$1 (#)")));
        }

        /// <summary>The same, whatever is said.</summary>
        public void Go(params string[] keys)
        {
            foreach (var key in keys)
            {
                Do(key);
                for (var i = 0; i < 10; i++) { Thread.Sleep(5); Ui.Wait(10); }
                Ui.Drain();
            }
        }

        private void Do(string key)
        {
            if (key.StartsWith(':')) Ui.Type(key[1..]); else Ui.Press(key);
        }

        public void Dispose() { Ui.Dispose(); Sandbox.Dispose(); }
    }

    [Fact]
    public void TheyAreAfterTheConsoleUntilPackedAway()
    {
        using var bench = new Bench();
        bench.Start(whole: true);
        bench.Hear("tab", "Opcode Log tree view working out what it means with help");
        bench.Hear("tab", "Mock Command Parser edit blank Find out how the game would read a command, without playing it");
        bench.Hear("tab", "Executor edit blank with help");
        bench.Hear("tab", "Group list phrase + declaration");
        bench.Hear("tab", "Files list Cave.cas with help");
        bench.Go("shift+tab");
        bench.Hear("ctrl+d", "Packed away debug tools", "console input blank");
        bench.Go("tab");
        bench.Hear("tab", "Files list Cave.cas with help");
        bench.Hear("tab", "Cave.cas edit multi line use stdlib.cai with help");
    }

    [Fact]
    public void AltAndALetterGoesToEachPartAndPopsUpTheTools()
    {
        using var bench = new Bench();
        bench.Start(whole: true);
        bench.Hear("alt+s", "Cave.cas edit multi line use stdlib.cai with help");
        bench.Hear("alt+f", "Files list Cave.cas with help");
        bench.Hear("alt+i", "console input blank");
        bench.Hear("alt+o", "output You can see a box and a lamp here.");
        bench.Hear("ctrl+d", "Packed away debug tools");
        bench.Hear("alt+m", "Mock Command Parser edit blank Find out how the game would read a command, without playing it");
        bench.Hear("alt+e", "Executor edit blank with help");
        bench.Hear("alt+c", $"{Changer}variable pile (#) with help");
    }

    [Fact]
    public void AutoRetypeSendsTheLastCommandAgainAndKeepsTheExecutorsLine()
    {
        using var bench = new Bench();
        bench.Start(whole: true);
        // Off: a line that worked is cleared, and one that didn't is kept.
        bench.Go("alt+e", ":gold is gold + 1");
        bench.Hear("enter", "Done.");
        bench.Go("alt+i");
        bench.Hear("alt+e", "Executor edit blank with help");
        bench.Go(":wibble");
        bench.Hear("enter", "I can't read this from \"wibble\".");
        bench.Go("alt+i");
        bench.Hear("alt+e", "Executor edit selected wibble with help");
        bench.Hear("ctrl+enter", "Auto retype on");
        bench.Go(":gold is gold + 1");
        bench.Hear("enter", "Done.");
        bench.Hear("enter", "Done.");
        bench.Go("ctrl+a", ":gold");
        bench.Hear("enter", "number, 5");
        // The console: the last command, though the box is empty.
        bench.Go("alt+i", ":take lamp");
        bench.Hear("enter", "Taken.");
        bench.Go("ctrl+enter", ":drop lamp");
        bench.Hear("enter", "Dropped.");
        bench.Hear("ctrl+enter", "Auto retype on");
        bench.Go("enter", "alt+o");
        var transcript = ((Srui.EditBox)bench.Ui.Shell.Active!.App.FocusedWidget!).Text;
        Assert.Equal(2, transcript.Split('\n').Count(line => line == "> drop lamp"));
    }

    [Fact]
    public void AValueCanBeChangedAndTheChangeUndone()
    {
        using var bench = new Bench();
        bench.Start(whole: false);
        bench.Hear("right", "actor, nothing");
        bench.Hear(":g", "game over, bool, false");
        bench.Hear(":g", "gold, number, 2");
        bench.Hear("enter", "Value edit selected 2");
        bench.Hear("tab", "Type list Automatic Automatic works out the type from the value");
        bench.Hear("down", "Number");
        bench.Go("shift+tab");
        bench.Go(":x");
        bench.Hear("enter", "x isn't a whole number.");
        bench.Go("backspace", ":0");
        bench.Hear("enter", "You're broke.", $"{Changer}gold, number, 0{Incomplete}");
        // It stays where it is while the game goes on.
        bench.Go("shift+tab", "shift+tab", ":undo");
        bench.Hear("enter", "Undone.");
        bench.Go("tab");
        bench.Hear("tab", $"{Changer}gold, number, 2{Incomplete}");
        // Several lines are a list.
        bench.Hear(":names", "names, list, Ann, 3 (2)");
        bench.Hear("enter", "Value edit multi line Ann");
        bench.Go("down", ":4", "tab");
        bench.Hear("enter", $"{Changer}names, list, Ann, 43 (2){Incomplete}");
        bench.Go("left");
        bench.Go("down");
        bench.Hear("enter", "This can't be changed.");
    }

    [Fact]
    public void AThingIsInsideWhateverHasItAndCanBeMoved()
    {
        using var bench = new Bench();
        bench.Start(whole: true);
        bench.Hear("down", "entity (7)");
        bench.Go("right", ":item", "right");
        bench.Hear(":lamp", "lamp (6)");
        bench.Go("right");
        bench.Hear(":location", "location, object, lab (7)");
        bench.Hear("enter", "Value list lab");
        bench.Hear(":box", "box");
        bench.Hear("enter", $"{Changer}location, object, box (7) with help");
        bench.Go("right");
        bench.Hear(":contents", "contents, list, lamp (1)");
        bench.Hear("right", "lamp (6)");
        bench.Go("right");
        bench.Hear(":location", "location, object, box (7)");
        // Taken, the lamp is not in the box, whose contents were the way
        // here: the cursor is on what comes next in the box.
        bench.Go("shift+tab", "shift+tab", ":take lamp");
        bench.Hear("enter", "Taken.");
        bench.Go("tab");
        bench.Hear("tab", $"{Changer}location, object, lab (7) with help");
    }

    [Fact]
    public void TypingGoesToTheClosestWhereverItIs()
    {
        using var bench = new Bench();
        bench.Start(whole: true);
        // Nothing here has been opened.
        bench.Hear(":lamp", "lamp (6)");
        // Inside it before anywhere else, and then out again. Without a
        // wait it would all be one word.
        bench.Ui.Wait(500);
        bench.Hear(":location", "location, object, lab (7)");
        bench.Hear("left", "lamp (6)");
        bench.Hear(":gold", "gold, number, 2");
        bench.Hear("left", "variable pile (#)");
        bench.Go(":wibble");
        // It works in the log as well.
        bench.Go("shift+tab", "shift+tab", ":take lamp", "enter", "tab", "tab", "tab", "down");
        bench.Hear(":obey", "obey take lamp, returned true, parser.cai line 9 (3)");
        bench.Hear("left", "deployed (1)");
    }

    [Fact]
    public void ThePatternPileIsPartOfIt()
    {
        using var bench = new Bench();
        bench.Start(whole: true);
        bench.Hear(":pattern", "pattern pile (#)");
        bench.Go("right");
        bench.Hear(":command", "command (#)");
        bench.Hear("right", "take/get/remove (item: each removable) from/off (holder: reachable), verbs.cai line 123 (4)");
        bench.Hear("right", "item, hole, each removable (3)");
        bench.Go("left");
        bench.Hear("left", "command (#)");
    }

    [Fact]
    public void TheLastTurnIsLoggedAndALineCanBeTried()
    {
        using var bench = new Bench();
        bench.Start(whole: true);
        bench.Go("tab", "tab", ":put lamp");
        bench.Hear("enter", "Nothing reads this", "Nearly fits");
        bench.Go("tab");
        bench.Hear("down", "Nearly fits (3)");
        bench.Go("shift+tab", ":take lamp");
        bench.Hear("enter", "Read as take lamp", "Nearly fits");
        bench.Hear("tab", "Readings tree view Read as take lamp (2)");
        bench.Hear("right", "pattern, take/get (item: each ground)");
        // None of that was a turn: this is.
        bench.Go("shift+tab", "shift+tab", "shift+tab", "shift+tab", "shift+tab", ":take lamp");
        bench.Hear("enter", "Taken.");
        bench.Go("tab", "tab", "tab");
        bench.Hear("down", "doing it (1)");
        bench.Hear("right", "take lamp, returned true, commands.cai line 43 (2)");
        bench.Hear("right", "holes (1)");
        bench.Hear("right", "line: take lamp");
        bench.Go("left");
        bench.Hear("down", "deployed (1)");
        bench.Hear("right", "obey take lamp, returned true, parser.cai line 9 (3)");
    }

    [Fact]
    public void ALineCanBeRunInAnyGroup()
    {
        using var bench = new Bench();
        bench.Start(whole: true);
        bench.Go("tab", "tab", "tab", ":gold * 21");
        bench.Hear("enter", "number, 42");
        bench.Go("tab");
        bench.Hear("tab", "Returned edit read only selected number, 42");
        // What is printed is said by the console, and nothing is Done.
        bench.Go("shift+tab", "shift+tab", ":gold is 0");
        bench.Hear("enter", "You're broke.");
        bench.Go("ctrl+a", ":gold is 7");
        bench.Hear("enter", "Done.");
        bench.Go("ctrl+a", ":wibble");
        bench.Hear("enter", "I can't read this from \"wibble\".");
        // Another group, which stays chosen.
        bench.Go("tab");
        bench.Hear(":command", "command");
        bench.Go("shift+tab", "ctrl+a", ":take lamp");
        bench.Hear("enter", "Taken.");
        bench.Hear("tab", "Group list command");
    }

    [Fact]
    public void OrdinaryCodeNeedsTheToolsUpWhenItIsCompiled()
    {
        using var bench = new Bench();
        bench.Start(whole: false);
        bench.Go("tab", "tab");
        bench.Hear("tab", "Executor edit blank with help This can't run ordinary code, because this game wasn't compiled with the debug tools open");
        // The first choice is there all the same, and says why it can't.
        bench.Hear("tab", "Group list phrase + declaration");
        bench.Hear("down", "always");
        bench.Go("up", "shift+tab", ":gold is 5");
        bench.Hear("enter", "This story was compiled without debug tools, so it can't read any code.");
    }

    [Fact]
    public void ALineOfSourceCanBeRunWithoutChoosingAGroup()
    {
        using var bench = new Bench();
        bench.Start(whole: true);
        bench.Go("tab", "tab", "tab", ":The brick is an item in the lab");
        bench.Hear("enter", "object, brick");
        bench.Go("ctrl+a", ":def doubled (x) = x * 2");
        bench.Hear("enter", "Done.");
        bench.Go("ctrl+a", ":doubled 21");
        bench.Hear("enter", "number, 42");
    }

    [Fact]
    public void NothingCanBeAskedInTheMiddleOfATurn()
    {
        using var bench = new Bench();
        bench.Start(whole: true);
        bench.Go("shift+tab", "shift+tab", ":ask", "enter", "tab", "tab");
        bench.Hear("down", "entity (7)", "The game is in the middle of a turn. Answer it first.");
        bench.Go("shift+tab", "shift+tab", ":Viv");
        bench.Hear("enter", "Hello, Viv.");
        bench.Go("tab");
        bench.Hear("tab", $"{Changer}entity (7) with help");
    }

    [Fact]
    public void TheyAreOnlyForCalmAdventure()
    {
        using var sandbox = new IndexSandbox();
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index));
        ui.Spawn("Intfic");
        ui.Press("ctrl+d");
        ui.Expect(CalmDialogLanguage.IsHere
            ? "The debug tools only work with CalmAdventure, CalmDialog, Z-machine, and Inform 7 games."
            : "The debug tools only work with CalmAdventure, Z-machine, and Inform 7 games.");
    }

    [Fact]
    public void ALibraryIsCompiledToAnImageOrItsMistakesAreSaid()
    {
        using var sandbox = new IndexSandbox();
        var library = sandbox.Path("mine.cai");
        File.WriteAllText(library, "use stdlib.cai\ndef twice (n) = n * 2\n");
        Assert.Equal("Compiled mine.image.", GameCompiler.CompileImage(library, new(), default));
        Assert.True(File.Exists(sandbox.Path("mine.image")));
        Assert.Equal("mine.image is already up to date.", GameCompiler.CompileImage(library, new(), default));
        CalmAdventureSession.Run(Interpreters.Locate(Interpreters.CalmAdventure, new()), ["library", sandbox.Path("usual")], default);
        Assert.Equal("stdlib.cai is the same as the one CalmAdventure comes with, which is compiled already.",
            GameCompiler.CompileImage(sandbox.Path("usual/stdlib.cai"), new(), default));
        Assert.False(File.Exists(sandbox.Path("usual/stdlib.image")));
        File.WriteAllText(library, "use stdlib.cai\nwibble wobble\n");
        Assert.StartsWith("Line 2: ", GameCompiler.CompileImage(library, new(), default));
    }

    [Fact]
    public void CompileImageAsksForTheLibrary()
    {
        using var bench = new Bench();
        // Listed now, not when the watcher gets to it: Enter on a name
        // the dialog has not heard of opens nothing.
        bench.Sandbox.Index.ApplyCreate(bench.Sandbox.File("mine.cai", "use stdlib.cai\n"), isDirectory: false);
        bench.Ui.Shell.AppCommandsOf(bench.Ui.Shell.Active!)!.Commands.Single(c => c.Name == "Compile Image").Execute();
        bench.Ui.Until(() => bench.Ui.Shell.Active!.App.FocusedWidget is DirectoryPane, "the file dialog");
        ((DirectoryPane)bench.Ui.Shell.Active!.App.FocusedWidget!).NavigateTo(bench.Sandbox.Root);
        bench.Go(":mine.cai");
        bench.Ui.Press("enter");
        bench.Ui.UntilHeard(s => s == "Compiled mine.image.", "the image", timeoutMs: 30000);
    }
}
