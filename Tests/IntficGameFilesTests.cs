using Lightspeed.Intfic;
using Lightspeed.Testing;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>Games of several files in the languages with no project
/// file, Inform 6 and CalmAdventure: what the list has in it, the files
/// made for a game that names them, and saving under another name.</summary>
[Collection(IntficTemplateTests.Compilers)]
public sealed class IntficGameFilesTests
{
    private static readonly Inform6Language Six = new();
    private static readonly CalmAdventureLanguage Calm = new();

    private sealed class FakeCompiler : IGameCompiler
    {
        public Queue<BuildResult> Results { get; } = new();
        public List<BuildRequest> Requests { get; } = new();

        public BuildResult Build(BuildRequest request, CancellationToken cancel)
        {
            lock (Requests) Requests.Add(request);
            if (Results.TryDequeue(out var result)) return result;
            Directory.CreateDirectory(request.Folder);
            File.WriteAllText(request.Built, "story");
            return new BuildResult(request.Built, []);
        }
    }

    private sealed class NoStory : IStoryProcess
    {
        public bool TryRead(out StoryEvent? item) { item = null; return false; }
        public void Send(string json) { }
        public void Dispose() { }
    }

    private sealed class Bench : IDisposable
    {
        public IndexSandbox Sandbox { get; } = new();
        public FakeCompiler Compiler { get; } = new();
        public List<string> Stories { get; } = new();
        public ShellTestUi Ui { get; }

        public Bench() => Ui = new ShellTestUi(IntficProgram.Create(Sandbox.Index, (_, _) => throw new Exception("No MUD here"),
            path => { Stories.Add(path); return new NoStory(); }, _ => Compiler));

        public string At(string name) => Sandbox.Path(name);

        public string Write(string name, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(At(name))!);
            File.WriteAllText(At(name), text);
            return At(name);
        }

