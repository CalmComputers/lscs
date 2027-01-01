using Lightspeed.Core;
using Lightspeed.Intfic;
using Lightspeed.Testing;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The game creator on CalmAdventure: what it reads and changes
/// in a source, then the real library compiling, playing, and saving.</summary>
[Collection(IntficTemplateTests.Compilers)]
public sealed class IntficCalmAdventureTests
{
    private static readonly CalmAdventureLanguage Calm = new();

    private const string Cave = "use stdlib.cai\n\nstory title is \"Cave\"\nstory author is \"Viv\"\n\nThe lab is a room\nplay begins here\ndescription \"Plain.\"\n";

    private static ShellTestUi Ui(IndexSandbox sandbox) =>
        new(IntficProgram.Create(sandbox.Index, (_, _) => throw new Exception("No MUD here"), null, _ => new GameCompiler(sandbox.Path("data"))));

    private static BuildResult Build(IndexSandbox sandbox, string path, string source, string? export = null)
    {
        Calm.Write(path, source);
        return new GameCompiler(sandbox.Path("data")).Build(
            new BuildRequest(path, Calm.Settings(path, source), Calm.BuildFolder(path, sandbox.Path("data")), export), default);
    }

    [Fact]
    public void ItsSettingsAreLinesOfTheSource()
    {
        Assert.Equal(("Cave", "Viv"), Calm.Details(Cave));
        Assert.Equal(Cave.Replace("Cave", "The 'Cave' (2)").Replace("Viv", "V"), Calm.ChangeDetails(Cave, "The \"Cave\" [2]", "V"));
        Assert.Equal("use a.cai\nuse b.cai\nstory title is \"A\"\nstory author is \"B\"\nx", Calm.ChangeDetails("use a.cai\nuse b.cai\nx", "A", "B"));
        Assert.Equal("x\nstory title is \"A\"\n", Calm.ChangeDetails("x", "A", ""));
        Assert.All(Calm.Templates, t =>
        {
            Assert.Equal(("", ""), Calm.Details(t.Source));
            Assert.Equal(("A", "B"), Calm.Details(Calm.ChangeDetails(t.Source, "A", "B")));
            Assert.DoesNotContain("//", t.Source);
        });
        Assert.Equal(Cave.Replace("story title is \"Cave\"\n", ""), Calm.ChangeDetails(Cave, "", "Viv"));

        var now = Calm.Settings(null, Cave);
        Assert.Equal((".cax", false), (now.Extension, now.FixedRandom));
        var dice = Calm.Change(null, Cave, now with { FixedRandom = true });
        Assert.Equal(Cave.Replace("use stdlib.cai\n", "use stdlib.cai\nthe dice are fixed\n"), dice);
        Assert.True(Calm.Settings(null, dice).FixedRandom);
        Assert.Equal(Cave, Calm.Change(null, dice, now));
    }

    [Fact]
    public void ThingsRulesAndDefinitionsAreListed() => Assert.Equal(
        [(0, "The lab is a room"), (2, "The cup is an item in the lab"), (4, "when trying to take the cup"), (5, "when taking the cup"),
            (8, "when typing \"hop, or skip\""), (9, "def in root: #status"), (10, "replace def status line"), (11, "def twice (n)"), (14, "each turn")],
        Calm.Outline("""
            The lab is a room
            description "This is a room, and a = b"
            The cup is an item in the lab // it is a cup
            // The cup is a lie
            when trying to take the cup, refuse "It is a trap."
            when taking the cup {
            	the cup is a trap
            }
            when typing "hop, or skip", say "Hop."
            def in root: #status = say "x"
            replace def status line = "x"
            def twice (n) {
              n * 2
            }
            each turn, say "Tick."
            """.ReplaceLineEndings("\n")));

    [Fact]
    public void TheProblemsItSaysAreRead()
    {
        var problems = GameCompiler.ProblemsCalm("Cave.cas:3: I can't read this.\n  The den\nmine.cai:7: No.\nCave.cas: and perhaps more; I stopped after 20\n", "cave.cas");
        Assert.Equal([new Problem(3, "I can't read this.\nThe den"), new Problem(null, "mine.cai, line 7: No."), new Problem(null, "and perhaps more; I stopped after 20")], problems);
    }

