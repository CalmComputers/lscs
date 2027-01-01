using System.Text.Json;
using Lightspeed.Core;
using Lightspeed.Files;
using Lightspeed.Intfic;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>Intfic's game creator over a fake compiler and a fake
/// interpreter, and once over the real compiler.</summary>
[Collection(IntficTemplateTests.Compilers)]
public sealed class IntficGameEditorTests
{
    private sealed class FakeCompiler : IGameCompiler
    {
        public List<BuildRequest> Requests { get; } = new();
        public Queue<BuildResult> Results { get; } = new();
        public ManualResetEventSlim Gate { get; } = new(true);

        public BuildResult Build(BuildRequest request, CancellationToken cancel)
        {
            Gate.Wait(cancel);
            Directory.CreateDirectory(request.Folder);
            lock (Requests)
            {
                Requests.Add(request);
                if (Results.TryDequeue(out var result)) return result;
            }
            var story = request.Export ?? request.Built;
            File.WriteAllText(story, "story");
            return new BuildResult(story, []);
        }
    }

    private sealed class FakeStory(string path) : IStoryProcess
    {
        public string Path { get; } = path;
        public Queue<StoryEvent> Events { get; } = new();
        public List<JsonElement> Sent { get; } = new();
        public bool Disposed { get; private set; }
        public bool TryRead(out StoryEvent? item) => Events.TryDequeue(out item);
        public void Send(string json) => Sent.Add(JsonDocument.Parse(json).RootElement.Clone());
        public void Dispose() => Disposed = true;

        /// <summary>A turn: a line of text, then the story waiting for a
        /// command, or for a key.</summary>
        public void Turn(int gen, string text, string wants = "line") => Events.Enqueue(new StoryEvent.Output($$"""
            {"type":"update","gen":{{gen}},"windows":[{"id":1,"type":"buffer","rock":0}],
            "content":[{"id":1,"text":[{"content":[{"style":"normal","text":{{JsonSerializer.Serialize(text)}}}]},{"content":[{"style":"normal","text":">"}]}]}],
            "input":[{"id":1,"gen":{{gen}},"type":"{{wants}}","maxlen":256}]}
            """));

        public string[] Commands => [.. Sent.Where(s => s.TryGetProperty("value", out _)).Select(s => s.GetProperty("value").GetString()!)];
    }

    private sealed class Bench : IDisposable
    {
        public IndexSandbox Sandbox { get; } = new();
        public FakeCompiler Compiler { get; } = new();
        public List<FakeStory> Stories { get; } = new();
        public ShellTestUi Ui { get; }

        public Bench() => Ui = new ShellTestUi(IntficProgram.Create(Sandbox.Index, (_, _) => throw new Exception("No MUD here"),
            path => { var story = new FakeStory(path); Stories.Add(story); return story; }, _ => Compiler));

        public string Project(string name, string source)
        {
            var project = Sandbox.Path(name + ".inform");
            InformProject.Write(project, source);
            return project;
        }

        public SourceBox Source => (SourceBox)Ui.Shell.Active!.App.FocusedWidget!;

        public void Dispose() { Compiler.Gate.Set(); Ui.Dispose(); Sandbox.Dispose(); }
    }

    private const string Cave = "\"Cave\" by Viv\n\nThe Lab is a room.\n\nInstead of jumping:\n\tsay \"No.\";\n";

    private static BuildResult Errors(params Problem[] problems) => new(null, problems);