        public string Read(string name) => File.ReadAllText(At(name));
        public SourceBox Source => (SourceBox)Ui.Shell.Active!.App.FocusedWidget!;
        public void Dispose() { Ui.Dispose(); Sandbox.Dispose(); }
    }

    private const string Cave6 = "!% -v8\nConstant Story \"Cave\";\nInclude \"Parser\";\nInclude \"VerbLib\";\nInclude \"rooms\";\n[ Initialise; ];\nInclude \"Grammar\";\n";
    private const string CaveCalm = "use stdlib.cai\nuse rooms.cai // mine\n\nThe lab is a room\nplay begins here\n";

    [Fact]
    public void Inform6FilesAreFoundAsTheCompilerFindsThem()
    {
        using var bench = new Bench();
        var project = bench.At("Game\\Cave.inf");
        bench.Write("Game\\parts\\deep.h", "Include \"near\";\nInclude \"parts/deeper\";\n");
        bench.Write("Game\\parts\\near.h", "");
        bench.Write("Game\\near.h", "");
        bench.Write("Game\\side.inf", "");
        bench.Write("Game\\unused.h", "");
        bench.Write("Shared\\all.h", "");
        var game = Six.Survey(project, """
            Include "Parser"; Include "VerbLib";
            #include "parts/deep";
            Include ">side"; Include "../Shared/all.h"; Include "../Shared/none.h";
            Include "new"; Include "language__"; Include "odd.txt";
            ! Include "a";
            Constant X = "
            Include 'b'; ! ";
            Constant Y = '"'; Include "c";
            Constant Z = '!'; Include "NEW.h";
            """, _ => null, () => null);
        Assert.Equal([project, bench.At("Game\\parts\\deep.h"), bench.At("Game\\near.h"), bench.At("Game\\side.inf"), bench.At("Shared\\all.h")], game.Files);
        Assert.Equal([bench.At("Game\\parts\\deeper.h"), bench.At("Game\\new.h"), bench.At("Game\\c.h")], game.Missing);
        // PunyInform's extensions are its own.
        Assert.Empty(Six.Survey(project, "Include \"globals\";\nInclude \"puny\";\nInclude \"ext_menu\";\n", _ => null, () => null).Missing);
    }

    [Fact]
    public void CalmAdventureFilesAreFoundAsTheCompilerFindsThem()
    {
        using var bench = new Bench();
        var project = bench.At("Game\\Cave.cas");
        // The last is in the main folder, and so needs "../".
        bench.Write("Game\\top.cai", "");
        bench.Write("Game\\parts\\deep.cai", "use near.cai\nuse top.cai\n");
        bench.Write("Game\\parts\\near.cai", "use stdlib.cai\n");
        var library = bench.At("library");
        bench.Write("library\\stdlib.cai", "");
        const string source = "use stdlib.cai\r\n  use parts/deep.cai // here\r\nuse new.cai\r\n// use a.cai\r\nuse the lamp\r\nuse near.cai\r\n";
        var game = Calm.Survey(project, source, _ => null, () => library);
        Assert.Equal([project, bench.At("Game\\parts\\deep.cai"), bench.At("Game\\parts\\near.cai")], game.Files);
        Assert.Equal([bench.At("Game\\new.cai"), bench.At("Game\\near.cai")], game.Missing);
        // With no library to look in, any of them may be its own.
        Assert.Empty(Calm.Survey(project, source, _ => null, () => null).Missing);
    }

    [Fact]
    public void AFileIsPutInAndTakenOut()
    {
        Assert.Equal(Cave6.Replace("Include \"rooms\";\n", "Include \"rooms\";\nInclude \"parts/pit\";\n"), Six.With(Cave6, "parts/pit.h"));
        Assert.Equal("Include \"pit.inf\";\nInclude \"Grammar\";\n", Six.With("Include \"Grammar\";\n", "pit.inf"));
        Assert.Equal("[ Main; ];\nInclude \"pit\";\n", Six.With("[ Main; ];", "pit.h"));
        // Not where it would be compiled only sometimes.
        Assert.Equal("Include \"a\";\nInclude \"pit\";\n#Ifdef DEBUG;\nInclude \"b\";\n#Endif;\n", Six.With("Include \"a\";\n#Ifdef DEBUG;\nInclude \"b\";\n#Endif;\n", "pit.h"));
        Assert.Equal(CaveCalm.Replace("// mine\n", "// mine\nuse pit.cai\n"), Calm.With(CaveCalm, "pit.cai"));

        Assert.Equal(Cave6.Replace("Include \"rooms\";\n", ""), Six.Without("C:\\g\\Cave.inf", "C:\\g\\Cave.inf", Cave6, "C:\\g\\rooms.h"));
        Assert.Equal("X;  Y;", Six.Without("C:\\g\\Cave.inf", "C:\\g\\sub\\a.h", "X; Include \"rooms\"; Y;", "C:\\g\\rooms.h"));
        Assert.Equal(CaveCalm.Replace("use rooms.cai // mine\n", ""), Calm.Without("C:\\g\\Cave.cas", "C:\\g\\Cave.cas", CaveCalm, "C:\\g\\rooms.cai"));
    }

    [Theory]
    [InlineData("Cave.inf", Cave6, "rooms.h", "Include \"maze\";", "maze.h", "Include \"pit\";\n")]
    [InlineData("Cave.cas", CaveCalm, "rooms.cai", "use maze.cai", "maze.cai", "use pit.cai\n")]
    public void TheListFollowsWhatIsIncludedAndMakesWhatIsNot(string main, string source, string rooms, string line, string maze, string pitLine)
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        var pit = "pit" + Path.GetExtension(rooms);
        bench.Write(rooms, "\n");
        ui.Spawn("Intfic", bench.Write(main, source));
        ui.Press("shift+tab"); ui.Expect($"Files list {main} with help");
        ui.Press("delete"); ui.Expect("A game has to have its main file.");
        ui.Press("down"); ui.Expect(rooms);
        ui.Press("enter"); ui.Expect($"{rooms} edit multi line blank with help");
        // From a file that is not the main one.
        ui.Type(line);
        ui.Press("ctrl+s"); ui.Expect($"Saved. Created {maze}.");
        Assert.Equal(line + "\n", bench.Read(rooms));
        Assert.Equal("", bench.Read(maze));
        Assert.Equal(source, bench.Read(main));
        ui.Press("ctrl+pagedown"); ui.Expect($"{maze} edit multi line blank with help");
        ui.Press("ctrl+pagedown"); ui.Expect("Last file");

        ui.Press("ctrl+n"); ui.Expect("edit blank");
        ui.Type("pit"); ui.Press("enter");
        Assert.Equal(pit, bench.Source.Name);
        ui.Press("shift+tab"); ui.Press("home"); ui.Press("enter");
        Assert.Contains(pitLine, bench.Source.Text);
        ui.Press("f5"); ui.Expect("Compiling");
        ui.Until(() => bench.Stories.Count == 1, "the game to start");
        Assert.Contains(pitLine, bench.Read(main));

        // Taking one out takes out the line, and what only it included.
        ui.Press("alt+s"); ui.Press("shift+tab"); ui.Press("home"); ui.Press("down"); ui.Expect(rooms);
        ui.Press("delete");
        ui.Press("home"); ui.Press("down"); ui.Expect(pit);
        ui.Press("home"); ui.Press("enter");
        Assert.DoesNotContain("rooms", bench.Source.Text);
        Assert.True(File.Exists(bench.At(rooms)));
        ui.Press("ctrl+pagedown"); ui.Press("ctrl+pagedown"); ui.Expect("Last file");
    }

    [Fact]
    public void AnErrorGoesToTheFileItIsIn()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        var rooms = bench.Write("rooms.h", "! one\nObject;\n");
        ui.Spawn("Intfic", bench.Write("Cave.inf", Cave6));
        bench.Compiler.Results.Enqueue(new BuildResult(null, [new Problem(2, "No.", rooms), new Problem(6, "Nor this.")]));
        ui.Press("f5");
        ui.UntilHeard(s => s.Contains("error"), "the errors");
        ui.Expect("2 errors edit read only multi line rooms.h, line 2: No.");
        ui.Press("escape"); ui.Expect("rooms.h edit multi line Object; with help");
        ui.Press("f8"); ui.Expect("Line 6: Nor this.", "Cave.inf edit multi line [ Initialise; ]; with help");
    }

    [Fact]
    public void SettingsAreInTheMainFileAndTheTitleWhereItIs()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        bench.Write("rooms.h", "Constant Story \"Deep\";\n");
        ui.Spawn("Intfic", bench.Write("Cave.inf", Cave6.Replace("Constant Story \"Cave\";\n", "")));
        ui.Press("f7"); ui.Expect("Title edit selected Deep");
        ui.Type("Deeper");
        ui.Press("tab"); ui.Press("tab"); ui.Press("end"); ui.Expect("Glulx, .ulx");
        ui.Press("enter");
        ui.Press("ctrl+s"); ui.Expect("Saved.");
        Assert.Equal("Constant Story \"Deeper\";\n", bench.Read("rooms.h"));
        Assert.StartsWith("!% -G\nInclude \"Parser\";", bench.Read("Cave.inf"));
    }

    [Fact]
    public void SaveAsTakesTheFilesAlongAndAsksBeforeItWritesOverOthers()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        bench.Write("rooms.h", "! rooms\n");
        ui.Spawn("Intfic", bench.Write("Cave.inf", Cave6));
        // In the same folder, both games have the same one.
        ui.Press("ctrl+shift+s"); ui.Press("tab"); ui.Type("Second"); ui.Press("enter");
        ui.Expect("Saved.", "Second.inf edit multi line !% -v8 with help");
        Assert.Equal(Cave6, bench.Read("Second.inf"));

        bench.Write("Other\\rooms.h", "! not these\n");
        ui.Press("ctrl+shift+s"); ui.Press("tab"); ui.Type(bench.At("Other\\Third")); ui.Press("enter");
        ui.Expect("rooms.h already exists. Overwrite? Yes button alt y");
        Assert.Equal("! not these\n", bench.Read("Other\\rooms.h"));
        ui.Press("escape");
        Assert.False(File.Exists(bench.At("Other\\Third.inf")));

        Directory.CreateDirectory(bench.At("New"));
        ui.Press("ctrl+shift+s"); ui.Press("tab"); ui.Type(bench.At("New\\Third")); ui.Press("enter");
        ui.Until(() => File.Exists(bench.At("New\\Third.inf")), "the copy");
        Assert.Equal("! rooms\n", bench.Read("New\\rooms.h"));
    }

    [Fact]
    public void AFileMadeForAnUnsavedGameGivesWayToOneThatIsThere()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        // So the save dialog opens in the sandbox.
        ui.Spawn("Intfic", bench.Write("Cave.inf", "[ Main; ];\n"));
        bench.Write("maze.h", "! the maze\n");
        ui.Spawn("Intfic", "ide:inform6");
        ui.Press("escape"); ui.Expect("Untitled.inf edit multi line !% -v8 with help");
        ui.Press("ctrl+end"); ui.Type("Include \"maze\"; Include \"more\";");
        ui.Press("f5"); ui.Expect("Created maze.h, more.h.", "Compiling");
        ui.Until(() => bench.Stories.Count == 1, "the game to start");
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(bench.Compiler.Requests[0].Project)!, "maze.h")));
        ui.Press("alt+s"); ui.Press("ctrl+s"); ui.Press("tab"); ui.Type("Game"); ui.Press("enter");
        Assert.Equal("! the maze\n", bench.Read("maze.h"));
        Assert.Equal("", bench.Read("more.h"));
        ui.Press("ctrl+pagedown"); ui.Expect("maze.h edit multi line ! the maze with help");
    }

    /// <summary>The real compilers: an empty file is one they take, and a
    /// mistake in a file in a folder is told as being there.</summary>
    [Theory]
    [InlineData("Cave.inf", "Include \"parts/maze\";\n", "parts\\maze.h", "[ Lost; lost(; ];\n")]
    [InlineData("Cave.cas", "use parts/maze.cai\n", "parts\\maze.cai", "wibble wobble\n")]
    public void TheRealCompilersTakeWhatIsMade(string main, string line, string maze, string mistake)
    {
        using var sandbox = new IndexSandbox();
        var compiler = new GameCompiler(sandbox.Path("data"));
        var language = GameLanguage.Of(main)!;
        var path = sandbox.Path(main);
        language.Write(path, language.NewSource + line);
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (_, _) => throw new Exception("No MUD here"), null, _ => compiler));
        ui.Spawn("Intfic", path);
        ui.Type(" "); ui.Press("backspace");
        ui.Press("f5"); ui.Expect($"Created {maze}.", "Compiling");
        ui.UntilHeard(s => s.Contains("An empty room."), "the game to start", timeoutMs: 30000);
        ui.Press("alt+s"); ui.Press("ctrl+pagedown");
        ui.Type(mistake.TrimEnd());
        ui.Press("f5");
        ui.UntilHeard(s => s.Contains($"{Path.GetFileName(maze)}, line 1: "), "the error", timeoutMs: 30000);
        ui.Press("escape");
        ui.Expect($"{maze} edit multi line {mistake.TrimEnd()} with help");
    }
}