    [Fact]
    public void TheRealCompilerFindsErrorsAndExports()
    {
        using var sandbox = new IndexSandbox();
        Directory.CreateDirectory(sandbox.Path("\u0141\u00f3d\u017a (2)"));
        var path = sandbox.Path("\u0141\u00f3d\u017a (2)\\Cave.cas");
        File.WriteAllText(sandbox.Path("\u0141\u00f3d\u017a (2)\\mine.cai"), "\nfoo bar\n");
        var bad = Build(sandbox, path, Cave + "The cup is a wibble\nuse mine.cai\n");
        Assert.Null(bad.Story);
        Assert.Contains(bad.Problems, p => p.Line == 9);
        Assert.Contains(bad.Problems, p => p.Line == 2 && p.File == Path.Combine(Path.GetDirectoryName(path)!, "mine.cai"));

        var target = sandbox.Path("Out.cax");
        var exported = Build(sandbox, path, Cave, target);
        Assert.Equal((target, (string?)null), (exported.Story, exported.Failure));
        Assert.Empty(exported.Problems);
        Assert.Matches("^CALM-[0-9A-F]{32}$", StoryId.Of(target));
    }

    [Fact]
    public void ANewGameNeedsNoTitle()
    {
        using var sandbox = new IndexSandbox();
        using var ui = Ui(sandbox);
        ui.Spawn("Intfic", "ide:calmadventure");
        ui.Expect("Untitled, Intfic", "list Standard library");
        ui.Press("enter"); ui.Expect("Untitled.cas edit multi line use stdlib.cai with help");
        Assert.Equal(Calm.NewSource, ((SourceBox)ui.Shell.Active!.App.FocusedWidget!).Text);
        ui.Press("f7"); ui.Expect("Title edit blank");
        ui.Press("enter"); ui.Expect("Untitled.cas edit multi line use stdlib.cai with help");
    }

    [Fact]
    public void ANewGamePlaysAndSaves()
    {
        using var sandbox = new IndexSandbox();
        using var ui = Ui(sandbox);
        var path = sandbox.Path("New.cas");
        Calm.Write(path, Calm.NewSource + "The cup is an item in the example location\n");
        ui.Spawn("Intfic", path);
        ui.Expect("New, Intfic", "New.cas edit multi line use stdlib.cai with help");
        ui.Press("f5");
        ui.UntilHeard(s => s == "An empty room.", "the game to start", timeoutMs: 30000);
        ui.Type("take cup"); ui.Press("enter");
        ui.UntilHeard(s => s == "Taken.", "the cup to be taken");
        ui.Press("ctrl+i"); ui.Expect("Example location, Turns: 1");
        var save = sandbox.Path("s\u00e4v\u00e9 \u0436");
        void Ask(string command)
        {
            ui.Type(command); ui.Press("enter");
            ui.Until(() => ui.Shell.Active!.App.FocusedWidget is Lightspeed.Files.DirectoryPane, "the file dialog");
        }
        Ask("save");
        ui.Press("tab"); ui.Type(save); ui.Press("enter");
        ui.UntilHeard(s => s == "Saved.", "the save");
        // As it was named, where RemGlk's own players add an extension.
        Assert.True(File.Exists(save));
        Ask("restore");
        ui.Press("escape");
        ui.UntilHeard(s => s == "Never mind.", "the restore to be cancelled");
        ui.Type("quit"); ui.Press("enter");
        ui.UntilHeard(s => s == "The story has ended.", "the end");
    }

    [Fact]
    public void ItPlaysOnTheMiniLibrary()
    {
        using var sandbox = new IndexSandbox();
        var path = sandbox.Path("Guess.cas");
        Calm.Write(path, Calm.Templates[1].Source);
        IntficTemplateTests.Guess(sandbox, new GameCompiler(sandbox.Path("data")), path);
    }

