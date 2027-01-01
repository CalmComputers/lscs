using Lightspeed.Core;
using Lightspeed.Intfic;
using Lightspeed.Testing;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The game creator on Dialog: dialog.json and the changes made
/// to it, the list, and the real compiler and Å-machine.</summary>
[Collection(IntficTemplateTests.Compilers)]
public sealed class IntficDialogTests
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

        public string At(string name) => Sandbox.Path("Cave\\" + name);

        public string Write(string name, string text)
        {
            var path = At(name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return path;
        }

        /// <summary>A game as the VS Code extension lays one out: a folder
        /// of sources, and files by name.</summary>
        public string Cave()
        {
            Write("main\\b.dg", "#b\n");
            Write("main\\a.dg", Meta);
            Write("main\\deep\\no.dg", "");
            Write("rooms.dg", "#lab\n(name *)\tLab\n");
            Write("lib\\stdlib.dg", "(library version) 1\n");
            return Write("dialog.json", Json);
        }

        public SourceBox Source => (SourceBox)Ui.Shell.Active!.App.FocusedWidget!;

        public void Dispose() { Ui.Dispose(); Sandbox.Dispose(); }
    }

    private const string Meta = "(story title)\tCave\n(story author)\tViv\n";
    private const string Json = """
        {
          "name": "café", // mine
          "sources": {
            "main": ["main", "rooms.dg"],
            "library": [
              "lib/none.dg",
              "lib/stdlib.dg"
            ]
          },
          "exports": [{ "name": "Web", "format": "zblorb", "output": "out/Cave.zblorb", "includeDebug": true }],
          "feelies": [{ "path": "map.pdf", "name": "Map" }]
        }

        """;

    // ── The project file ──

    [Fact]
    public void AProjectIsItsSourcesInOrder()
    {
        using var bench = new Bench();
        var project = bench.Cave();
        List<string> files = [bench.At("main\\a.dg"), bench.At("main\\b.dg"), bench.At("rooms.dg"), bench.At("lib\\stdlib.dg")];
        var game = DialogProject.Dialog.Survey(project, Json, _ => null);
        Assert.Equal(files, game.Files);
        Assert.Empty(game.Missing);
        Assert.Equal([bench.At("pit.dg")], DialogProject.Dialog.Survey(project, Json.Replace("\"rooms.dg\"", "\"rooms.dg\", \"pit.dg\", \"../no.dg\""), _ => null).Missing);
        // One that is half typed says nothing about the game.
        Assert.False(DialogProject.Dialog.Survey(project, Json[..60], _ => null).Known);

        Assert.All(files, f => Assert.Equal(project, DialogProject.Dialog.Locate(f)));
        Assert.Null(DialogProject.Dialog.Locate(bench.At("main\\deep\\no.dg")));

        // A file for one format, and the ones for debugging.
        bench.Write("main\\c.zblorb.dg", "");
        bench.Write("dbg.dg", "");
        var json = Json.Replace("\"library\"", "\"debug\": [\"dbg.dg\"],\n    \"test\": [\"rooms.dg\"],\n    \"library\"").Replace("\"feelies\"", "\"dialogcOptions\": [\"-H\", \"2000\"],\n  \"feelies\"");
        var blorb = DialogProject.Dialog.Build(project, json, "zblorb", debug: true);
        Assert.Equal([files[0], files[1], bench.At("main\\c.zblorb.dg"), files[2], bench.At("dbg.dg"), files[3]], blorb.Files);
        Assert.Equal(["-H", "2000"], blorb.Options);
        Assert.Equal(files, DialogProject.Dialog.Build(project, json, "aa", debug: false).Files);
    }

    [Fact]
    public void AProjectsChangesLeaveTheRestAlone()
    {
        using var bench = new Bench();
        var project = bench.Cave();
        string Json(string from, string to) => IntficDialogTests.Json.Replace(from, to);
        var json = IntficDialogTests.Json;
        Assert.Equal(Json("\"rooms.dg\"]", "\"rooms.dg\", \"the pit.dg\"]"), DialogProject.Dialog.Add(project, json, bench.At("the pit.dg")));
        Assert.Equal(json, DialogProject.Dialog.Add(project, json, bench.At("rooms.dg")));
        Assert.Equal(Json("\"main\", \"rooms.dg\"", "\"main\""), DialogProject.Dialog.Remove(project, json, bench.At("rooms.dg")));
        Assert.Equal(json, DialogProject.Dialog.Remove(project, json, bench.At("main\\a.dg")));
        Assert.Equal(Json("      \"lib/none.dg\",\n      \"lib/stdlib.dg\"", "      \"lib/stdlib.dg\",\n      \"lib/none.dg\""),
            DialogProject.Dialog.Swap(project, json, bench.At("lib\\stdlib.dg"), bench.At("lib\\none.dg")));
        Assert.Null(DialogProject.Dialog.Swap(project, json, bench.At("lib\\stdlib.dg"), bench.At("rooms.dg")));
        Assert.Equal("{\n  \"sources\": {\n    \"main\": [\"a.dg\"]\n  }\n}", DialogProject.Dialog.Add(project, "{}", bench.At("a.dg")));

        var now = DialogProject.Dialog.Settings(json);
        Assert.Equal((".zblorb", true), (now.Extension, now.TestingCommands));
        Assert.Equal(Json("\"zblorb\", \"output\": \"out/Cave.zblorb\", \"includeDebug\": true", "\"aa\", \"output\": \"out/Cave.aastory\", \"includeDebug\": false"),
            DialogProject.Dialog.Change("Cave", json, DialogProject.Dialog.Defaults));
        var made = DialogProject.Dialog.Change("Cave", "{\n  \"name\": \"Cave\"\n}\n", DialogProject.Dialog.Defaults with { Dialog = "z8" });
        Assert.Equal(".z8", DialogProject.Dialog.Settings(made).Extension);
        Assert.StartsWith("{\n  \"name\": \"Cave\",\n  \"exports\": [", made);

        var (moved, names) = DialogProject.Dialog.Moved(project, bench.Sandbox.Path("Far\\Pit\\dialog.json"), DialogProject.Dialog.New("Cave", library: true).Replace("[\"Cave.dg\"]", "[\"Cave.dg\", \"../all.dg\"]"));
        Assert.Equal(DialogProject.Dialog.New("Pit", library: true).Replace("[\"Pit.dg\"]", "[\"Pit.dg\", \"../../all.dg\"]"), moved);
        Assert.Equal("Pit.dg", names["Cave.dg"]);
    }

    // ── The title and the outline ──

    [Fact]
    public void TheTitleAndAuthorAreRules()
    {
        var dialog = new DialogLanguage();
        Assert.Equal(("Cave", "Viv"), dialog.Details(Meta));
        Assert.Equal(("Cave (deep) down", ""), dialog.Details("(story title) Cave \\(deep\\)\n\tdown %% for now\n(room #x)\n"));
        // The library's own, which is no title.
        Assert.Equal(("", ""), dialog.Details("(story title)\t\t(fail)\n(story author)\t\t(fail)\n"));
        var changed = dialog.ChangeDetails(Meta, "50% #1 [a]", "V|V");
        Assert.Equal("(story title)\t50\\% \\#1 \\[a\\]\n(story author)\tV\\|V\n", changed);
        Assert.Equal(("50% #1 [a]", "V|V"), dialog.Details(changed));
        Assert.Equal("(story title)\tA\n(story author)\tB\n#x\n", dialog.ChangeDetails("#x\n", "A", "B"));
        Assert.Equal("(story title)\tCave\n", dialog.ChangeDetails(Meta, "Cave", ""));
    }

    [Fact]
    public void ObjectsAndRulesAreListed() => Assert.Equal(
        [(1, "#lab"), (5, "(perform [zap $Obj])"), (8, "#lamp"), (10, "~(refuse [zap $])"), (11, "(odd \\) one)")],
        new DialogLanguage().Outline(string.Join('\n',
            "%% (not this)", "#lab", "(name *)\tLab", "(descr *)", "\t(perform [x])", "(perform [zap $Obj]) Zap!", "(perform [zap $Other])", "\tNo.",
            "#lamp", "(* is #in #lab)", "~(refuse [zap $])", "(odd \\) one)", "")));

    // ── The editor ──

    [Fact]
    public void TheListHasTheSourcesAndNewOnesGoWhereTheyBelong()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        bench.Cave();
        ui.Spawn("Intfic", bench.At("rooms.dg"));
        ui.Expect("Cave, Intfic", "rooms.dg edit multi line #lab with help");
        ui.Press("shift+tab"); ui.Expect("Files list rooms.dg with help");
        ui.Press("alt+down"); ui.Expect("Bottom");
        ui.Press("up"); ui.Expect("main\\b.dg");
        ui.Press("alt+up"); ui.Expect("Only source files that the project file lists can be moved.");
        ui.Press("delete"); ui.Expect("This file is in the game because of the folder it is in. To take it out, move it to another folder.");
        ui.Press("end"); ui.Expect("dialog.json");
        ui.Press("ctrl+n"); ui.Type("pit"); ui.Press("enter");
        Assert.Equal("pit.dg", bench.Source.Name);
        ui.Press("shift+tab"); ui.Press("alt+up"); ui.Expect("Above rooms.dg");
        ui.Press("tab"); ui.Press("ctrl+s"); ui.Expect("Saved.");
        Assert.Equal(Json.Replace("\"rooms.dg\"", "\"pit.dg\", \"rooms.dg\""), File.ReadAllText(bench.At("dialog.json")));
        // A project file that is half typed leaves the list as it was.
        ui.Press("shift+tab"); ui.Press("end"); ui.Press("enter");
        ui.Type("x"); ui.Press("ctrl+s"); ui.Expect("Saved.");
        ui.Press("shift+tab"); ui.Press("home"); ui.Expect("main\\a.dg");
        // And can't be opened, since the game would seem to have no files.
        ui.Spawn("Intfic", bench.At("dialog.json"));
        ui.Expect("Couldn't open project: dialog.json, line 1: 'x' is an invalid start of a value.", "Untitled, Intfic", "Untitled.dg edit multi line (story title)\tUntitled with help");
    }

    [Fact]
    public void EnterIndentsAfterWhatOpensABlock()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        bench.Cave();
        ui.Spawn("Intfic", bench.At("rooms.dg"));
        ui.Press("ctrl+end");
        ui.Type("(room *)"); ui.Press("enter");
        ui.Type("\t(if) (x) (then)"); ui.Press("enter"); ui.Expect("new line", "2 tabs");
        ui.Type("y");
        Assert.EndsWith("(room *)\n\t(if) (x) (then)\n\t\ty", bench.Source.Text);
    }

    [Fact]
    public void ANewGameTakesItsNameAndACopyOfTheLibrary()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        // So the save dialog opens in the sandbox.
        ui.Spawn("Intfic", bench.Cave());
        ui.Spawn("Intfic", "ide:dialog");
        ui.Expect("Untitled, Intfic", "list Standard library");
        ui.Press("tab"); ui.Press("tab"); ui.Expect("Author edit selected Anonymous");
        ui.Press("tab"); ui.Press("down");
        ui.Expect("Z-machine with cover and details, .zblorb");
        ui.Press("enter"); ui.Expect("Untitled.dg edit multi line (story title)\tUntitled with help");
        ui.Press("f5");
        ui.Until(() => bench.Stories.Count == 1, "the draft to start");
        Assert.Equal("Untitled.zblorb", Path.GetFileName(bench.Stories[0]));
        var draft = Path.GetDirectoryName(bench.Compiler.Requests[0].Project)!;
        Assert.True(File.Exists(Path.Combine(draft, "lib", "stdlib.dg")));
        bench.Compiler.Results.Enqueue(new BuildResult(null, [new Problem(2, "No.", Path.Combine(draft, "Untitled.dg"))]));
        ui.Press("f5"); ui.UntilHeard(s => s.Contains("error"), "the error"); ui.Press("escape");
        ui.Press("ctrl+s"); ui.Press("tab"); ui.Type("Pit"); ui.Press("enter");
        Assert.Equal("Pit, Intfic", ui.Shell.Active!.Name);
        Assert.Equal(DialogProject.Dialog.Change("Pit", DialogProject.Dialog.New("Pit", library: true), DialogProject.Dialog.Defaults with { Dialog = "zblorb" }),
            File.ReadAllText(bench.Sandbox.Path("Pit\\dialog.json")));
        Assert.Equal(["dialog.json", "lib\\stddebug.dg", "lib\\stdlib.dg", "Pit.dg"], Directory.GetFiles(bench.Sandbox.Path("Pit"), "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(bench.Sandbox.Path("Pit"), f)).Order(StringComparer.OrdinalIgnoreCase));
        // The draft's error is still found, in a file of another name.
        ui.Press("ctrl+home"); ui.Press("f8"); ui.Expect("Pit.dg, line 2: No.","(story author)\tAnonymous");
    }

    [Fact]
    public void ALooseSourceIsANewGame()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        ui.Spawn("Intfic", bench.Write("old.dg", "(program entry point)\n\tHi.\n"));
        ui.Expect("*Untitled, Intfic", "Untitled.dg edit multi line (program entry point) with help");
        ui.Press("ctrl+pagedown");
        Assert.Equal(DialogProject.Dialog.New("Untitled", library: false), bench.Source.Text);
        Assert.Equal(["old.dg"], Directory.GetFileSystemEntries(bench.At("")).Select(Path.GetFileName));
    }

    [Fact]
    public void SettingsAreInTheProjectFileAndTheTitleInASource()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        ui.Spawn("Intfic", bench.Cave());
        ui.Press("f7"); ui.Expect("Title edit selected Cave");
        ui.Type("Pit");
        ui.Press("tab"); ui.Press("tab"); ui.Press("up"); ui.Expect("Å-machine, .aastory");
        ui.Press("tab"); ui.Press("space");
        ui.Press("enter");
        Assert.Equal(Meta.Replace("Cave", "Pit"), bench.Source.Text);
        ui.Press("ctrl+s");
        Assert.Equal(DialogProject.Dialog.Change("Cave", Json, DialogProject.Dialog.Defaults), File.ReadAllText(bench.At("dialog.json")));
    }

    // ── The real ones ──

    [Fact]
    public void ProblemsAreReadFromWhatDialogcSays()
    {
        var said = "Warning: No library (such as stdlib.dg) was specified on the commandline.\nWarning: main\\a b.dg, line 9: Possible typo: odd.\nWarning: main\\a b.dg, line 9: Possible typo: odd.\n"
            + "Error: An IFID is mandatory for the blorb output format.\nError: For example, you could use:\nError: (story ifid) X\nError: Or get one at <u>.\n";
        Assert.Equal([(new Problem(9, "Warning: Possible typo: odd.", "C:\\g\\main\\a b.dg"), true),
            (new Problem(null, "An IFID is mandatory for the blorb output format.\nFor example, you could use:\n(story ifid) X\nOr get one at <u>."), false)],
            DialogCompiler.Problems(said, "C:\\g", library: false));
        Assert.Equal(3, DialogCompiler.Problems(said, "C:\\g", library: true).Count);
    }

    /// <summary>In a folder whose name is not in the system's code page:
    /// an error and its line, every export, and a game played on the
    /// Å-machine with its status line, an undo, a save, and a
    /// transcript.</summary>
    [Fact]
    public void TheRealCompilerAndMachineMakeAGameAndPlayIt()
    {
        using var sandbox = new IndexSandbox();
        var dialog = new DialogLanguage();
        var compiler = new GameCompiler(sandbox.Path("data"));
        var folder = sandbox.Path("Łódź Ж (2)");
        var template = dialog.Templates[0];
        var source = template.Source + "\n#lamp\n(name *)\tbrass lamp\n(item *)\n(* is #in #location)\n(descr *)\tCafé — Ж.\n";
        var project = IntficTemplateTests.Write(dialog, folder, template, source);
        var main = Path.Combine(folder, Path.GetFileName(folder) + ".dg");
        BuildResult Build(string format, string? export = null) =>
            compiler.Build(new BuildRequest(project, DialogProject.Dialog.Defaults with { Dialog = format }, dialog.BuildFolder(project, sandbox.Path("data")), export), default);

        dialog.Write(main, source + "(descr *)\t(if) (x)\n");
        var bad = Build("aa");
        Assert.Null(bad.Story);
        Assert.Equal((source.Count(c => c == '\n') + 1, main), (Assert.Single(bad.Problems).Line, bad.Problems[0].File));
        dialog.Write(main, source);

        var id = source.Split('\n').First(l => l.StartsWith("(story ifid)")).Split('\t')[1];
        foreach (var format in new[] { "aa", "zblorb", "z8", "z5" })
        {
            var target = sandbox.Path("Cave" + (DialogProject.Dialog.Defaults with { Dialog = format }).Extension);
            var built = Build(format, target);
            Assert.Null(built.Failure);
            Assert.Empty(built.Problems);
            Assert.Equal(target, built.Story);
            Assert.Equal(id, StoryId.Of(target));
        }
        // Nothing of a build's is left among the author's files.
        Assert.Equal(["dialog.json", "lib", Path.GetFileName(main)], Directory.GetFileSystemEntries(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));

        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (_, _) => throw new Exception("No MUD here"), null, _ => compiler));
        ui.Spawn("Intfic", project);
        ui.Press("f5");
        ui.UntilHeard(s => s == "An empty room.", "the game to start", timeoutMs: 30000);
        void Say(string command, string answer)
        {
            ui.Type(command); ui.Press("enter");
            ui.UntilHeard(s => s.Contains(answer), answer);
        }
        ui.Press("ctrl+i");
        ui.Expect("Example Location");
        Say("x lamp", "Café — Ж.");
        // The debugging extension's.
        Say("allrooms", "All rooms:");
        Say("take lamp", "brass lamp");
        Say("i", "brass lamp");
        Say("undo", "Undoing the last turn");
        void Named(string command, string path)
        {
            ui.Type(command); ui.Press("enter");
            ui.UntilHeard(s => s.StartsWith("File name") || s.Contains("list"), "the file dialog");
            ui.Press("tab"); ui.Type(path); ui.Press("enter");
        }
        var save = sandbox.Path("sävé ж");
        Named("save", save);
        ui.UntilHeard(s => s == "Game state saved successfully.", "the save");
        Assert.True(File.Exists(save + ".glksave"));
        var script = sandbox.Path("ж.txt");
        Named("transcript on", script);
        ui.UntilHeard(s => s == "Transcript enabled.", "the transcript");
        Assert.True(File.Exists(script));
        Say("x lamp", "Café — Ж.");
        Say("transcript off", "ranscript");
        ui.Until(() => File.ReadAllText(script).Contains("Café — Ж."), "the text in it");
    }

    [Fact]
    public void AStoryWithNoIfidIsKnownByItsHeader()
    {
        using var sandbox = new IndexSandbox();
        var path = sandbox.Path("a.aastory");
        File.WriteAllBytes(path, [.. "FORM"u8, 0, 0, 0, 60, .. "AAVMHEAD"u8, 0, 0, 0, 22, 1, 0, 2, 0, 0, 3, .. "261229"u8, 0xAB, 0xCD, 0, 1, .. new byte[40]]);
        Assert.Equal("AAVM-3-261229-ABCD0001", StoryId.Of(path));
    }
}
