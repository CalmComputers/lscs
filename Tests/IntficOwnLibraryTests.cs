using Lightspeed.Core;
using Lightspeed.Files;
using Lightspeed.Intfic;
using Lightspeed.Testing;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>Games on a library of the author's own in place of ours, in
/// TADS 3 and Inform 6: a copy made to change, one that is brought, its
/// files in the editor, and what follows a game saved elsewhere.</summary>
[Collection(IntficTemplateTests.Compilers)]
public sealed class IntficOwnLibraryTests
{
    private sealed class NoStory : IStoryProcess
    {
        public bool TryRead(out StoryEvent? item) { item = null; return false; }
        public void Send(string json) { }
        public void Dispose() { }
    }

    /// <summary>The game creator with the real compilers.</summary>
    private sealed class Bench : IDisposable
    {
        public IndexSandbox Sandbox { get; } = new();
        public List<string> Stories { get; } = new();
        public GameCompiler Compiler { get; }
        public ShellTestUi Ui { get; }

        public Bench()
        {
            Compiler = new GameCompiler(At("data"));
            Ui = new ShellTestUi(IntficProgram.Create(Sandbox.Index, (_, _) => throw new Exception("No MUD here"),
                path => { Stories.Add(path); return new NoStory(); }, _ => Compiler));
        }

        public string At(string name) => Sandbox.Path(name);

        public string Write(string name, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(At(name))!);
            File.WriteAllText(At(name), text);
            return At(name);
        }

        public string Read(string name) => File.ReadAllText(At(name));

        /// <summary>A new game on one of the libraries.</summary>
        public string Tads(TadsLibrary library)
        {
            var template = new Tads3Language().Templates.First(t => t.Tads == library);
            Write($"Cave\\{template.File}", template.Source);
            return Write("Cave\\Cave.t3m", TadsProject.New("Cave", Path.GetFileNameWithoutExtension(template.File), library));
        }

        public BuildResult Build(string project)
        {
            var language = GameLanguage.Of(project)!;
            return Compiler.Build(new BuildRequest(project, language.Settings(project, File.ReadAllText(project)), language.BuildFolder(project, At("data"))), default);
        }

        public void Command(string name) { Ui.Press("ctrl+shift+p"); Ui.Type(name); Ui.Press("enter"); }

        /// <summary>Choose a file in the dialog that is open.</summary>
        public void Pick(string path)
        {
            Sandbox.Index.ApplyCreate(path, isDirectory: false);
            Ui.Until(() => Ui.Shell.Active!.App.FocusedWidget is DirectoryPane, "the file dialog");
            var pane = (DirectoryPane)Ui.Shell.Active!.App.FocusedWidget!;
            pane.NavigateTo(Path.GetDirectoryName(path)!);
            Ui.Until(() => pane.SelectedItem is not null, "the folder");
            Ui.Type(Path.GetFileName(path));
            Assert.Equal(Path.GetFileName(path), pane.SelectedItem!.Name);
            Ui.Press("enter");
        }