    /// <summary>The game that makes its own language, with every setting
    /// changed, since each is a line that it has to understand.</summary>
    [Fact]
    public void ItPlaysOnNoLibrary()
    {
        using var sandbox = new IndexSandbox();
        using var ui = Ui(sandbox);
        var path = sandbox.Path("Roll.cas");
        var source = Calm.ChangeDetails(Calm.Templates[2].Source, "Dice", "Viv");
        Calm.Write(path, Calm.Change(null, source, Calm.Settings(null, source) with { FixedRandom = true }));
        ui.Spawn("Intfic", path);
        ui.Press("f5");
        static bool IsRoll(string s) => int.TryParse(s, out var n) && n is >= 1 and <= 100;
        ui.UntilHeard(IsRoll, "the game to start", timeoutMs: 30000);
        ui.Type("lots"); ui.Press("enter");
        ui.UntilHeard(s => s == "Type roll or quit.", "the game to refuse a word");
        ui.Type("roll"); ui.Press("enter");
        ui.UntilHeard(IsRoll, "a number");
        ui.Type("quit"); ui.Press("enter");
        ui.UntilHeard(s => s == "The story has ended.", "the end");
    }

    [Fact]
    public void ItsLibraryIsThereToRead()
    {
        using var sandbox = new IndexSandbox();
        var folder = Calm.Library(sandbox.Path("data"), new())!;
        Assert.Contains("use world.cai", File.ReadAllText(Path.Combine(folder, "stdlib.cai")));
    }

    private static CompletionRequest Asking(string marked, params GameText[] others)
    {
        var at = marked.IndexOf('|');
        return new([new("Cave.cas", null, marked.Remove(at, 1)), .. others], 0, at, null, null);
    }

    /// <summary>What can be written is asked of CalmAdventure, with what fits
    /// the place first, and files that are only in the editor are read.</summary>
    [Fact]
    public void NamesAndPatternsAreCompleted()
    {
        List<CompletionItem> At(string line, params GameText[] others) => Calm.Completer.Complete(Asking(Cave + line, others));
        var items = At("The cup is an item in the lab\nmove the |\n");
        Assert.Equal("cup, item in the lab", items[0].Value);
        Assert.Contains(items, i => i is { Value: "player, person, in names.cai", Rank: < 3 });
        Assert.Contains(items, i => i is { Name: "description", Rank: 3 });
        Assert.Equal("adjective", At("lit is an adjective\nthe lab is |")[0].Value.Split(", ")[1]);
        var maze = new GameText("maze.cai", null, "// Twisty.\nThe maze is a room\n");
        Assert.Equal("maze, room, in maze.cai\nTwisty.", At("use maze.cai\nmove the |", maze).Find(i => i.Name == "maze")!.Explained());

        // A name can have begun before the word at the cursor.
        var key = At("The iron key is an item\nmove the iron k|").Find(i => i.Name == "iron key")!;
        Assert.Equal(5, key.Back);
        Assert.True(Calm.Completer.Matches(key, "k") && !Calm.Completer.Matches(key, "i") && Calm.Completer.Whole(key, "key"));
        Assert.Equal("ey", Calm.Completer.Hint(key, "k"));
        Assert.Equal(new Insertion(9, 15, "iron key", 17, 17), Calm.Completer.Insert(key, "move the iron k", 14, 15));
    }

    [Fact]
    public void NothingIsOfferedInWords()
    {
        foreach (var (marked, words) in new[] { ("say \"a|\"", true), ("say \"[a|]\"", false), ("say \"[a]|\"", true), ("say \"[if \"b|\" is c]\"", true),
            ("say \"[if \"b\" is c|]\"", false), ("say \"x\" |", false), ("a // b|", true), ("a // \"b\nc|", false), ("say \"a // b\" c|", false), ("say \"\\[a|\"", true) })
            Assert.True(words == Calm.Completer.InText(marked.Remove(marked.IndexOf('|'), 1), marked.IndexOf('|')), marked);
        Assert.Empty(Calm.Completer.Offer(Asking(Cave + "say \"la|\"")));
        Assert.All(Calm.Completer.Offer(Asking(Cave + "the lab's |")), i => Assert.True(i.Rank < 3));
    }

