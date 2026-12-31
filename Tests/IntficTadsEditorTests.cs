using System.Text.Json;
using Lightspeed.Core;
using Lightspeed.Files;
using Lightspeed.Intfic;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The game creator on TADS 3, whose games are several files:
/// the project file, the list, and t3make, faked and real.</summary>
[Collection(IntficTemplateTests.Compilers)]
public sealed class IntficTadsEditorTests
{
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

        public string Write(string name, string text)
        {
            var path = Sandbox.Path(name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return path;
        }

        /// <summary>A game of two sources and a header.</summary>
        public string Cave()
        {
            Write("Cave\\main.t", Main);
            Write("Cave\\rooms.t", Rooms);
            Write("Cave\\my.h", "#define X 1\n");
            return Write("Cave\\Cave.t3m", Makefile);
        }

        public SourceBox Source => (SourceBox)Ui.Shell.Active!.App.FocusedWidget!;

        public void Dispose() { Ui.Dispose(); Sandbox.Dispose(); }
    }

    private const string Makefile = "# mine\n-D LANGUAGE=en_us\n-D MESSAGESTYLE=neu\n-o Cave.t3\n-source reflect\n-lib system\n-lib adv3/adv3\n-source main\n-source rooms\n\n-res\nGameInfo.txt\n\n[Config:devsys]\n-source nothing\n";
    private const string Main = "#charset \"utf-8\"\n#include <adv3.h>\n#include <en_us.h>\n\nversionInfo: GameID\n\tname = 'Cave'\n\tbyline = 'by Viv'\n;\n";
    private const string Rooms = "#charset \"utf-8\"\n#include <adv3.h>\n\nlab: Room 'Lab'\n\t\"Plain. \"\n;\n";

    [Fact]
    public void AMakefileIsReadAsT3makeReadsIt()
    {
        var parts = TadsProject.Read("# -D no\n-DA=1 -D B=2\r\n-cs utf-8 -w1 -w-3 -Fs \"my files\" -FC\n-lib adv3/adv3 -x banner\n\"has \"\"quotes\"\"\" ext.tl\n-res\npic.jpg\n[config:x]\n-res no\n");
        Assert.Equal([("-D", "A=1"), ("-D", "B=2"), ("-cs", "utf-8"), ("-w1", null), ("-w-", "3"), ("-Fs", "my files"), ("-FC", null)],
            parts.Options.Select(o => (o.Option, o.Word)));
        Assert.Equal([("adv3/adv3", true), ("has \"quotes\"", false), ("ext.tl", true)], parts.Modules.Select(m => (m.Name, m.Library)));
        Assert.Equal(["-lib", "adv3/adv3", "-x", "banner", "has \"quotes\"", "ext.tl"], parts.ModuleWords);
        Assert.Equal(["pic.jpg"], parts.Resources);
    }

    [Fact]
    public void AMakefilesChangesLeaveTheRestAlone()
    {
        using var bench = new Bench();
        var project = bench.Cave();
        string At(string name) => bench.Sandbox.Path("Cave\\" + name);
        Assert.Equal([At("main.t"), At("rooms.t"), At("my.h")], TadsProject.Files(project, Makefile));
        Assert.Equal(Makefile.Replace("-source rooms\n", "-source rooms\n-source \"the pit\"\n"), TadsProject.Add(Makefile, "the pit", library: false));
        Assert.Equal(Makefile.Replace("-source main\n", ""), TadsProject.Remove(project, Makefile, At("main.t")));
        Assert.Equal(Makefile.Replace("main\n-source rooms", "rooms\n-source main"), TadsProject.Swap(project, Makefile, At("rooms.t"), At("main.t")));
        Assert.Equal(Makefile.Replace("Cave.t3", "\"Deep Cave.t3\""), TadsProject.Moved(project, bench.Sandbox.Path("Deep Cave\\Deep Cave.t3m"), Makefile));
        Assert.Equal("-source a\n", TadsProject.Add("", "a", library: false));
    }

    [Fact]
    public void ASourceFindsItsProject()
    {
        using var bench = new Bench();
        var project = bench.Cave();
        Assert.Equal(project, TadsProject.Locate(bench.Sandbox.Path("Cave\\rooms.t")));
        Assert.Equal(bench.Sandbox.Path("Cave\\other.t3m"), TadsProject.Locate(bench.Write("Cave\\other.t", "")));
        // One of its name that has nothing to do with it is left alone.
        bench.Write("Cave\\other.t3m", "-source main\n");
        Assert.Null(TadsProject.Locate(bench.Sandbox.Path("Cave\\other.t")));
    }