        public SourceBox Source => (SourceBox)Ui.Shell.Active!.App.FocusedWidget!;
        public void Dispose() { Ui.Dispose(); Sandbox.Dispose(); }
    }

    private static void CopyAdv3(string to) => GameFiles.CopyFolder(Path.Combine(TadsCompiler.LibraryFolder, "adv3"), to);

    // ── TADS 3 ──

    [Fact]
    public void OurLibraryIsCopiedAndItsExtensionsWithIt()
    {
        using var bench = new Bench();
        var project = bench.Tads(TadsLibrary.Adv3);
        var text = bench.Read("Cave\\Cave.t3m");
        var plain = TadsProject.Customized(project, text);
        Assert.Equal([(Path.Combine(TadsCompiler.LibraryFolder, "adv3"), "adv3")], plain.Folders);
        Assert.Equal(text, plain.Text);
        // As Eric Eve's games name them, which is from inside its folder.
        const string lite = "-lib system\n-lib adv3Lite\n-source start\n-source fueled\n";
        var (folders, changed) = TadsProject.Customized(project, lite);
        Assert.Equal([(Path.Combine(TadsCompiler.UserLibraryFolder, "adv3Lite"), "adv3Lite")], folders);
        Assert.Equal("-lib system\n-lib adv3Lite/adv3Lite\n-source start\n-source adv3Lite/extensions/fueled\n", changed);
        Assert.Empty(TadsProject.Customized(project, "-source reflect\n-lib system\n-source main\n").Folders);
    }

    [Fact]
    public void ALibraryTakesThePlaceOfOneItCantBeUsedWith()
    {
        using var bench = new Bench();
        var project = bench.At("Cave\\Cave.t3m");
        bench.Write("Cave\\mine\\thing.t", "");
        bench.Write("Cave\\mine\\odd.t", "");
        var mine = bench.Write("Cave\\mine\\mine.tl", "name: Mine\nsource: thing\n");
        var odd = bench.Write("Cave\\mine\\odd.tl", "name: Odd\nsource: odd\n");
        const string text = "-lib system\n-lib adv3/adv3\n-source main\n";
        Assert.Equal(("adv3/adv3", "-lib system\n-lib mine/mine.tl\n-source main\n"), TadsProject.Replacing(project, text, mine));
        Assert.Null(TadsProject.Replacing(project, text, odd));
    }

    [Fact]
    public void WhatIsOutsideTheGamesFolderIsNamedInFullWhenItMoves()
    {
        using var bench = new Bench();
        string Full(string name) => bench.At(name).Replace('\\', '/');
        Assert.Equal($"-Fs {Full("shared")}\n-I {Full("shared/h")}\n-I own\n-lib {Full("shared/adv3/adv3")}\n-lib mylib/adv3\n-source main\n",
            TadsProject.Moved(bench.At("Cave\\Cave.t3m"), bench.At("Far\\Off\\Off.t3m"),
                "-Fs ../shared\n-I../shared/h\n-I own\n-lib ../shared/adv3/adv3\n-lib mylib/adv3\n-source main\n"));
    }

    [Fact]
    public void AGameGetsItsOwnLibraryToChange()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        var project = bench.Tads(TadsLibrary.Adv3);
        ui.Spawn("Intfic", project);
        bench.Command("Open Library File");
        ui.Expect("This game doesn't have its own library. Customize Library can make one.", "main.t edit multi line #charset \"utf-8\" with help");
        bench.Command("Customize Library");
        ui.Expect("Copied adv3 to the game's folder.", "main.t edit multi line #charset \"utf-8\" with help");
        Assert.Equal("Cave, Intfic", ui.Shell.Active!.Name);
        Assert.False(Directory.Exists(bench.At("Cave\\adv3.copying")));
        bench.Command("Customize Library");
        ui.Expect("This game already has its own library.", "main.t edit multi line #charset \"utf-8\" with help");

        bench.Command("Open Library File");
        ui.Type("score.t"); ui.Press("enter");
        Assert.Equal("adv3\\score.t", bench.Source.Name);
        var score = bench.Source.Text;
        ui.Type("// mine"); ui.Press("enter");
        ui.Press("ctrl+s"); ui.Expect("Saved.");
        Assert.StartsWith("// mine", bench.Read("Cave\\adv3\\score.t"));
        // It stays in the list until it is taken out.
        Assert.Equal("adv3\\score.t", bench.Source.Name);
        ui.Press("ctrl+pagedown"); Assert.Equal("Cave.t3m", bench.Source.Name);
        ui.Press("ctrl+pageup"); Assert.Equal("adv3\\score.t", bench.Source.Name);

        // A copy of the game has the library, with what is not saved in it.
        ui.Type("x");
        ui.Press("ctrl+shift+s"); ui.Press("tab"); ui.Type("Second"); ui.Press("enter");
        ui.Until(() => ui.Shell.Active!.Name == "Second, Intfic", "the copy");
        Assert.Contains("x", bench.Read("Second\\adv3\\score.t").Split('\n')[1][..1]);
        Assert.DoesNotContain("x" + score.Split('\n')[0], bench.Read("Cave\\adv3\\score.t"));
        Assert.True(File.Exists(bench.At("Second\\adv3\\en_us\\en_us.tl")));

        // Deleting the folder goes back to ours, and a save leaves it so.
        Directory.Delete(bench.At("Second\\adv3"), recursive: true);
        ui.Press("ctrl+pageup"); ui.Type(" "); ui.Press("ctrl+s"); ui.Expect("Saved.");
        Assert.False(Directory.Exists(bench.At("Second\\adv3")));
        ui.Press("ctrl+pagedown"); Assert.Equal("Second.t3m", bench.Source.Name);
    }

    [Fact]
    public void AFolderOfTheSameNameIsLeftAlone()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        var project = bench.Tads(TadsLibrary.Adv3);
        bench.Write("Cave\\adv3\\notes.txt", "mine");
        ui.Spawn("Intfic", project);
        bench.Command("Customize Library");
        ui.Expect("There is already something called adv3 in the game's folder.", "main.t edit multi line #charset \"utf-8\" with help");
        Assert.Equal(["notes.txt"], Directory.GetFiles(bench.At("Cave\\adv3")).Select(Path.GetFileName));
    }

    [Fact]
    public void AMistakeInTheLibraryIsGoneToAndAFileOfItOpensItsGame()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        var project = bench.Tads(TadsLibrary.Adv3);
        CopyAdv3(bench.At("Cave\\adv3"));
        var english = bench.At("Cave\\adv3\\en_us\\en_us.t");
        var file = bench.At("Cave\\adv3\\score.t");
        File.WriteAllText(file, "#error Mine\n" + File.ReadAllText(file));
        ui.Spawn("Intfic", project);
        ui.Press("f5");
        ui.UntilHeard(s => s.Contains("score.t, line 1: "), "the error", timeoutMs: 60000);
        ui.Press("escape"); ui.Expect("adv3\\score.t edit multi line #error Mine with help");
        ui.Press("shift+tab"); ui.Press("delete");
        ui.Press("home"); ui.Press("enter"); Assert.Equal("main.t", bench.Source.Name);
        ui.Press("f8"); Assert.Equal("adv3\\score.t", bench.Source.Name);

        Assert.Equal(project, TadsProject.Locate(english));
        ui.Spawn("Intfic", english);
        Assert.Equal("Cave, Intfic", ui.Shell.Active!.Name);
        Assert.Equal("adv3\\en_us\\en_us.t", bench.Source.Name);
    }

    [Fact]
    public void AnAddedLibraryReplacesOurs()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        var project = bench.Tads(TadsLibrary.Adv3);
        CopyAdv3(bench.At("Cave\\mylib"));
        ui.Spawn("Intfic", project);
        bench.Command("Add Existing File");
        bench.Pick(bench.At("Cave\\mylib\\adv3.tl"));
        ui.Expect("adv3.tl can't be used together with adv3/adv3. Replace adv3/adv3? Yes button alt y");
        ui.Press("enter");
        Assert.Equal("Cave.t3m", bench.Source.Name);
        ui.Press("ctrl+s"); ui.Expect("Saved.");
        Assert.Equal(TadsProject.New("Cave", "main").Replace("adv3/adv3", "mylib/adv3.tl"), bench.Read("Cave\\Cave.t3m"));
        var built = bench.Build(project);
        Assert.Null(built.Failure);
        Assert.NotNull(built.Story);
        // Again, it is there already.
        bench.Command("Add Existing File");
        bench.Pick(bench.At("Cave\\mylib\\adv3.tl"));
        Assert.Equal("mylib\\adv3.tl", bench.Source.Name);
        Assert.Equal("Cave, Intfic", ui.Shell.Active!.Name);
    }

    [Fact]
    public void ACopyOfAdv3LiteCompilesWithItsExtensions()
    {
        using var bench = new Bench();
        var project = bench.Tads(TadsLibrary.Adv3Lite);
        bench.Write("Cave\\Cave.t3m", "-D LANGUAGE=english\n-lib system\n-lib adv3Lite\n-source start\n-source fueled\n");
        bench.Ui.Spawn("Intfic", project);
        bench.Command("Customize Library");
        bench.Ui.Press("ctrl+s"); bench.Ui.Expect("Saved.");
        Assert.Contains("-lib adv3Lite/adv3Lite\n", bench.Read("Cave\\Cave.t3m"));
        File.AppendAllText(bench.At("Cave\\adv3Lite\\extensions\\fueled.t"), "\n#error Mine\n");
        Assert.Contains(bench.Build(project).Problems, p => p.File == bench.At("Cave\\adv3Lite\\extensions\\fueled.t"));
        // Without the copy, the same project is on ours.
        Directory.Delete(bench.At("Cave\\adv3Lite"), recursive: true);
        var built = bench.Build(project);
        Assert.Null(built.Failure);
        Assert.Empty(built.Problems);
        Assert.NotNull(built.Story);
    }

    // ── Inform 6 ──

    private static readonly Inform6Language Six = new();
    private const string Cave6 = "!% -v8\n!% ++include_path=mylib\nConstant Story \"Cave\";\nConstant Headline \"^x^\";\nInclude \"Parser\";\nInclude \"VerbLib\";\nInclude \"mine\";\n"
        + "Object Lab \"Lab\" with description \"Plain.\", has light;\n[ Initialise; location = Lab; ];\nInclude \"Grammar\";\n";

    [Fact]
    public void TheHeaderSaysWhereInform6Looks()
    {
        var ours = GameCompiler.Library6For("");
        static List<string> Path6(string header) => Inform6Language.IncludePath(header, "C:\\g");
        Assert.Equal(["C:\\g", ours], Path6("!% -v8\n"));
        Assert.Equal(["C:\\g\\my lib", "C:\\g", ours], Path6("!% ++include_path=\"my lib\" ! mine\n"));
        Assert.Equal(["C:\\b", "C:\\g\\a", "C:\\g", ours], Path6("!% ++a\n!% \"++Include_Path=C:\\b\\\"\n"));
        Assert.Equal(["C:\\g", "C:\\lib"], Path6("!% +include_path=,../lib;\n"));
        // Another path, and one that is not in the header.
        Assert.Equal(["C:\\g", ours], Path6("!% +code_path=out\nConstant X;\n!% ++include_path=late\n"));
        Assert.Equal([ours], Inform6Language.IncludePath("!% ++include_path=mylib\n", null));
    }

    [Fact]
    public void Inform6sOwnLibraryIsKnownToTheEditor()
    {
        using var bench = new Bench();
        var ui = bench.Ui;
        var project = bench.Write("Game\\Cave.inf", Cave6);
        var mine = bench.Write("Game\\mylib\\mine.h", "! a comment\n[ Wibble n;\n  return n;\n];\n");
        Assert.Empty(Six.Survey(project, Cave6, _ => null, () => null).Missing);
        Assert.Equal([mine], Six.Own(project, Cave6).Files);
        var items = Six.Completer.Complete(new([new("Cave.inf", project, Cave6)], 0, Cave6.IndexOf("location =", StringComparison.Ordinal), Path.GetDirectoryName(project), null));
        Assert.Equal("Wibble, routine in mine.h, takes n", items.Find(i => i.Name == "Wibble")?.Value);

        ui.Spawn("Intfic", project);
        bench.Command("Open Library File"); ui.Expect("list mine.h, mylib");
        ui.Press("enter"); ui.Expect("mylib\\mine.h edit multi line ! a comment with help");
        ui.Press("shift+tab"); ui.Press("delete");
        // A mistake in it opens it again.
        File.WriteAllText(mine, "! a comment\n[ Wibble n;\n  return wobble;\n];\n");
        ui.Press("f5");
        ui.UntilHeard(s => s.Contains("mine.h, line 3: "), "the error", timeoutMs: 30000);
        ui.Press("escape"); ui.Expect("mylib\\mine.h edit multi line   return wobble; with help");

        Directory.CreateDirectory(bench.At("Far"));
        ui.Press("ctrl+shift+s"); ui.Press("tab"); ui.Type(bench.At("Far\\Second")); ui.Press("enter");
        ui.Until(() => File.Exists(bench.At("Far\\Second.inf")), "the copy");
        Assert.Equal(bench.Read("Game\\mylib\\mine.h"), bench.Read("Far\\mylib\\mine.h"));
        Assert.Equal(Cave6, bench.Read("Far\\Second.inf"));
    }

    [Fact]
    public void AnInform6LibraryOutsideTheGamesFolderIsNamedInFullWhenItMoves()
    {
        Assert.Equal("!% -v8\n!% \"++include_path=C:\\my lib,own\"\nx\n", Six.Moved("C:\\g\\a.inf", "C:\\h\\a.inf", "!% -v8\n!% \"++include_path=../my lib,own\"\nx\n"));
        Assert.Equal("!% ++include_path=../lib\n", Six.Moved("C:\\g\\a.inf", "C:\\g\\b.inf", "!% ++include_path=../lib\n"));
    }
}