    [Fact]
    public void F1SaysWhatIsAtTheCursor()
    {
        string? Told(string line) => Calm.Completer.Explain(Asking(Cave + "// A cup.\nThe tin cup is an item in the lab\n" + line + "\n"));
        Assert.Equal("tin cup, item in the lab\nA cup.", Told("move the tin c|up to lab"));
        Assert.Equal("tin cup, item in the lab\nA cup.", Told("move the |tin cup to lab"));
        Assert.StartsWith("move, move (object) to (holder), in world.cai", Told("mo|ve the tin cup to lab"));
        Assert.Null(Told("say \"mo|ve\""));
        Assert.Null(Told("wib|ble"));
    }

    /// <summary>Reading a game runs it, so one that never ends is given up
    /// on, and the window goes on.</summary>
    [Fact]
    public void AGameThatNeverEndsHasNoNames()
    {
        var completer = new CalmAdventureCompleter();
        var began = Environment.TickCount64;
        Assert.Empty(completer.Complete(Asking("use stdlib.cai\ngold is 1\nwhile true, gold is 2\nsay |")));
        Assert.Empty(completer.Complete(Asking("use stdlib.cai\ngold is 1\nwhile true, gold is 2\nsay |")));
        Assert.InRange(Environment.TickCount64 - began, 0, 8000);
        Assert.NotEmpty(new CalmAdventureCompleter().Complete(Asking(Cave + "|")));
    }

    [Fact]
    public void ShiftSpaceAndTypingCompleteInTheEditor()
    {
        using var sandbox = new IndexSandbox();
        using var ui = Ui(sandbox);
        ui.Shell.Settings.Get("intfic", IntficJson.Default.IntficSettings).Autocomplete = true;
        var path = sandbox.Path("Cave.cas");
        Calm.Write(path, Cave + "The iron key is an item in the lab\n\n");
        ui.Spawn("Intfic", path);
        var source = (SourceBox)ui.Shell.Active!.App.FocusedWidget!;
        source.CursorPosition = source.Text.Length;
        ui.Type("move iron k");
        ui.Spoken();
        ui.Press("shift+space");
        Assert.Contains(ui.Spoken(), s => s.StartsWith("list iron key, item in the lab 1 of ", StringComparison.Ordinal));
        ui.Press("enter");
        Assert.EndsWith("\nmove iron key", source.Text);

        ui.Press("ctrl+shift+space"); ui.Spoken();
        ui.Type(" to pla"); ui.Press("tab");
        Assert.EndsWith("\nmove iron key to player", source.Text);
        ui.Spoken();
        ui.Press("f1");
        ui.Expect("edit read only multi line player, person, in names.cai");
    }

    /// <summary>A space doesn't end a name that has more words, and one
    /// that Escape was pressed on doesn't come back after it.</summary>
    [Fact]
    public void ANameIsStillOfferedAfterASpace()
    {
        using var sandbox = new IndexSandbox();
        using var ui = Ui(sandbox);
        ui.Shell.Settings.Get("intfic", IntficJson.Default.IntficSettings).Autocomplete = true;
        var path = sandbox.Path("Cave.cas");
        Calm.Write(path, Cave + "\n");
        ui.Spawn("Intfic", path);
        var source = (SourceBox)ui.Shell.Active!.App.FocusedWidget!;
        source.CursorPosition = source.Text.Length;
        ui.Press("ctrl+shift+space");

        ui.Type("story ");
        Assert.Equal("story author", source.Offering?.Name);
        ui.Press("down");
        Assert.Equal("story title", source.Offering?.Name);
        ui.Type("a");
        Assert.Equal("story author", source.Offering?.Name);
        ui.Press("backspace"); ui.Press("tab");
        Assert.EndsWith("\nstory author", source.Text);

        ui.Press("enter"); ui.Type("play ");
        Assert.StartsWith("play ", source.Offering?.Name);
        ui.Type("so"); ui.Press("tab");
        Assert.EndsWith("\nplay sound", source.Text);

        ui.Press("enter"); ui.Type("stor"); ui.Press("escape"); ui.Type("y auth");
        Assert.Null(source.Offering);
        // Nothing of a name is there, so there is nothing to offer yet.
        ui.Press("enter"); ui.Type("say st");
        Assert.Null(source.Offering);
        ui.Type("o");
        Assert.NotNull(source.Offering);
    }