    [Fact]
    public void TheListShowsTheBoxOfTheFileTheCursorIsOn()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        ui.Spawn("Intfic", bench.Cave());
        ui.Expect("Cave, Intfic", "main.t edit multi line #charset \"utf-8\" with help");
        ui.Press("shift+tab"); ui.Expect("Files list main.t with help");
        ui.Press("down"); ui.Expect("rooms.t");
        ui.Press("tab"); ui.Expect("rooms.t edit multi line #charset \"utf-8\" with help");
        Assert.Equal(Rooms, bench.Source.Text);
        ui.Press("shift+tab"); ui.Press("down"); ui.Expect("my.h");
        ui.Press("down"); ui.Expect("Cave.t3m");
        ui.Press("enter"); ui.Expect("Cave.t3m edit multi line # mine with help");
        ui.Press("ctrl+pageup"); ui.Expect("my.h edit multi line #define X 1 with help");
        ui.Press("ctrl+pagedown"); ui.Press("ctrl+pagedown"); ui.Expect("Last file");
        // One box is in the ring, whichever it is.
        ui.Press("tab"); ui.Expect("console input blank");
        // Opening a source opens its project there.
        ui.Spawn("Intfic", bench.Sandbox.Path("Cave\\rooms.t"));
        ui.Expect("Cave, Intfic", "rooms.t edit multi line #charset \"utf-8\" with help");
    }

    [Fact]
    public void ShiftSpaceListsNamesAndPutsOneIn()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        bench.Cave();
        ui.Spawn("Intfic", bench.Sandbox.Path("Cave\\rooms.t"));
        ui.Press("ctrl+end"); ui.Press("up"); ui.Press("enter"); ui.Press("up");
        ui.Type("\troomDark");
        ui.Press("shift+space");
        ui.Expect("list roomDarkDesc, inherited method of Thing in thing.t 1 of 3 filter roomdark");
        ui.Press("down"); ui.Expect("roomDarkName, inherited property of Thing in thing.t 2 of 3");
        ui.Press("escape");
        Assert.Equal(Rooms.Replace("\n;", "\n\troomDark\n;"), bench.Source.Text);
        ui.Press("shift+space"); ui.Press("down"); ui.Press("enter");
        ui.Expect("our interior room name when we're in the dark", "rooms.t edit multi line \troomDarkName with help");
        Assert.Equal(Rooms.Replace("\n;", "\n\troomDarkName\n;"), bench.Source.Text);
        Assert.Equal("*Cave, Intfic", ui.Shell.Active!.Name);
        // One undo takes it back, and typing goes on after it.
        ui.Press("ctrl+z");
        Assert.Equal(Rooms.Replace("\n;", "\n\troomDark\n;"), bench.Source.Text);
        ui.Press("ctrl+y");
        ui.Type(" = 'A'");
        Assert.Contains("\troomDarkName = 'A'\n", bench.Source.Text);
        ui.Press("left"); ui.Press("shift+space");
        Assert.Contains("\troomDarkName = 'A '\n", bench.Source.Text);
        ui.Press("end"); ui.Type(" zzqqx"); ui.Press("shift+space"); ui.Expect("No names match zzqqx");
    }

    [Fact]
    public void ObjectsAndBlocksIndentAndTheirEndsGoBack()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        ui.Spawn("Intfic", bench.Write("cave.t", ""));
        bench.Source.Text = "";
        ui.Type("lab: Room 'Lab'");
        ui.Press("enter"); ui.Expect("new line", "1 tab");
        ui.Type("\"A } here; \"");
        ui.Press("enter"); ui.Expect("new line");
        ui.Type("roomBeforeAction()");
        ui.Press("enter"); ui.Expect("new line");
        ui.Type("{");
        ui.Press("enter"); ui.Expect("new line", "2 tabs");
        // In a block, a semicolon is only a statement.
        ui.Type(";");
        ui.Press("enter"); ui.Expect("new line");
        ui.Type("}"); ui.Expect("right brace", "1 tab");
        ui.Press("enter"); ui.Expect("new line");
        ui.Type(";"); ui.Expect("semicolon", "No tabs");
        ui.Press("enter"); ui.Expect("new line");
        // The whole of one on a line has nothing to go under it.
        ui.Type("+ Thing 'lamp';");
        ui.Press("enter"); ui.Expect("new line");
        ui.Type("+ me: Actor");
        ui.Press("enter"); ui.Expect("Actor new line", "1 tab");
        ui.Type(";"); ui.Expect("semicolon", "No tabs");
        Assert.Equal("lab: Room 'Lab'\n\t\"A } here; \"\n\troomBeforeAction()\n\t{\n\t\t;\n\t}\n;\n+ Thing 'lamp';\n+ me: Actor\n;", bench.Source.Text);
        Assert.Equal(bench.Source.Length, bench.Source.CursorPosition);
    }

    [Fact]
    public void AnObjectThatEndsAtTheEndOfALineGoesBackAtEnter()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        ui.Spawn("Intfic", bench.Write("cave.t", ""));
        bench.Source.Text = "";
        ui.Type("+ lamp: Thing 'lamp'");
        ui.Press("enter"); ui.Expect("new line", "1 tab");
        ui.Type("dobjFor(Take) {");
        ui.Press("enter"); ui.Expect("new line", "2 tabs");
        ui.Type("x();");
        ui.Press("enter"); ui.Expect("new line");
        ui.Type("}"); ui.Expect("right brace", "1 tab");
        ui.Press("enter"); ui.Expect("new line");
        ui.Type("\"It's lit; for now. \"; // the end");
        ui.Press("enter"); ui.Expect("end new line", "No tabs");
        Assert.Equal("+ lamp: Thing 'lamp'\n\tdobjFor(Take) {\n\t\tx();\n\t}\n\t\"It's lit; for now. \"; // the end\n", bench.Source.Text);
    }

    [Theory]
    [InlineData("lab: Room", true)]
    [InlineData("+ Thing 'lamp'", true)]
    [InlineData("class Lamp: Thing // lit", true)]
    [InlineData("modify Thing", true)]
    [InlineData("replace foo(x)", false)]
    [InlineData("default:", false)]
    [InlineData("// lab: Room", false)]
    [InlineData("lab: Room;", false)]
    [InlineData("\tname = 'x'", false)]
    public void AnObjectsFirstLineIsKnown(string line, bool begins) => Assert.Equal(begins, new Tads3Language().Begins("x;\n" + line));

    [Theory]
    [InlineData("a()\n{\n\t'}'; // }\n\t}", 4)]
    [InlineData("a()\n{\n\t\"text }", null)]
    [InlineData("}", null)]
    [InlineData("lab: Room\n\t;", 0)]
    [InlineData("lab: Room\n;\n\t;", null)]
    [InlineData(";", null)]
    public void AnEndFindsWhatItEnds(string source, int? opened) => Assert.Equal(opened, new Tads3Language().Opened(source));

    [Fact]
    public void EachFileKeepsItsOwnTextAndOnlyWhatChangedIsWritten()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        ui.Spawn("Intfic", bench.Cave());
        ui.Type("x");
        ui.Press("ctrl+pagedown"); ui.Type("y");
        Assert.Equal("*Cave, Intfic", ui.Shell.Active!.Name);
        var header = bench.Sandbox.Path("Cave\\my.h");
        File.WriteAllText(header, "changed elsewhere");
        ui.Press("ctrl+s"); ui.Expect("Saved.");
        Assert.Equal("Cave, Intfic", ui.Shell.Active!.Name);
        Assert.Equal("x" + Main, File.ReadAllText(bench.Sandbox.Path("Cave\\main.t")));
        Assert.Equal("y" + Rooms, File.ReadAllText(bench.Sandbox.Path("Cave\\rooms.t")));
        Assert.Equal("changed elsewhere", File.ReadAllText(header));
        ui.Press("ctrl+z");
        Assert.Equal(Rooms, bench.Source.Text);
        ui.Press("ctrl+pageup");
        Assert.Equal("x" + Main, bench.Source.Text);
    }

    [Fact]
    public void FilesAreMadeMovedAndRemoved()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        var project = bench.Cave();
        ui.Spawn("Intfic", project);
        ui.Press("ctrl+n"); ui.Expect("edit blank");
        ui.Type("rooms"); ui.Press("enter"); ui.Expect("rooms.t already exists.");
        ui.Press("ctrl+a"); ui.Type("pit"); ui.Press("enter");
        Assert.Equal("#charset \"utf-8\"\n\n#include <adv3.h>\n#include <en_us.h>\n\n", bench.Source.Text);
        Assert.Equal("pit.t", bench.Source.Name);
        Assert.Equal("*Cave, Intfic", ui.Shell.Active!.Name);
        ui.Press("shift+tab"); ui.Expect("Files list pit.t with help");
        ui.Press("alt+down"); ui.Expect("Bottom");
        ui.Press("alt+up"); ui.Expect("Above rooms.t");
        ui.Press("down"); ui.Expect("rooms.t");
        ui.Press("delete"); ui.Expect("my.h");
        ui.Press("delete"); ui.Expect("Header files are listed as long as they are in the game's folder.");
        ui.Press("tab"); ui.Press("ctrl+s"); ui.Expect("Saved.");
        Assert.Equal(Makefile.Replace("-source rooms", "-source pit"), File.ReadAllText(project));
        Assert.True(File.Exists(bench.Sandbox.Path("Cave\\rooms.t")));
        // The project file is the user's to edit, and the list follows.
        ui.Press("ctrl+pagedown"); ui.Expect("Cave.t3m edit multi line # mine with help");
        bench.Source.Text = Makefile;
        ui.Type("#"); ui.Press("ctrl+s");
        ui.Press("shift+tab"); ui.Press("home"); ui.Press("down"); ui.Expect("rooms.t");
        ui.Press("down"); ui.Expect("my.h");
    }

    [Fact]
    public void WhatTheFilesIncludeIsPartOfTheGame()
    {
        using var bench = new Bench();
        var project = bench.Cave();
        string At(string name) => bench.Sandbox.Path("Cave\\" + name);
        bench.Write("Cave\\parts\\deep.t", "#include \"deep.h\"\n#include \"my.h\"\n#include \"new.h\"\n");
        bench.Write("Cave\\parts\\deep.h", "");
        bench.Write("Shared\\all.h", "");
        bench.Write("Cave\\main.t", """
            #include <adv3.h>
            #include "en_us.h"
            #include "parts/deep.t"
              # include "maze.t"
            #include "../Shared/all.h"
            #include "../Shared/none.h"
            #include <angle.h>
            #include "halfway"
            // #include "a.h"
            /*
            #include "b.h"
            */
            x = "
            #include "c.h"
            ";
            """);
        // The library's own, a slip in an option, and a source to come.
        var makefile = Makefile.Replace("-source rooms\n", "-source rooms\n-source the/pit\n-source \"a?b\"\nX=1\n");
        var game = TadsProject.Survey(project, makefile, _ => null);
        Assert.Equal([At("main.t"), At("rooms.t"), At("parts\\deep.t"), At("my.h"), At("parts\\deep.h"), bench.Sandbox.Path("Shared\\all.h")], game.Files);
        Assert.Equal([At("the\\pit.t"), At("maze.t"), At("parts\\new.h")], game.Missing);
        Assert.Equal(project, TadsProject.Locate(At("parts\\deep.t")));
        // As it is in the editor, when it is there.
        Assert.Equal([At("d.h")], TadsProject.Survey(project, Makefile, path => path == At("main.t") ? "#include \"d.h\"\n" : null).Missing);
        // adv3Lite's headers are beside its library file.
        Assert.Empty(TadsProject.Survey(project, TadsProject.New("Cave", "main", TadsLibrary.Adv3Lite),
            path => path == At("main.t") ? "#include \"advlite.h\"\n" : null).Missing);
    }

    [Fact]
    public void FilesTheGameNamesAreCreatedWhenItIsSaved()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        var project = bench.Cave();
        ui.Spawn("Intfic", project);
        ui.Press("ctrl+end");
        ui.Type("#include \"maze.t\""); ui.Press("enter"); ui.Type("#include \"defs.h\""); ui.Press("enter");
        ui.Press("ctrl+s"); ui.Expect("Saved. Created maze.t, defs.h.");
        Assert.Equal("#charset \"utf-8\"\n\n#include <adv3.h>\n#include <en_us.h>\n#include \"defs.h\"\n\n", File.ReadAllText(bench.Sandbox.Path("Cave\\maze.t")));
        Assert.Equal("#charset \"utf-8\"\n\n", File.ReadAllText(bench.Sandbox.Path("Cave\\defs.h")));
        Assert.Equal(Makefile, File.ReadAllText(project));
        Assert.Equal("Cave, Intfic", ui.Shell.Active!.Name);
        ui.Press("shift+tab"); ui.Expect("Files list main.t with help");
        ui.Press("down"); ui.Press("down"); ui.Expect("maze.t");
        ui.Press("alt+up"); ui.Expect("Only source files that the project file lists can be moved.");
        ui.Press("delete"); ui.Expect("This file is listed because another one includes it.");
        ui.Press("down"); ui.Expect("defs.h");
        // Only once, and the project file names them too.
        ui.Press("end"); ui.Press("enter");
        bench.Source.Text = Makefile.Replace("-source rooms\n", "-source rooms\n-source pit\n");
        ui.Type("#");
        ui.Press("f5"); ui.Expect("Created pit.t.", "Compiling");
        ui.Until(() => bench.Stories.Count == 1, "the game to start");
        Assert.True(File.Exists(bench.Sandbox.Path("Cave\\pit.t")));
        // One that is no longer included goes from the list, and not from the disk.
        ui.Press("shift+tab"); ui.Press("ctrl+pageup"); ui.Press("ctrl+pageup"); ui.Press("ctrl+pageup");
        ui.Press("ctrl+pageup"); ui.Press("ctrl+pageup"); ui.Press("ctrl+pageup"); ui.Press("ctrl+pageup");
        Assert.Equal("main.t", bench.Source.Name);
        bench.Source.Text = Main;
        ui.Press("ctrl+home"); ui.Type(" "); ui.Press("ctrl+s"); ui.Expect("Saved.");
        ui.Press("shift+tab"); ui.Press("home"); ui.Press("down"); ui.Press("down"); ui.Expect("pit.t");
        ui.Press("down"); ui.Expect("defs.h");
        Assert.True(File.Exists(bench.Sandbox.Path("Cave\\maze.t")));
    }

    [Fact]
    public void AnUnsavedGamesNewFilesGoWithItWhenItIsSaved()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        // So the save dialog opens in the sandbox.
        ui.Spawn("Intfic", bench.Cave());
        ui.Spawn("Intfic", "ide:tads3");
        ui.Press("escape");
        ui.Type("#include \"parts/defs.h\""); ui.Press("enter");
        ui.Press("f5"); ui.Expect("Created parts\\defs.h.", "Compiling");
        ui.Until(() => bench.Stories.Count == 1, "the game to start");
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(bench.Compiler.Requests[0].Project)!, "parts", "defs.h")));
        ui.Press("f5"); ui.Expect("Compiling");
        ui.Until(() => bench.Stories.Count == 2, "the game to start again");
        ui.Press("shift+tab"); ui.Press("ctrl+pagedown"); ui.Type("// mine");
        ui.Press("ctrl+s"); ui.Press("tab"); ui.Type("Pit"); ui.Press("enter");
        Assert.StartsWith("// mine", File.ReadAllText(bench.Sandbox.Path("Pit\\parts\\defs.h")));
    }

    [Fact]
    public void ANewGameGetsAFolderOfItsOwn()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        // So the save dialog opens in the sandbox.
        ui.Spawn("Intfic", bench.Cave());
        ui.Spawn("Intfic", "ide:tads3");
        ui.Expect("Untitled, Intfic", "list adv3, the standard library");
        ui.Press("escape"); ui.Expect("main.t edit multi line #charset \"utf-8\" with help");
        ui.Press("ctrl+s");
        ui.Press("tab"); ui.Expect("File name edit selected Untitled");
        ui.Type("Pit"); ui.Press("enter");
        ui.Press("f5");
        ui.Until(() => bench.Stories.Count == 1, "the game to start");
        var project = bench.Sandbox.Path("Pit\\Pit.t3m");
        Assert.Equal(project, Assert.Single(bench.Compiler.Requests).Project);
        Assert.Equal("Pit.t3", Path.GetFileName(bench.Stories[0]));
        ui.Press("shift+tab");
        Assert.Equal(TadsProject.New("Pit", "main"), File.ReadAllText(project));
        Assert.StartsWith("#charset", File.ReadAllText(bench.Sandbox.Path("Pit\\main.t")));
        Assert.Equal("Pit, Intfic", ui.Shell.Active!.Name);
        // A copy takes every file with it.
        bench.Write("Pit\\my.h", "h");
        ui.Press("ctrl+pagedown"); ui.Press("ctrl+pageup"); ui.Press("ctrl+s");
        ui.Press("ctrl+shift+s"); ui.Press("tab"); ui.Type("Deep Pit"); ui.Press("enter"); ui.Expect("Saved.", "main.t edit multi line #charset \"utf-8\" with help");
        Assert.Equal(["Deep Pit.t3m", "main.t", "my.h"], Directory.GetFiles(bench.Sandbox.Path("Deep Pit")).Select(Path.GetFileName).Order());
        Assert.Equal(TadsProject.New("Deep Pit", "main"), File.ReadAllText(bench.Sandbox.Path("Deep Pit\\Deep Pit.t3m")));
    }

    [Fact]
    public void Adv3LiteStartsFromAFileOfAnotherName()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        ui.Spawn("Intfic", bench.Cave());
        ui.Spawn("Intfic", "ide:tads3");
        ui.Press("down"); ui.Expect("adv3Lite, a lighter library");
        ui.Press("enter"); ui.Expect("start.t edit multi line #charset \"utf-8\" with help");
        ui.Press("ctrl+s");
        ui.Press("tab"); ui.Type("Lite"); ui.Press("enter");
        Assert.Equal(TadsProject.New("Lite", "start", TadsLibrary.Adv3Lite), File.ReadAllText(bench.Sandbox.Path("Lite\\Lite.t3m")));
        Assert.Contains("#include <advlite.h>", File.ReadAllText(bench.Sandbox.Path("Lite\\start.t")));
    }

    [Fact]
    public void AnUnsavedGameIsCompiledWithAllItsFilesAndItsErrorsAreFound()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        // So the save dialog opens in the sandbox.
        ui.Spawn("Intfic", bench.Cave());
        ui.Spawn("Intfic", "ide:tads3");
        ui.Press("escape");
        ui.Type("// mine"); ui.Press("enter");
        ui.Press("f5"); ui.Expect("Compiling");
        ui.Until(() => bench.Stories.Count == 1, "the game to start");
        var draft = bench.Compiler.Requests[0].Project;
        var folder = Path.GetDirectoryName(draft)!;
        Assert.Equal(TadsProject.New("Untitled", "main"), File.ReadAllText(draft));
        Assert.StartsWith("// mine\n#charset", File.ReadAllText(Path.Combine(folder, "main.t")));
        Assert.Equal(Path.Combine(folder, "Build"), bench.Compiler.Requests[0].Folder);
        Assert.Equal("*Untitled, Intfic", ui.Shell.Active!.Name);

        bench.Compiler.Results.Enqueue(new BuildResult(null, [new Problem(4, "No.", Path.Combine(folder, "main.t"))]));
        ui.Press("f5");
        ui.UntilHeard(s => s.Contains("error"), "the errors");
        ui.Press("escape"); ui.Expect("main.t edit multi line #include <adv3.h> with help");
        // Still, once it is somewhere else.
        ui.Press("ctrl+s"); ui.Press("tab"); ui.Type("Pit"); ui.Press("enter");
        ui.Press("ctrl+home");
        ui.Press("f8"); ui.Expect("main.t, line 4: No.", "#include <adv3.h>");
    }

    [Fact]
    public void ALooseSourceIsBuiltOnTheLibraryItIncludes()
    {
        Assert.Same(TadsLibrary.Adv3, TadsLibrary.Of(Main));
        Assert.Same(TadsLibrary.Adv3Lite, TadsLibrary.Of("#include <tads.h>\n#include \"advlite.h\"\n"));
        Assert.Same(TadsLibrary.None, TadsLibrary.Of("#include <tads.h>\nmain(args) { }\n"));
        Assert.Equal("-o g.t3\n-FC\n-Fy obj\n-Fo obj\n\n-source reflect\n-lib system\n-source g\n", TadsProject.New("g", "g", TadsLibrary.None));
    }

    [Fact]
    public void ALooseSourceGetsAProjectBesideItWhenItIsSaved()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        ui.Spawn("Intfic", bench.Write("old.t", Main));
        ui.Expect("*old, Intfic", "old.t edit multi line #charset \"utf-8\" with help");
        Assert.False(File.Exists(bench.Sandbox.Path("old.t3m")));
        ui.Press("f5");
        ui.Until(() => bench.Stories.Count == 1, "the game to start");
        Assert.Equal(TadsProject.New("old", "old"), File.ReadAllText(bench.Sandbox.Path("old.t3m")));
    }

    [Fact]
    public void AnErrorGoesToItsFile()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        ui.Spawn("Intfic", bench.Cave());
        bench.Compiler.Results.Enqueue(new BuildResult(null, [
            new Problem(4, "No.", bench.Sandbox.Path("Cave\\rooms.t")), new Problem(6, "Nor this.", bench.Sandbox.Path("Cave\\main.t")), new Problem(null, "Nor that.")]));
        ui.Press("f5");
        ui.UntilHeard(s => s.Contains("error"), "the errors");
        ui.Expect("3 errors edit read only multi line rooms.t, line 4: No.");
        ui.Press("escape"); ui.Expect("rooms.t edit multi line lab: Room 'Lab' with help");
        ui.Press("f8"); ui.Expect("main.t, line 6: Nor this.", "main.t edit multi line \tname = 'Cave' with help");
    }

    [Fact]
    public void SettingsAreTheTitleAndBylineWhicheverFileTheyAreIn()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        ui.Spawn("Intfic", bench.Cave());
        ui.Press("ctrl+pagedown");
        ui.Press("f7"); ui.Expect("Title edit selected Cave");
        ui.Type("Viv's Cave");
        ui.Press("tab"); ui.Expect("Byline edit selected by Viv This is printed under the title, and usually says who wrote the game");
        ui.Press("tab"); ui.Expect("Save button");
        ui.Press("enter"); ui.Expect("rooms.t edit multi line #charset \"utf-8\" with help");
        ui.Press("ctrl+pageup");
        Assert.Equal(Main.Replace("'Cave'", "'Viv\\'s Cave'"), bench.Source.Text);
        var tads = new Tads3Language();
        Assert.Equal(("Viv's Cave", "by Viv"), tads.Details(bench.Source.Text));
        Assert.Equal(("A", "B\nC"), tads.Details(tads.ChangeDetails("#include <adv3.h>\nx: Thing;\n", "A", "B\nC")));
    }

    [Fact]
    public void ObjectsClassesAndFunctionsAreListed() => Assert.Equal(
        [(2, "lab: Room 'The Lab' 'the lab'"), (6, "+ lamp: Thing 'brass lamp' 'brass lamp'"), (9, "++ Decoration 'wick' 'wick'"),
            (11, "class Pit: Room"), (14, "modify Thing"), (17, "helper function")],
        new Tads3Language().Outline(string.Join('\n',
            "/* not: Thing", "no: Thing */", "lab: Room 'The Lab' 'the lab' // here", "\t\"It's <<say(\"plain\")>>.", "fake: Thing \"", ";",
            "+ lamp: Thing 'brass lamp' 'brass lamp'", "\tdesc = \"Bright. \"", ";", "++ Decoration 'wick' 'wick';", "",
            "class Pit: Room", "\tx = 1", ";", "modify Thing", "\ty = 2", ";", "helper(a, b)", "{", "\treturn a;", "}", "helper(1, 2);")));

    [Fact]
    public void ASourceStaysInTheCharacterSetItNames()
    {
        using var bench = new Bench();
        var tads = new Tads3Language();
        var path = bench.Sandbox.Path("old.t");
        File.WriteAllBytes(path, [.. "#charset \"cp1250\"\n"u8, 0xB3]);
        Assert.Equal("#charset \"cp1250\"\n\u0142", tads.Read(path));
        tads.Write(path, "#charset \"cp1250\"\n\u0142\u0142");
        Assert.Equal([0xB3, 0xB3], File.ReadAllBytes(path)[^2..]);
        var failure = Assert.Throws<IOException>(() => tads.Write(path, "#charset \"cp1250\"\n\u0436"));
        Assert.Contains("cp1250, which has no \u0436", failure.Message);
        Assert.Equal([0xB3, 0xB3], File.ReadAllBytes(path)[^2..]);
        tads.Write(path, "\u0436");
        Assert.Equal("\u0436", tads.Read(path));
    }

    [Fact]
    public void ProblemsAreReadFromWhatT3makeSays()
    {
        var problems = TadsCompiler.Problems("\"rooms (2).t\"(12): error: expected ')'\n\"rooms (2).t\"(12): error: expected ')'\n\"a.t\"(3): warning: odd\nRuntime error: nil\n--> a.t, line 4\nfatal error: unhandled exception during preinit\nErrors:   2\nWarnings: 1\n", "C:\\g");
        Assert.Equal([(new Problem(12, "Expected ')'", "C:\\g\\rooms (2).t"), false), (new Problem(3, "Warning: Odd", "C:\\g\\a.t"), true),
            (new Problem(null, "Unhandled exception during preinit\nRuntime error: nil\n--> a.t, line 4"), false)], problems);
    }

    /// <summary>Compiled without care for how old its C++ is, t3make
    /// crashes on this (native\build-t3make.ps1).</summary>
    [Fact]
    public void TheRealCompilerTakesAGrammarOfTheGamesOwn()
    {
        using var bench = new Bench();
        var tads = new Tads3Language();
        bench.Write("g.t", "#include <tads.h>\n#include <gramprod.h>\ndictionary d;\ngrammar a(b): 'x'->y_ : object\n;\nmain(args) { }\n");
        var project = bench.Write("g.t3m", "-lib system\n-source g\n");
        var built = new GameCompiler(bench.Sandbox.Path("data")).Build(
            new BuildRequest(project, tads.Settings(project, ""), tads.BuildFolder(project, bench.Sandbox.Path("data"))), default);
        Assert.Null(built.Failure);
        Assert.Empty(built.Problems);
        Assert.NotNull(built.Story);
    }

    /// <summary>As Eric Eve's own games name it, and an extension.</summary>
    [Fact]
    public void Adv3LiteIsFoundWithoutItsFolder()
    {
        using var bench = new Bench();
        var tads = new Tads3Language();
        bench.Write("Game\\start.t", tads.Templates[1].Source);
        var project = bench.Write("Game\\Game.t3m", "-D LANGUAGE=english\n-lib system\n-lib adv3Lite\n-source start\n-source fueled\n");
        var game = TadsProject.Survey(project, File.ReadAllText(project), _ => null);
        Assert.Equal([bench.Sandbox.Path("Game\\start.t")], game.Files);
        Assert.Empty(game.Missing);
        var built = new GameCompiler(bench.Sandbox.Path("data")).Build(
            new BuildRequest(project, tads.Settings(project, ""), tads.BuildFolder(project, bench.Sandbox.Path("data"))), default);
        Assert.Null(built.Failure);
        Assert.Empty(built.Problems);
        Assert.NotNull(built.Story);
    }

    /// <summary>The real t3make and its library, in a folder whose name
    /// is not in the system's code page: errors in two files, an export
    /// with its details, and a new game played with an error in it.</summary>
    [Fact]
    public void TheRealCompilerFindsErrorsMakesAGameAndExportsIt()
    {
        using var sandbox = new IndexSandbox();
        var tads = new Tads3Language();
        var compiler = new GameCompiler(sandbox.Path("data"));
        var folder = sandbox.Path("\u0141\u00f3d\u017a (2)");
        var project = Path.Combine(folder, "Cave.t3m");
        var build = tads.BuildFolder(project, sandbox.Path("data"));
        var source = tads.NewSource;
        tads.Write(project, TadsProject.Add(TadsProject.New("Cave", "main"), "the pit", library: false));
        tads.Write(Path.Combine(folder, "main.t"), source);
        void Pit(string text) => tads.Write(Path.Combine(folder, "the pit.t"), tads.NewFile("the pit.t", source) + text);
        BuildResult Build(string? export = null) => compiler.Build(new BuildRequest(project, tads.Settings(project, ""), build, export), default);

        Pit("pit: Room 'Caf\u00e9'\n\t\"\u0416. \"\n\tfoo() { return ; + }\n;\n");
        var bad = Build();
        Assert.Null(bad.Failure);
        Assert.Null(bad.Story);
        Assert.All(bad.Problems, p => Assert.Equal((8, Path.Combine(folder, "the pit.t")), (p.Line, p.File)));
        Assert.NotEmpty(bad.Problems);

        var makefile = tads.Read(project);
        tads.Write(project, TadsProject.Add(makefile, "nowhere", library: true));
        Assert.Contains("nowhere", Assert.Single(Build().Problems).Text);
        tads.Write(project, makefile);

        Pit("pit: Room 'Caf\u00e9'\n\t\"\u0416. \"\n;\nmodify Thing\n\tdobjFor(Jump) { verify() { } }\n;\nDefineIAction(Explode)\n\texecAction() { local x = nil; x.name; }\n;\nVerbRule(Explode) 'explode' : ExplodeAction;\n");
        var target = sandbox.Path("Cave.t3");
        var exported = Build(target);
        Assert.Null(exported.Failure);
        Assert.Empty(exported.Problems);
        Assert.Equal(target, exported.Story);
        var id = source.Split('\n').First(l => l.Contains("IFID")).Split('\'')[1];
        Assert.Equal(id, StoryId.Of(target), ignoreCase: true);
        // Nothing of a build's is left among the author's files.
        Assert.Equal(["Cave.t3m", "main.t", "the pit.t"], Directory.GetFileSystemEntries(folder).Select(Path.GetFileName).Order());

        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (_, _) => throw new Exception("No MUD here"), null, _ => compiler));
        ui.Spawn("Intfic", project);
        ui.Press("f5");
        ui.UntilHeard(s => s.Contains("An empty room."), "the game to start", timeoutMs: 30000);
        // An error in a running game says where it is.
        ui.Type("explode"); ui.Press("enter");
        ui.UntilHeard(s => s.Contains("the pit.t, line 13"), "the error");
    }
}