    [Fact]
    public void ThePaletteOpensItHereAndInAnotherInstanceFromAStory()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        void FromPalette()
        {
            ui.Press("ctrl+shift+p");
            ui.Type("IDE");
            ui.Press("enter");
            // A new game asks what it starts from; Escape is the first.
            ui.Expect("list Standard Rules");
            ui.Press("escape"); ui.Expect("story.ni edit multi line \"Untitled\" with help");
        }
        var here = ui.Spawn("Intfic");
        FromPalette();
        Assert.Same(here, ui.Shell.Active);
        Assert.Equal("Untitled, Intfic", here!.Name);
        ui.Press("down"); ui.Expect("blank");
        File.WriteAllText(bench.Sandbox.Path("advent.z5"), "");
        var story = ui.Spawn("Intfic", bench.Sandbox.Path("advent.z5"));
        ui.Wait(1);
        ui.Press("ctrl+shift+p"); ui.Type("IDE"); ui.Press("enter");
        ui.Press("escape");
        Assert.NotSame(story, ui.Shell.Active);
        Assert.False(story!.IsClosed);
        Assert.Equal(InformProject.NewSource, bench.Source.Text);
    }

    [Fact]
    public void OpenUsesAnEmptyInstanceAndLeavesAFullOneAlone()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        void Open(string path)
        {
            // Listed now, not when the watcher gets to it.
            bench.Sandbox.Index.ApplyCreate(path, isDirectory: false);
            ui.Press("ctrl+o");
            var pane = (DirectoryPane)ui.Shell.Active!.App.FocusedWidget!;
            pane.NavigateTo(bench.Sandbox.Root);
            ui.Drain();
            ui.Type(Path.GetFileName(path));
            Assert.Equal(Path.GetFileName(path), pane.SelectedItem?.Name);
            ui.Press("enter");
        }
        var advent = bench.Sandbox.Path("advent.z5");
        File.WriteAllText(advent, "");
        var here = ui.Spawn("Intfic")!;
        // A file that will not open leaves the instance empty.
        var bad = bench.Sandbox.Path("bad.mud");
        File.WriteAllText(bad, "{");
        Open(bad); ui.Wait(1);
        Assert.Empty(bench.Stories);
        Open(advent); ui.Wait(1);
        Assert.Same(here, ui.Shell.Active);
        Assert.Equal("advent, Intfic", here.Name);
        var story = Assert.Single(bench.Stories);
        story.Turn(1, "Welcome."); ui.Wait(10); ui.Expect("Welcome.");
        Open(advent); ui.Wait(1);
        Assert.NotSame(here, ui.Shell.Active);
        Assert.False(here.IsClosed);
        Assert.Equal(2, bench.Stories.Count);

        // The game creator's box outlives the dialog that asked for it.
        var source = bench.Sandbox.Path("cave.inf");
        File.WriteAllText(source, "[ Main; ];");
        var maker = ui.Spawn("Intfic")!;
        Open(source); ui.Wait(1);
        Assert.Same(maker, ui.Shell.Active);
        Assert.Equal("[ Main; ];", bench.Source.Text);
    }

    [Fact]
    public void AProjectsFolderAndItsSourceBothOpenItWithoutCompiling()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        var project = bench.Project("Cave", Cave);
        foreach (var path in new[] { project, InformProject.SourceOf(project) })
        {
            ui.Spawn("Intfic", path);
            ui.Expect("Cave, Intfic", "story.ni edit multi line \"Cave\" by Viv with help");
            ui.Wait(200); ui.ExpectNoSpeech();
        }
        Assert.Empty(bench.Compiler.Requests);
    }

    [Fact]
    public void AProjectFolderRoutesToIntficAndOtherFoldersDoNot()
    {
        using var sandbox = new IndexSandbox();
        var intfic = IntficProgram.Create(sandbox.Index);
        var folders = new ProgramDefinition { Name = "Folders", Capabilities = [new Capability.OpensFolders(10)], Build = _ => { } };
        var router = new FileRouter([folders, intfic]);
        Assert.Equal(new OpenRoute.Internal("Intfic"), router.Resolve(sandbox.Path("Cave.inform"), isDirectory: true));
        Assert.Equal(new OpenRoute.Internal("Intfic"), router.Resolve(sandbox.Path("Cave.inform") + "\\", isDirectory: true));
        Assert.Equal(new OpenRoute.Internal("Folders"), router.Resolve(sandbox.Path("Cave.materials"), isDirectory: true));
        Assert.Equal(new OpenRoute.Internal("Intfic"), router.Resolve(sandbox.Path("story.ni"), isDirectory: false));
    }

    [Fact]
    public void AQuietRunSaysNothingBeforeTheGameUnlessSomethingIsWrong()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        var project = bench.Project("Cave", Cave);
        var quiet = (SettingDescriptor.Toggle)IntficProgram.DeclareSettings(ui.Shell).Single(d => d.Name == "Start games quietly");
        Assert.False(quiet.Get());
        quiet.Set(true);
        ui.Spawn("Intfic", project);
        void Built(int games)
        {
            var heard = new List<string>();
            ui.Until(() => { heard.AddRange(ui.Pending()); return bench.Stories.Count == games; }, "the game");
            ui.Wait(10);
            heard.AddRange(ui.Pending());
            Assert.Empty(heard);
        }
        ui.Press("f5"); ui.ExpectNoSpeech();
        Built(1);
        bench.Stories[0].Turn(1, "Welcome.");
        ui.Wait(10); ui.Expect("Welcome.");
        // It is the console all the same.
        ui.Type("look"); ui.Press("enter");
        Assert.Equal(["look"], bench.Stories[0].Commands);
        ui.Press("f5"); ui.ExpectNoSpeech();
        Built(2);

        ui.Press("tab"); ui.Press("tab"); ui.Drain();
        var story = Path.Combine(project, "Build", "next.ulx");
        File.WriteAllText(story, "story");
        bench.Compiler.Results.Enqueue(new BuildResult(story, [new Problem(5, "Warning: odd.")]));
        ui.Press("f5"); ui.ExpectNoSpeech();
        ui.UntilHeard(s => s == "1 warning.", "the warning");

        ui.Press("tab"); ui.Press("tab"); ui.Drain();
        bench.Compiler.Results.Enqueue(Errors(new Problem(5, "That did not make sense.")));
        ui.Press("f5"); ui.ExpectNoSpeech();
        ui.UntilHeard(s => s.Contains("That did not make sense."), "the error");
    }

    [Fact]
    public void RunSavesCompilesAndPlaysAndAFailureKeepsTheOldGame()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        var project = bench.Project("Cave", Cave);
        ui.Spawn("Intfic", project);
        ui.Type("x"); ui.Press("backspace");
        // The console is where a build that worked lands, not where F5 does.
        ui.Press("f5"); ui.Expect("Compiling");
        ui.UntilHeard(s => s.Contains("console input"), "the console");
        ui.Expect("console input blank");
        Assert.Single(bench.Stories);
        Assert.Equal(Path.Combine(project, "Build", "Cave.ulx"), bench.Stories[0].Path);
        Assert.Equal(Cave, File.ReadAllText(InformProject.SourceOf(project)));
        bench.Stories[0].Turn(1, "Welcome.");
        ui.Wait(10); ui.Expect("Welcome.");
        // Tab goes round: the output, the files, the source, and the input again.
        ui.Press("tab"); ui.Press("tab"); ui.Expect("Files list story.ni with help");
        ui.Press("tab"); ui.Expect("story.ni edit multi line \"Cave\" by Viv with help");
        bench.Compiler.Results.Enqueue(Errors(new Problem(5, "That did not make sense."), new Problem(null, "Nor did this.")));
        ui.Press("f5");
        ui.UntilHeard(s => s.Contains("error"), "the errors");
        ui.Expect("2 errors edit read only multi line Line 5: That did not make sense.");
        ui.Press("down"); ui.Expect("Nor did this.");
        ui.Press("escape"); ui.Expect("story.ni edit multi line Instead of jumping: with help");
        Assert.False(bench.Stories[0].Disposed);
        Assert.Single(bench.Stories);
        // The old game is still there to play.
        ui.Press("tab");
        ui.Type("look"); ui.Press("enter");
        Assert.Equal(["look"], bench.Stories[0].Commands);
    }

    [Fact]
    public void ErrorsAreSteppedThroughAndFollowTheirLines()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        ui.Spawn("Intfic", bench.Project("Cave", Cave));
        ui.Press("f8"); ui.Expect("No errors.");
        bench.Compiler.Results.Enqueue(Errors(new Problem(3, "One."), new Problem(5, "Two.")));
        ui.Press("f5");
        ui.UntilHeard(s => s.Contains("error"), "the errors");
        ui.Press("escape"); ui.Expect("story.ni edit multi line The Lab is a room. with help");
        // A line put in above both moves them down.
        ui.Press("ctrl+home"); ui.Press("enter");
        ui.Press("f8"); ui.Expect("Line 5: Two.", "Instead of jumping:");
        ui.Press("f8"); ui.Expect("Line 3: One.", "The Lab is a room.");
        ui.Press("shift+f8"); ui.Expect("Line 5: Two.", "Instead of jumping:");
        // The volume is the same keys in the source and out of it.
        ui.Press("ctrl+f9"); ui.Expect("Master 90%");
        ui.Press("tab"); ui.Expect("console input blank");
        ui.Press("ctrl+f10"); ui.Expect("Master 100%");
        // Blank, since the title is no longer on the first line.
        ui.Press("f7"); ui.Expect("Title edit blank");
    }

    [Fact]
    public void ReplaySendsTheLastSessionsCommandsAndSpeaksOnlyTheLastAnswer()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        ui.Spawn("Intfic", bench.Project("Cave", Cave));
        ui.Press("f5");
        ui.Until(() => bench.Stories.Count == 1, "the game to start");
        var first = bench.Stories[0];
        first.Turn(1, "Welcome."); ui.Wait(10);
        ui.Type("take key"); ui.Press("enter");
        first.Turn(2, "Press a key.", "char"); ui.Wait(10);
        ui.Press("space");
        first.Turn(3, "Taken."); ui.Wait(10);
        ui.Type("north"); ui.Press("enter");
        first.Turn(4, "The Cave."); ui.Wait(10);
        // F5 is ours even while the story wants a key.
        ui.Press("shift+f5"); ui.Expect("Compiling");
        ui.Until(() => bench.Stories.Count == 2, "the game to start again");
        Assert.True(first.Disposed);
        var second = bench.Stories[1];
        second.Turn(1, "Welcome."); ui.Wait(10); ui.ExpectNoSpeech();
        second.Turn(2, "Press a key.", "char"); ui.Wait(10); ui.ExpectNoSpeech();
        second.Turn(3, "Taken."); ui.Wait(10); ui.ExpectNoSpeech();
        second.Turn(4, "The Cave."); ui.Wait(10); ui.Expect("The Cave.");
        Assert.Equal(first.Commands, second.Commands);
        Assert.Equal(["take key", " ", "north"], second.Commands);
        // A third time, it goes another way.
        ui.Press("shift+f5");
        ui.Until(() => bench.Stories.Count == 3, "the game to start again");
        bench.Stories[2].Turn(1, "Press any key.", "char");
        ui.Wait(10); ui.Expect("Replay stopped.");
        Assert.Empty(bench.Stories[2].Commands);
    }

    [Fact]
    public void ASecondRunWaitsForTheFirst()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        ui.Spawn("Intfic", bench.Project("Cave", Cave));
        bench.Compiler.Gate.Reset();
        ui.Press("f5"); ui.Press("f5"); ui.Expect("Still compiling.");
        ui.Press("f6"); ui.Expect("Still compiling.");
        bench.Compiler.Gate.Set();
        ui.Until(() => bench.Stories.Count == 1, "the game to start");
        Assert.Single(bench.Compiler.Requests);
    }

    [Fact]
    public void ANewProjectRunsBeforeItIsNamedAndIsTheSameGameAfter()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        // So the save dialog opens in the sandbox.
        bench.Project("Other", Cave);
        ui.Spawn("Intfic", bench.Sandbox.Path("Other.inform"));
        ui.Press("ctrl+shift+s");
        ui.Press("tab"); ui.Expect("File name edit selected Other");
        ui.Type("Cave"); ui.Press("enter"); ui.Expect("Saved.", "story.ni edit multi line \"Cave\" by Viv with help");
        Assert.Equal(Cave, File.ReadAllText(InformProject.SourceOf(bench.Sandbox.Path("Cave.inform"))));
        Assert.True(File.Exists(bench.Sandbox.Path("Cave.inform\\uuid.txt")));
        Assert.Equal("Cave, Intfic", ui.Shell.Active!.Name);
        ui.Spawn("Intfic", "ide:inform7");
        ui.Press("escape");
        ui.Press("ctrl+end"); ui.Type("The Pit is a room.");
        ui.Press("f5"); ui.Expect("Compiling");
        ui.Until(() => bench.Stories.Count == 1, "the game to start");
        var draft = Assert.Single(bench.Compiler.Requests).Project;
        Assert.Equal(InformProject.NewSource + "The Pit is a room.", File.ReadAllText(InformProject.SourceOf(draft)));
        Assert.Contains("\\intfic\\drafts\\", draft);
        // A draft is not a save.
        Assert.Equal("*Untitled, Intfic", ui.Shell.Active!.Name);
        ui.Press("f5");
        ui.Until(() => bench.Stories.Count == 2, "the game to start again");
        Assert.Equal(draft, bench.Compiler.Requests[1].Project);

        ui.Press("shift+tab"); ui.Press("ctrl+s");
        ui.Press("tab"); ui.Expect("File name edit selected Untitled");
        ui.Type("Third"); ui.Press("enter");
        var project = bench.Sandbox.Path("Third.inform");
        Assert.Equal("Third, Intfic", ui.Shell.Active!.Name);
        Assert.Equal(File.ReadAllText(Path.Combine(draft, "uuid.txt")), File.ReadAllText(Path.Combine(project, "uuid.txt")));
        ui.Press("f5");
        ui.Until(() => bench.Stories.Count == 3, "the saved game to start");
        Assert.Equal(project, bench.Compiler.Requests[2].Project);
    }

    [Fact]
    public void AnUnsavedGameIsExportedAndOldDraftsAreSwept()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        // So the export dialog opens in the sandbox.
        ui.Spawn("Intfic", Source6(bench, "Cave", Cave6));
        string Draft()
        {
            ui.Spawn("Intfic", "ide:inform6");
            ui.Press("escape");
            var before = bench.Stories.Count;
            ui.Press("f5");
            ui.Until(() => bench.Stories.Count > before, "the game to start");
            return Path.GetDirectoryName(bench.Compiler.Requests[^1].Project)!;
        }
        var old = Draft();
        var recent = Draft();
        Directory.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-8));
        ui.Spawn("Intfic", "ide:inform6");
        ui.Press("escape");
        ui.Press("f6");
        ui.Press("tab"); ui.Expect("File name edit selected Untitled.z8");
        ui.Press("enter");
        ui.UntilHeard(s => s.StartsWith("Exported"), "the export");
        Assert.True(File.Exists(bench.Sandbox.Path("Untitled.z8")));
        Assert.False(Directory.Exists(old));
        Assert.True(Directory.Exists(recent));
    }

    [Fact]
    public void ANewGameStartsFromATemplateWithItsSettings()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        // So the save dialog opens in the sandbox.
        ui.Spawn("Intfic", bench.Project("Other", Cave));
        ui.Spawn("Intfic", "ide:inform7");
        ui.Expect("Untitled, Intfic", "list Standard Rules");
        ui.Press("down"); ui.Expect("Basic Inform alone, guess the number");
        ui.Press("tab"); ui.Expect("Title edit selected Untitled");
        ui.Type("Guess");
        ui.Press("tab"); ui.Type("Viv");
        ui.Press("tab"); ui.Press("down"); ui.Expect("Glulx, .ulx");
        ui.Press("enter"); ui.Expect("story.ni edit multi line \"Guess\" by Viv with help");
        Assert.Equal("\"Guess\" by Viv" + new Inform7Language().Templates[1].Source["\"Untitled\"".Length..], bench.Source.Text);
        Assert.Equal("Untitled, Intfic", ui.Shell.Active!.Name);
        ui.Press("f5");
        ui.Until(() => bench.Stories.Count == 1, "the game to start");
        var project = bench.Sandbox.Path("Guess.inform");
        var basic = new GameSettings { Blorb = false, Basic = true };
        Assert.Equal(basic, Assert.Single(bench.Compiler.Requests).Settings);
        ui.Press("shift+tab"); ui.Press("ctrl+s");
        ui.Press("tab"); ui.Type("Guess"); ui.Press("enter");
        Assert.Equal(basic, InformProject.ReadSettings(project));
        // It is not a setting, and the settings keep it.
        ui.Press("f7"); ui.Press("tab"); ui.Press("tab"); ui.Press("up"); ui.Expect("Glulx with cover and details, .gblorb");
        ui.Press("enter");
        Assert.Equal(basic with { Blorb = true }, InformProject.ReadSettings(project));
    }

    [Fact]
    public void PunyInformMakesOnlyZMachineGames()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        ui.Spawn("Intfic", "ide:inform6");
        ui.Expect("Untitled, Intfic", "list Standard library");
        var about = new Inform6Language().FormatDescription;
        ui.Press("tab"); ui.Press("tab"); ui.Press("tab"); ui.Expect($"Export as list Z-machine, .z8 {about}");
        ui.Press("end"); ui.Expect("Glulx, .ulx");
        // The formats follow the template.
        ui.Press("shift+tab"); ui.Press("shift+tab"); ui.Press("shift+tab");
        ui.Press("down"); ui.Expect("PunyInform, a smaller library for the Z-machine");
        ui.Wait(60);
        ui.Press("tab"); ui.Press("tab"); ui.Press("tab"); ui.Expect($"Export as list Z-machine, .z5 {about}");
        ui.Press("end"); ui.Expect("Z-machine, .z3");
        ui.Press("enter"); ui.Expect("Untitled.inf edit multi line !% $OMIT_UNUSED_ROUTINES=1 with help");
        Assert.Equal(new Inform6Language().Templates[1].Source.Replace("!% -v5\n", "") .Replace("!% $ZCODE_LESS_DICT_DATA=1\n", "!% $ZCODE_LESS_DICT_DATA=1\n!% -v3\n"),
            bench.Source.Text);
        Assert.True(Inform6Language.IsPuny(bench.Source.Text));
        Assert.Equal(".z3", new Inform6Language().Settings(null, bench.Source.Text).Extension);
    }

    [Fact]
    public void ExportUsesTheProjectsFormatAndLeavesTheGameAlone()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        ui.Spawn("Intfic", bench.Project("Cave", Cave));
        ui.Press("f6");
        ui.Press("tab"); ui.Expect("File name edit selected Cave.gblorb");
        ui.Press("enter"); ui.Expect("Exporting", "story.ni edit multi line \"Cave\" by Viv with help");
        ui.UntilHeard(s => s.StartsWith("Exported"), "the export");
        ui.Expect("Exported Cave.gblorb.");
        Assert.Equal(bench.Sandbox.Path("Cave.gblorb"), bench.Compiler.Requests[0].Export);
        Assert.Empty(bench.Stories);
    }

    [Fact]
    public void AGameCanBeExportedAsAWebPage()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        var project = bench.Project("Cave", Cave);
        ui.Spawn("Intfic", project);
        ui.Press("f7"); ui.Press("tab"); ui.Press("tab"); ui.Press("end"); ui.Expect("Web page that plays the game, .html");
        ui.Press("enter");
        var web = new GameSettings { Web = true };
        Assert.Equal(web, InformProject.ReadSettings(project));
        ui.Press("f6");
        ui.Press("tab"); ui.Expect("File name edit selected Cave.html");
        ui.Press("enter");
        ui.UntilHeard(s => s == "Exported Cave.html.", "the export");
        Assert.Equal(web, bench.Compiler.Requests[0].Settings);
        // It is tested as what is in the page.
        Assert.Equal("next.ulx", Path.GetFileName(bench.Compiler.Requests[0].Built));
        // One that an Inform app has since made a Z-machine game is no web page.
        InformProject.WriteSettings(project, web with { Glulx = false });
        Assert.Equal(new GameSettings { Glulx = false }, InformProject.ReadSettings(project));
    }

    [Fact]
    public void SettingsChangeTheTitleLineAndAreKeptInTheProject()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        var project = bench.Project("Cave", Cave);
        ui.Spawn("Intfic", project);
        ui.Press("f7"); ui.Expect("Title edit selected Cave");
        ui.Type("Deep Cave");
        ui.Press("tab"); ui.Expect("Author edit selected Viv");
        ui.Type("Viv & Co");
        ui.Press("tab"); ui.Press("down"); ui.Expect("Glulx, .ulx");
        ui.Press("tab"); ui.Press("space"); ui.Expect("checked");
        ui.Press("enter"); ui.Expect("story.ni edit multi line \"Deep Cave\" by \"Viv & Co\" with help");
        Assert.Equal("*Cave, Intfic", ui.Shell.Active!.Name);
        Assert.Equal(new GameSettings { Blorb = false, FixedRandom = true }, InformProject.ReadSettings(project));
        ui.Press("ctrl+z");
        Assert.Equal(Cave, bench.Source.Text);
    }

    [Fact]
    public void EnterKeepsTheIndentAndAddsOneAfterAColon()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        ui.Spawn("Intfic", bench.Project("Cave", "Instead of jumping:"));
        ui.Press("end");
        ui.Press("enter"); ui.Expect("new line", "1 tab");
        ui.Type("say \"No.\";");
        ui.Press("enter"); ui.Expect("new line");
        ui.Type("stop.");
        ui.Press("ctrl+]"); ui.Expect("2 tabs");
        ui.Press("ctrl+["); ui.Expect("1 tab");
        ui.Press("enter"); ui.Press("enter"); ui.Expect("new line", "No tabs");
        ui.Press("ctrl+]"); ui.Expect("1 tab");
        ui.Type("A");
        Assert.Equal("Instead of jumping:\n\tsay \"No.\";\n\tstop.\n\n\tA", bench.Source.Text);
    }

    /// <summary>What the indent commands say counts as heard: a line at
    /// that depth does not report it again.</summary>
    [Fact]
    public void AnIndentTheBoxSaidIsNotReportedAgain()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        ui.Host.Verbosity.Indent = IndentReading.Speech;
        ui.Spawn("Intfic", bench.Project("Cave", "Instead of jumping:\nsay \"No.\";\n\tstop."));
        ui.Press("down"); ui.Expect("say \"No.\";");
        ui.Press("ctrl+]"); ui.Expect("1 tab");
        ui.Press("down"); ui.Expect("\tstop.");
        ui.Press("ctrl+["); ui.Expect("No tabs");
        ui.Press("up"); ui.Expect("tab say \"No.\";");
    }

    [Fact]
    public void LinesAreEnteredAfterTheirIndentation()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        ui.Spawn("Intfic", bench.Project("Cave", "Before:\n\tif so:\n\t\tstop;\n\t\t\n\nAfter:\n\tstop."));
        (int, int) At() => bench.Source.LineColumnAt(bench.Source.CursorPosition);
        void Goes(string key, int line, int column) { ui.Press(key); Assert.Equal((line, column), At()); }

        // From the start of the text, always to the start of the text;
        // on whitespace alone, after it.
        Goes("down", 1, 1); Goes("down", 2, 2); Goes("down", 3, 2); Goes("down", 4, 0);
        Goes("down", 5, 0); Goes("down", 6, 1); Goes("up", 5, 0);
        Goes("up", 4, 0); Goes("up", 3, 2); Goes("up", 2, 2); Goes("up", 1, 1);

        // Home is the text, then the line, then the text again.
        Goes("home", 1, 0); Goes("home", 1, 1);
        Goes("end", 1, 7); Goes("home", 1, 1);

        // From further in too, but back on the line it left, where it was.
        Goes("end", 1, 7); Goes("down", 2, 2); Goes("down", 3, 2); Goes("down", 4, 0);
        Goes("up", 3, 2); Goes("up", 2, 2); Goes("up", 1, 7); Goes("up", 0, 0); Goes("down", 1, 7);
        // Not once something else has been done.
        Goes("down", 2, 2); Goes("right", 2, 3); Goes("up", 1, 1); Goes("down", 2, 3);
    }

    [Fact]
    public void ALineOfOnlyIndentationIsBlank()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        ui.Host.Verbosity.Indent = IndentReading.Speech;
        ui.Spawn("Intfic", bench.Project("Cave", "Before:\n\tstop;\n\t\t\n\t\t\nAfter."));
        ui.Press("down"); ui.Expect("tab stop;");
        ui.Press("down"); ui.Expect("2 tab blank");
        ui.Press("down"); ui.Expect("blank");
        ui.Press("down"); ui.Expect("no tab After.");
    }

    [Fact]
    public void SelectingLinesFromTheirTextTakesTheirIndentation()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        ui.Host.Verbosity.Indent = IndentReading.Speech;
        const string text = "Before:\n\tif so:\n\t\tstop;\nAfter.";
        ui.Spawn("Intfic", bench.Project("Cave", text));
        ui.Shell.Active!.App.SetClipboard(new ConsolePaneTests.MemoryClipboard());
        var ifSo = text.IndexOf("\tif", StringComparison.Ordinal);
        var stop = text.IndexOf("\t\tstop", StringComparison.Ordinal);
        var after = text.IndexOf("After", StringComparison.Ordinal);

        ui.Press("down"); ui.Press("down");
        ui.Press("shift+up");
        Assert.Equal((stop, ifSo), bench.Source.Selection);
        ui.Press("down"); ui.Expect("2 tab stop;");
        // What is read is the whole line that was selected.
        ui.Press("shift+down"); ui.Expect("\t\tstop;\n selected");
        Assert.Equal((stop, after), bench.Source.Selection);
        ui.Press("shift+up");
        Assert.Null(bench.Source.Selection);
        ui.Press("shift+down");
        ui.Press("ctrl+x");
        Assert.Equal("Before:\n\tif so:\nAfter.", bench.Source.Text);
        ui.Press("up"); ui.Press("ctrl+v");
        // A whole line goes in above, and the cursor stays at its text.
        Assert.Equal("Before:\n\t\tstop;\n\tif so:\nAfter.", bench.Source.Text);
        Assert.Equal((2, 1), bench.Source.LineColumnAt(bench.Source.CursorPosition));
    }

    [Fact]
    public void EnterOnlyBreaksTheLineWhenIndentingIsOff()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        ui.Spawn("Intfic", bench.Project("Cave", "Instead of jumping:"));
        // The box is already open: the setting is read at each Enter.
        ui.Shell.Settings.Get("intfic", IntficJson.Default.IntficSettings).AutoIndent = false;
        ui.Press("end");
        ui.Press("enter"); ui.Expect("new line");
        ui.Press("ctrl+]"); ui.Expect("1 tab");
        ui.Type("stop.");
        ui.Press("enter"); ui.Expect("new line");
        ui.Press("ctrl+]"); ui.Expect("1 tab");
        // A line of only a tab is left as it is.
        ui.Press("enter"); ui.Expect("new line");
        Assert.Equal("Instead of jumping:\n\tstop.\n\t\n", bench.Source.Text);
    }

    [Fact]
    public void ANewGameHasNoIndentationWhenIndentingIsOff()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        var templates = new Inform6Language().Templates;
        ui.Shell.Settings.Get("intfic", IntficJson.Default.IntficSettings).AutoIndent = false;
        ui.Spawn("Intfic", "ide:inform6");
        // The first is there already when none is chosen.
        ui.Press("escape");
        Assert.Equal(templates[0].Unindented, bench.Source.Text);
        ui.Spawn("Intfic", "ide:inform7");
        ui.Press("down"); ui.Press("tab"); ui.Type("Guess"); ui.Press("enter");
        Assert.StartsWith("\"Guess\"\n", bench.Source.Text);
        Assert.Contains("\nwhile true is true begin;\nsay ", bench.Source.Text);
        Assert.DoesNotContain("\t", bench.Source.Text);
    }

    [Fact]
    public void FindGoToLineAndHeadingsMoveTheCursor()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        ui.Spawn("Intfic", bench.Project("Cave", "\"Cave\"\n\nChapter 1 - Above\n\nThe Lab is a room.\n\nPart of the lab is a lamp.\nMore.\n\nSection 2 - Below\n\nThe Pit is a room."));
        ui.Press("ctrl+f"); ui.Type("room"); ui.Press("enter"); ui.Expect("1 of 2, The Lab is a room.", "story.ni edit multi line selected room with help");
        ui.Press("f3"); ui.Expect("2 of 2, The Pit is a room.");
        ui.Press("f3"); ui.Expect("wrapped, 1 of 2, The Lab is a room.");
        ui.Press("ctrl+j"); ui.Expect("list Chapter 1 - Above 1 of 2 no filter");
        ui.Press("down"); ui.Expect("Section 2 - Below 2 of 2");
        ui.Press("enter"); ui.Expect("story.ni edit multi line Section 2 - Below with help");
        ui.Press("ctrl+j"); ui.Expect("list Section 2 - Below 2 of 2 no filter");
        ui.Type("a"); ui.Expect("Chapter 1 - Above 1 of 1");
        ui.Press("enter"); ui.Expect("story.ni edit multi line Chapter 1 - Above with help");
        ui.Press("ctrl+g"); ui.Type("5"); ui.Press("enter"); ui.Expect("story.ni edit multi line The Lab is a room. with help");
    }

    [Fact]
    public void UnsavedChangesAreAskedAboutOnClosing()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        var project = bench.Project("Cave", Cave);
        var app = ui.Spawn("Intfic", project)!;
        ui.Type("x");
        ui.Press("ctrl+w");
        ui.Expect("Cave has unsaved changes. Save button");
        ui.Press("enter");
        Assert.True(app.IsClosed);
        Assert.Equal("x" + Cave, File.ReadAllText(InformProject.SourceOf(project)));
    }

    [Fact]
    public void ProblemsAreReadFromWhatTheCompilerSays()
    {
        var problems = GameCompiler.Problems(
            "In Chapter 2 - Foo:\r\n"
            + "\x1b[1mC:\\My Games\\Cave.inform\\Source\\story.ni:15: \x1b[31mproblem: \x1b[0m In the sentence 'x' (source text, line 15), I was lost:\r\n"
            + "    if (c is not y - a condition): \r\n"
            + "\x1b[1m\x1b[31mproblem: \x1b[0m The project has no metadata.\r\n"
            + "\x1b[1mC:\\Ext\\Locks.i7x:4: \x1b[31mproblem: \x1b[0m No such door.\r\n"
            + "(Building BasicInformKit for architecture 32d)\r\n");
        Assert.Equal([
            new Problem(15, "In the sentence 'x', I was lost:\nif (c is not y - a condition):"),
            new Problem(null, "The project has no metadata."),
            new Problem(null, "Locks.i7x, line 4: No such door."),
        ], problems);
    }

    // ── Inform 6 ──

    private const string Cave6 = "!% -v8\nConstant Story \"Cave\";\nConstant Headline \"^A Game^by Viv^\";\n\nInclude \"Parser\";\nInclude \"VerbLib\";\n\n"
        + "Object Lab \"Lab\"\n\twith description \"A plain room.\",\n\thas light;\n\n"
        + "[ Initialise;\n\tlocation = Lab;\n];\n\nInclude \"Grammar\";\n";

    private static string Source6(Bench bench, string name, string text)
    {
        var path = bench.Sandbox.Path(name + ".inf");
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void ShiftSpaceCompletesAndIsASpaceInAText()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        var source = bench.Sandbox.Path("cave.inf");
        File.WriteAllText(source, "Include \"Parser\";\n[ Main;\nlocat\n];\n");
        ui.Spawn("Intfic", source);
        ui.Press("down"); ui.Press("down"); ui.Press("end");
        ui.Press("shift+space");
        ui.Expect("list location, global variable in parser.h 1 of 5 filter locat");
        ui.Press("enter"); ui.Expect("cave.inf edit multi line location with help");
        Assert.Equal("Include \"Parser\";\n[ Main;\nlocation\n];\n", bench.Source.Text);

        ui.Spawn("Intfic", bench.Project("Cave", Cave));
        // In a text it is a space, and anywhere else, a list: a game has
        // names before it is compiled.
        ui.Press("right"); ui.Press("shift+space");
        Assert.Equal("\" " + Cave[1..], bench.Source.Text);
        ui.Press("backspace"); ui.Press("left"); ui.Spoken();
        ui.Press("shift+space");
        Assert.Contains(ui.Spoken(), s => s.StartsWith("list ", StringComparison.Ordinal));
        ui.Press("escape");
        Assert.Equal(Cave, bench.Source.Text);
    }

    [Fact]
    public void Inform6IsACommandOfItsOwnAndRunsFromItsFile()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        var seven = ui.Spawn("Intfic", bench.Project("Seven", Cave));
        ui.Press("ctrl+shift+p"); ui.Type("IDE: Inform 6"); ui.Press("enter");
        ui.Press("escape");
        Assert.NotSame(seven, ui.Shell.Active);
        Assert.Equal(new Inform6Language().NewSource, bench.Source.Text);
        var path = Source6(bench, "Cave", Cave6);
        ui.Spawn("Intfic", path);
        ui.Expect("Cave, Intfic", "Cave.inf edit multi line !% -v8 with help");
        Assert.Empty(bench.Compiler.Requests);
        bench.Compiler.Results.Enqueue(Errors(new Problem(8, "No.")));
        ui.Press("f5");
        ui.UntilHeard(s => s.Contains("error"), "the errors");
        ui.Press("escape"); ui.Expect("Cave.inf edit multi line Object Lab \"Lab\" with help");
        ui.Press("f5");
        ui.Until(() => bench.Stories.Count == 1, "the game to start");
        Assert.Equal("Cave.z8", Path.GetFileName(bench.Stories[0].Path));
        // Nothing is left beside the source.
        Assert.Empty(Directory.GetFiles(bench.Sandbox.Path("."), "*.z8"));
    }

    [Fact]
    public void WarningsAreCountedAndSteppedThroughWhileTheGamePlays()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        ui.Spawn("Intfic", Source6(bench, "Cave", Cave6));
        var story = bench.Sandbox.Path("made.z8");
        File.WriteAllText(story, "story");
        bench.Compiler.Results.Enqueue(new BuildResult(story, [new Problem(8, "Warning: Odd.")]));
        ui.Press("f5");
        ui.UntilHeard(s => s == "1 warning.", "the warnings");
        Assert.Single(bench.Stories);
        // The game has the focus now, and F8 goes from there to the source.
        ui.Press("f8"); ui.Expect("Line 8: Warning: Odd.", "Cave.inf edit multi line Object Lab \"Lab\" with help");
    }

    [Fact]
    public void Inform6SettingsAreEditsOfTheSource()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        ui.Spawn("Intfic", Source6(bench, "Cave", Cave6));
        ui.Press("f7"); ui.Expect("Title edit selected Cave");
        ui.Type("The \"Cave\"");
        ui.Press("tab"); ui.Press("tab"); ui.Press("down"); ui.Press("down"); ui.Expect("Glulx, .ulx");
        ui.Press("tab"); ui.Press("space"); ui.Expect("checked");
        ui.Press("enter");
        Assert.Equal(Cave6.Replace("!% -v8\n", "!% -G\n!% -D\n").Replace("Story \"Cave\"", "Story \"The ~Cave~\""), bench.Source.Text);
        ui.Press("ctrl+z");
        Assert.Equal(Cave6, bench.Source.Text);
    }

    [Fact]
    public void Inform6SettingsAreReadAsTheCompilerReadsThem()
    {
        var six = new Inform6Language();
        GameSettings Of(string source) => six.Settings(null, source);
        Assert.Equal(".z5", Of("Constant Story \"X\";").Extension);
        Assert.Equal(".z8", Of("Switches v8s;\n").Extension);
        Assert.Equal(".z3", Of("!% -v3\nSwitches v8;\n").Extension);
        Assert.Equal(".ulx", Of("!% -~SG\n!% $MAX_LABELS=2\n").Extension);
        Assert.False(Of("!% -~D\n").TestingCommands);
        Assert.Contains(six.Formats(Of("!% -v3\n"), "!% -v3\n"), f => f.Name == "Z-machine, .z3");
        // PunyInform makes no Glulx.
        Assert.Equal([".z5", ".z8", ".z3"], six.Formats(Of("!% -v5\n"), "Include \"globals.h\";\n").Select(f => f.Settings.Extension));
        // Only what changed goes; the rest of a line stays.
        Assert.Equal("!% -~SCu\n!% $MAX_LABELS=2\n!% -v8\nX", six.Change(null, "!% -~SGCu\n!% $MAX_LABELS=2\nX", new() { Glulx = false, Blorb = false }));
        Assert.Equal(("Dark", "A \"Game\"\nby Viv"), six.Details("Constant Story = \"Dark\";\nConstant Headline \"^A ~Game~^\n   by Viv^\";"));
        Assert.Equal("!% -v8\nConstant Story \"A\";\nConstant Headline \"^B^\";\nX", six.ChangeDetails("!% -v8\nX", "A", "B"));
    }

    [Fact]
    public void Inform6ObjectsAndRoutinesAreListed() => Assert.Equal(
        [(0, "Class Room"), (1, "Room Lab \"The Lab\""), (3, "Object -> lamp \"brass lamp\""), (6, "Initialise routine")],
        new Inform6Language().Outline("Class Room\nRoom Lab \"The Lab\" with description \"x\",\n  has light;\nObject -> lamp \"brass lamp\"\n  with before [;\n  ];\n[ Initialise x;\n! Object no\nGlobal y;"));

    [Fact]
    public void Inform6IndentsAfterABraceAsTheSourceDoes()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        ui.Spawn("Intfic", Source6(bench, "Cave", "    if (x) {"));
        ui.Press("end");
        ui.Press("enter"); ui.Expect("new line", "8 spaces");
        ui.Type("y();");
        ui.Press("ctrl+["); ui.Expect("4 spaces");
        Assert.Equal("    if (x) {\n    y();", bench.Source.Text);
    }

    [Fact]
    public void AClosingBraceGoesBackToTheLineThatOpenedIt()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        ui.Spawn("Intfic", Source6(bench, "Cave", "    if (x) {"));
        ui.Press("end");
        ui.Press("enter"); ui.Expect("new line", "8 spaces");
        ui.Type("}"); ui.Expect("right brace", "4 spaces");
        Assert.Equal("    if (x) {\n    }", bench.Source.Text);
        // Undo takes back the move, and leaves the brace.
        ui.Press("ctrl+z");
        Assert.Equal("    if (x) {\n        }", bench.Source.Text);
        ui.Press("backspace");
        ui.Shell.Settings.Get("intfic", IntficJson.Default.IntficSettings).AutoIndent = false;
        ui.Type("}");
        Assert.Equal("    if (x) {\n        }", bench.Source.Text);
    }

    [Fact]
    public void ALineAndItsIndentAreUndoneTogether()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        const string text = "[ Foo;\n\tx = my_word";
        ui.Spawn("Intfic", Source6(bench, "Cave", text));
        ui.Press("ctrl+end");
        ui.Press("enter"); ui.Expect("my_word new line");
        Assert.Equal(text + "\n\t", bench.Source.Text);
        // One that clears its line is one too.
        ui.Press("enter"); ui.Expect("new line", "No tabs");
        Assert.Equal(text + "\n\n", bench.Source.Text);
        ui.Press("ctrl+z");
        Assert.Equal(text + "\n\t", bench.Source.Text);
        ui.Press("ctrl+z");
        Assert.Equal(text, bench.Source.Text);
        Assert.Equal(text.Length, bench.Source.CursorPosition);
        ui.Press("ctrl+z"); ui.Expect("Nothing to undo");
        ui.Press("ctrl+y");
        Assert.Equal(text + "\n\t", bench.Source.Text);
    }

    /// <summary>Typed with no key for indentation at all.</summary>
    [Fact]
    public void Inform6ObjectsAndRoutinesIndentThemselves()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        const string source = "Object lamp \"lamp\"\n\twith name 'lamp',\n\t\tbefore [;\n\t\t\tTake, Drop:\n\t\t\t\tif (x) {\n\t\t\t\t\ty();\n\t\t\t\t}\n\t\t\t\t\"No: [ never.\";\n\t\t\tRub: \"Ow.\";\n\t\t],\n\t\tcapacity 3,\n\thas light;\n"
            + "[ Foo;\n\tbar();\n];\nVerb 'foo'\n\t* noun -> Foo;\nConstant X;\n";
        ui.Spawn("Intfic", Source6(bench, "Cave", ""));
        foreach (var line in source.Split('\n')[..^1])
        {
            ui.Type(line.TrimStart('\t'));
            ui.Press("enter");
        }
        Assert.Equal(source, bench.Source.Text);
        ui.Type("Class Room");
        ui.Press("enter"); ui.Expect("Room new line", "1 tab");
        ui.Type("with a 1,");
        ui.Press("enter"); ui.Expect("new line", "2 tabs");
        ui.Type("has"); ui.Type(" "); ui.Expect("has space", "1 tab");
        ui.Type("light;");
        ui.Press("enter"); ui.Expect("new line", "No tabs");
    }

    /// <summary>Every line of the templates goes where Enter and the keys
    /// after it would put it.</summary>
    [Fact]
    public void Inform6TemplatesAreIndentedAsTyped()
    {
        foreach (var template in new Inform6Language().Templates.Take(2))
        {
            using var bench = new Bench();
            var ui = bench.Ui;
            ui.Spawn("Intfic", Source6(bench, "Cave", ""));
            foreach (var line in template.Source.Split('\n')[..^1])
            {
                ui.Type(line.TrimStart('\t'));
                ui.Press("enter");
            }
            Assert.Equal(template.Source, bench.Source.Text);
        }
    }

    [Theory]
    [InlineData("Object x; ! [\n[ Foo;\n\tx = \"[\";", null)]
    [InlineData("[ Broken; {\nObject x\n\thas light;", 12)]
    [InlineData("Object x;\n", null)]
    public void Inform6KnowsWhereADirectiveEnds(string source, int? ended) => Assert.Equal(ended, new Inform6Language().Ended(source));

    [Fact]
    public void BracesInTextAndCommentsAreNotCounted()
    {
        Assert.Equal(0, new Inform6Language().Opened("{ ! }\n\"}\" '}'\n}"));
        Assert.Equal(0, new CalmAdventureLanguage().Opened("{ // }\n\"}\"\n}"));
        Assert.Equal(0, new DialogLanguage().Opened("{ %% }\n\\}\n}"));
        Assert.Null(new Inform6Language().Opened("{\n\"text }"));
    }

    [Fact]
    public void AnOldInform6SourceStaysInLatin1()
    {
        using var sandbox = new IndexSandbox();
        var six = new Inform6Language();
        var path = sandbox.Path("old.inf");
        File.WriteAllBytes(path, [(byte)'c', 0xE9]);
        Assert.Equal("c\u00e9", six.Read(path));
        six.Write(path, "\u00e9c");
        Assert.Equal([0xE9, (byte)'c'], File.ReadAllBytes(path));
        six.Write(path, "\u0142");
        Assert.Equal("\u0142", six.Read(path));
    }

    /// <summary>The real Inform 6 and its library: errors in the source
    /// and beside it, the game a new one is, and exports without the
    /// debugging verbs.</summary>
    [Fact]
    public void TheRealInform6FindsErrorsMakesAGameAndExportsIt()
    {
        using var sandbox = new IndexSandbox();
        var six = new Inform6Language();
        var compiler = new GameCompiler(sandbox.Path("data"));
        Directory.CreateDirectory(sandbox.Path("\u0141\u00f3d\u017a (2)"));
        var path = sandbox.Path("\u0141\u00f3d\u017a (2)\\Cave.inf");
        BuildResult Build(string source, string? export = null)
        {
            six.Write(path, source);
            return compiler.Build(new BuildRequest(path, six.Settings(path, source), six.BuildFolder(path, sandbox.Path("data")), export), default);
        }
        File.WriteAllText(sandbox.Path("\u0141\u00f3d\u017a (2)\\mine.h"), "[ Mine; lob = 1; ];\n");
        var bad = Build(Cave6.Replace("has light", "has lihgt") + "Include \"mine\";\nInclude \"nowhere\";\n");
        Assert.Null(bad.Story);
        Assert.Equal(10, bad.Problems[0].Line);
        Assert.Contains(bad.Problems, p => p.Line == 1 && p.File == Path.Combine(Path.GetDirectoryName(path)!, "mine.h"));
        Assert.Equal("Couldn't find the file nowhere.h.", bad.Problems[^1].Text);
        Assert.Equal(18, bad.Problems[^1].Line);

        var warned = Build(Cave6 + "[ Spare; ];\n");
        Assert.NotNull(warned.Story);
        Assert.StartsWith("Warning: ", Assert.Single(warned.Problems).Text);

        foreach (var format in six.Formats(new() { Glulx = true, Blorb = false }, Cave6))
        {
            var target = sandbox.Path("Cave" + format.Settings.Extension);
            var exported = Build(six.Change(null, Cave6.Replace("plain", "caf\u00e9"), format.Settings), target);
            Assert.Null(exported.Failure);
            Assert.Empty(exported.Problems);
            Assert.Equal(format.Settings.Glulx ? (byte)'G' : (byte)format.Settings.Version, File.ReadAllBytes(target)[0]);
        }

        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (_, _) => throw new Exception("No MUD here"), null, _ => compiler));
        six.Write(path, six.NewSource);
        ui.Spawn("Intfic", path);
        ui.Press("f5");
        ui.UntilHeard(s => s.Contains("An empty room."), "the game to start", timeoutMs: 30000);
        // A debugging verb, which a run always has.
        ui.Type("random"); ui.Press("enter");
        ui.UntilHeard(s => s.Contains("predictable"), "the game's answer");
    }

    [Theory]
    [InlineData("\"Cave\" by Viv\n\nX", "Cave", "Viv", 13)]
    [InlineData("\"Cave\" by \"Viv & Co\"\n", "Cave", "Viv & Co", 20)]
    [InlineData("\"Cave\"", "Cave", "", 6)]
    [InlineData("The Lab is a room.", "", "", 0)]
    public void TheTitleLineIsRead(string source, string title, string author, int length) =>
        Assert.Equal((title, author, length), InformProject.TitleOf(source));

    [Fact]
    public void SettingsLeaveTheRestOfAnInformAppsFileAlone()
    {
        using var sandbox = new IndexSandbox();
        var project = sandbox.Path("Cave.inform");
        InformProject.Write(project, Cave);
        Assert.Equal(new GameSettings(), InformProject.ReadSettings(project));
        var path = Path.Combine(project, "Settings.plist");
        File.WriteAllText(path, """
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0"><dict>
            <key>IFMiscSettings</key><dict><key>IFSettingTestingTabShownCount</key><integer>4</integer></dict>
            <key>IFOutputSettings</key><dict><key>IFSettingCreateBlorb</key><false/><key>IFSettingZCodeVersion</key><integer>8</integer></dict>
            </dict></plist>
            """);
        var settings = InformProject.ReadSettings(project);
        Assert.Equal(new GameSettings { Glulx = false, Blorb = false }, settings);
        InformProject.WriteSettings(project, settings with { TestingCommands = true });
        Assert.Equal(settings with { TestingCommands = true }, InformProject.ReadSettings(project));
        Assert.Contains("IFSettingTestingTabShownCount", File.ReadAllText(path));
    }

    /// <summary>The real compiler: errors, a game to play, and an
    /// export, in a folder whose name is not in the system's code page,
    /// with the unpacked library left as it was.</summary>
    [Fact]
    public void TheRealCompilerFindsErrorsMakesAGameAndExportsIt()
    {
        using var sandbox = new IndexSandbox();
        var compiler = new GameCompiler(sandbox.Path("data"));
        var project = sandbox.Path("Łódź.inform");
        var glulx = new BuildRequest(project, new GameSettings(), Path.Combine(project, "Build"));
        InformProject.Write(project, "\"Cave\" by Viv\n\nThe Lab is a room.\n\nInstead of taking the sprocket:\n\tsay \"No.\";\n");
        var bad = compiler.Build(glulx, default);
        Assert.Null(bad.Failure);
        Assert.Equal(5, Assert.Single(bad.Problems).Line);

        var library = Directory.GetFiles(sandbox.Path("data"), "*", SearchOption.AllDirectories);
        // F5, with the real interpreter too.
        InformProject.Write(project, Cave);
        using var ui = new ShellTestUi(IntficProgram.Create(sandbox.Index, (_, _) => throw new Exception("No MUD here"), null, _ => compiler));
        ui.Spawn("Intfic", project);
        ui.Press("f5");
        ui.UntilHeard(s => s == "Lab", "the game to start", timeoutMs: 30000);
        ui.Type("jump"); ui.Press("enter");
        ui.UntilHeard(s => s == "No.", "the game's answer");
        Assert.All(library, path => Assert.Equal(2026 * 12, File.GetLastWriteTimeUtc(path).Year * 12 + File.GetLastWriteTimeUtc(path).Month - 1));

        var plain = sandbox.Path("Cave.inform");
        InformProject.Write(plain, Cave);
        var exported = compiler.Build(new BuildRequest(plain, new GameSettings(), Path.Combine(plain, "Build"), sandbox.Path("Cave.gblorb")), default);
        Assert.Null(exported.Failure);
        Assert.Equal("glulx-git.exe",Interpreters.For(exported.Story!));
    }
}