    /// <summary>A story whose compiling would never end is stopped, and
    /// what comes after it compiles as ever.</summary>
    [Fact]
    public void ACompileThatNeverEndsCanBeCancelled()
    {
        using var sandbox = new IndexSandbox();
        var library = Interpreters.Locate(Interpreters.CalmAdventure, new IntficSettings());
        var source = sandbox.Path("Round.cas");
        Calm.Write(source, "use stdlib.cai\ngold is 1\nwhile true, gold is 2\n");
        using var cancel = new CancellationTokenSource(500);
        Assert.ThrowsAny<OperationCanceledException>(() => CalmAdventureSession.Run(library, ["check", source], cancel.Token));

        Calm.Write(source, Cave);
        Assert.Equal((0, "No problems.\n\n"), CalmAdventureSession.Run(library, ["check", source], default));
    }

    /// <summary>A library that is being used can be built again where the
    /// settings say it is, and something that isn't one is said.</summary>
    [Fact]
    public void ALibraryInTheSettingsCanBeWrittenOver()
    {
        using var sandbox = new IndexSandbox();
        var ours = Interpreters.Locate(Interpreters.CalmAdventure, new IntficSettings());
        var theirs = sandbox.Path("calmadventure.dll");
        File.Copy(ours, theirs);
        Assert.Equal(0, CalmAdventureSession.Run(theirs, ["version"], default).Exit);
        File.WriteAllText(theirs, "not a library");
        File.SetLastWriteTimeUtc(theirs, DateTime.UtcNow.AddMinutes(1));
        var e = Assert.Throws<IOException>(() => CalmAdventureSession.Run(theirs, ["version"], default));
        Assert.StartsWith($"{theirs} can't be used as calmadventure.dll: ", e.Message);
    }

    /// <summary>The path in the settings, changed while a game is open:
    /// a folder with nothing in it stops the compiler and the player and
    /// is said, and one with the library in it, or a library by another name,
    /// is what both run.</summary>
    [Fact]
    public void ItRunsFromWhereTheSettingsSay()
    {
        using var sandbox = new IndexSandbox();
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index));
        var path = (SettingDescriptor.Path)IntficProgram.DeclareSettings(ui.Shell).Single(d => d.Name == "CalmAdventure path");
        var settings = ui.Shell.Settings.Get("intfic", IntficJson.Default.IntficSettings);
        var ours = Interpreters.Locate(Interpreters.CalmAdventure, settings);
        Assert.Equal(Path.Combine(Interpreters.Folder, "calmadventure.dll"), ours);

        var folder = sandbox.Path("release");
        Directory.CreateDirectory(folder);
        Assert.Equal("Saved, but calmadventure.dll is not there.", path.Set(folder));
        var source = sandbox.Path("Cave.cas");
        var story = sandbox.Path("Cave.cax");
        Calm.Write(source, Cave);
        BuildResult Compile() => new GameCompiler(sandbox.Path("data"), settings).Build(
            new BuildRequest(source, Calm.Settings(source, Cave), Calm.BuildFolder(source, sandbox.Path("data")), story), default);
        Assert.Equal($"calmadventure.dll is not at {folder}. Its path is in Settings.", Compile().Failure);

        File.Copy(ours, Path.Combine(folder, "calmadventure.dll"));
        Assert.Null(path.Set($"\"{folder}\""));
        Assert.Equal(folder, path.Get());
        Assert.Equal(Path.Combine(folder, "calmadventure.dll"), Interpreters.Locate(Interpreters.CalmAdventure, settings));
        Assert.Equal(story, Compile().Story);

        var other = Path.Combine(folder, "other.dll");
        File.Move(Path.Combine(folder, "calmadventure.dll"), other);
        Assert.Null(path.Set(other));
        ui.Spawn("Intfic", story);
        ui.UntilHeard(s => s == "Plain.", "the game to start", timeoutMs: 30000);
        ui.Type("quit"); ui.Press("enter");
        ui.UntilHeard(s => s == "The story has ended.", "the end");

        path.Set(folder);
        ui.Spawn("Intfic", story);
        ui.UntilHeard(s => s == $"Couldn't start the story: calmadventure.dll is not at {folder}. Its path is in Settings.", "the missing interpreter");
        Assert.Null(path.Set(""));
        Assert.Equal(ours, Interpreters.Locate(Interpreters.CalmAdventure, settings));
    }
}
