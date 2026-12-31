using Lightspeed.Core;
using Lightspeed.Intfic;
using Lightspeed.Testing;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>Inform 7 games of several files: parts of the story that its
/// headings name, and extensions in the game's materials, on the real
/// compiler.</summary>
[Collection(IntficTemplateTests.Compilers)]
public sealed class IntficInformFilesTests : IDisposable
{
    private static readonly Inform7Language Seven = new();

    private readonly IndexSandbox _sandbox = new();
    private readonly string _home = InformExtension.Home;
    private readonly GameCompiler _compiler;
    private readonly ShellTestUi _ui;

    public IntficInformFilesTests()
    {
        InformExtension.Home = _sandbox.Path("Inform");
        _compiler = new GameCompiler(_sandbox.Path("data"));
        _ui = new ShellTestUi(IntficProgram.Create(_sandbox.Index, (_, _) => throw new Exception("No MUD here"), null, _ => _compiler));
    }

    public void Dispose()
    {
        InformExtension.Home = _home;
        _ui.Dispose();
        _sandbox.Dispose();
    }

    private SourceBox Source => (SourceBox)_ui.Shell.Active!.App.FocusedWidget!;
    private string At(string name) => _sandbox.Path(name);

    private string Write(string name, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(name))!);
        File.WriteAllText(At(name), text);
        return At(name);
    }

    private string Game(string source)
    {
        InformProject.Write(At("Cave.inform"), source);
        return At("Cave.inform");
    }

    private const string Kitchen = "Cave.materials\\Source\\kitchen.i7";
    private const string Lamps = "Cave.materials\\Extensions\\Viv Test\\Lamps.i7x";
    private const string LampsText = "Version 1 of Lamps by Viv Test begins here.\n\nA lamp is a kind of device.\n\nLamps ends here.\n";
    private const string Cave = "\"Cave\" by Viv Test\n\nInclude Lamps by Viv Test.\n\nThe Hall is a room. \"A grand hall.\"\n\nPart 1 - Kitchen (see \"kitchen.i7\")\n";
    private const string KitchenText = "Part 1 - Kitchen\n\nThe Kitchen is north of the Hall. \"A warm kitchen.\"\n";

    [Fact]
    public void ItsFilesAreFoundAndOnlyPartsAreToBeMade()
    {
        var project = Game("");
        Write(Kitchen, "Part 1\n\nSection 1 - Pans (see pans.i7)\n\nInclude Oil by Viv Test.\n");
        Write(Lamps, LampsText + "\n---- DOCUMENTATION ----\n\nInclude Wicks by Viv Test.\n");
        Write("Cave.materials\\Extensions\\Viv Test\\Oil-v1_2.i7x", "");
        Write("Cave.materials\\Extensions\\Viv Test\\Wicks.i7x", "");
        var game = Seven.Survey(project, """
            "Cave"

            Include version 1 of Lamps by Viv Test. Include Elsewhere by Viv Test.

            [Include Wicks by Viv Test.]

            Chapter 1 - Kitchen (see "kitchen.i7")

            Chapter 2 - Let me see

            Chapter 3 - Attic - see "attic.i7"

            Instead of jumping, say "Include Wicks by Viv Test. ".
            """.ReplaceLineEndings("\n"), _ => null, () => null);
        Assert.Equal([InformProject.SourceOf(project), At(Kitchen), At("Cave.materials\\Extensions\\Viv Test\\Oil-v1_2.i7x"), At(Lamps)],
            game.Files.OrderBy(f => f.EndsWith("Lamps.i7x", StringComparison.Ordinal)));
        Assert.Equal(["pans.i7", "attic.i7"], game.Missing.Order(StringComparer.Ordinal).Reverse().Select(m => Path.GetFileName(m)!));
        foreach (var path in game.Files.Concat(game.Missing)) Assert.Equal(path, Seven.FilePath(project, Seven.FileName(project, path)));
        Assert.Equal("Lamps by Viv Test", Seven.FileName(project, At(Lamps)));
    }

    [Fact]
    public void AFileIsPutInAndTakenOut()
    {
        const string bare = "\"Cave\" by Viv\n\nThe Hall is a room.\n";
        Assert.Equal(bare + "\nPart - Kitchen (see \"kitchen.i7\")\n", Seven.With(bare, "kitchen.i7", Seven.NewFile("kitchen.i7", bare)));
        // At the level the story has.
        Assert.StartsWith("Chapter - Kitchen\n", Seven.NewFile("kitchen.i7", bare + "\nSection 1 - A\n\nChapter 1 - B\n\nSection 2 - C\n"));
        Assert.StartsWith("Section - Attic\n", Seven.NewFile("attic.i7", bare + "\nChapter 1 - B\n\nSection 1 - Kitchen (see \"kitchen.i7\")\n"));
        Assert.Equal("\"Cave\" by Viv\n\nInclude Lamps by Viv Test.\n\nThe Hall is a room.\n", Seven.With(bare, "Lamps by Viv Test", LampsText));
        var project = Game("");
        var main = InformProject.SourceOf(project);
        Assert.DoesNotContain("Lamps", Seven.Without(project, main, Cave, At(Lamps)));
        Assert.DoesNotContain("Kitchen", Seven.Without(project, main, Cave, At(Kitchen)));
    }

    [Fact]
    public void AStoryIsWrittenInSeveralFilesAndPlayed()
    {
        _ui.Spawn("Intfic", Game("\"Cave\" by Viv Test\n\nThe Hall is a room. \"A grand hall.\"\n"));
        _ui.Expect("Cave, Intfic", "story.ni edit multi line \"Cave\" by Viv Test with help");
        _ui.Press("ctrl+n"); _ui.Expect("edit blank");
        _ui.Type("kitchen"); _ui.Press("enter");
        Assert.Equal("kitchen.i7", Source.Name);
        _ui.Type("The Kitchen is north of the Hall. \"A warm kitchen.\" The torch is a lamp in the Kitchen.");
        // The author is the story's, unless it is given.
        _ui.Press("ctrl+n"); _ui.Type("Lamps.i7x"); _ui.Press("enter");
        Assert.Equal("Lamps by Viv Test", Source.Name);
        _ui.Type("A lamp is a kind of device.");
        _ui.Press("shift+tab"); _ui.Press("home"); _ui.Press("enter");
        Assert.Equal("\"Cave\" by Viv Test\n\nInclude Lamps by Viv Test.\n\nThe Hall is a room. \"A grand hall.\"\n\nPart - Kitchen (see \"kitchen.i7\")\n", Source.Text);
        _ui.Press("f5");
        _ui.UntilHeard(s => s.Contains("A grand hall."), "the game", timeoutMs: 30000);
        _ui.Type("north"); _ui.Press("enter");
        _ui.UntilHeard(s => s.Contains("A warm kitchen."), "the other file's room");
        Assert.True(File.Exists(At(Kitchen)));
        Assert.True(File.Exists(At(Lamps)));

        // An error goes to the file it is in.
        _ui.Press("alt+s");
        _ui.Press("ctrl+pagedown");
        while (Source.Name != "kitchen.i7") _ui.Press("ctrl+pagedown");
        _ui.Press("ctrl+end"); _ui.Type("\n"); _ui.Press("enter"); _ui.Press("enter"); _ui.Type("The pan is a flibber.");
        _ui.Press("ctrl+pageup"); _ui.Drain();
        _ui.Press("f5");
        _ui.UntilHeard(s => s.Contains("1 error"), "the error", timeoutMs: 30000);
        _ui.Press("escape");
        Assert.Equal("kitchen.i7", Source.Name);
        Assert.Equal("The pan is a flibber.", Source.LineTextAt(Source.CursorPosition));
    }

    [Fact]
    public void ErrorsNameTheGamesOwnFiles()
    {
        var project = Game(Cave);
        Write(Kitchen, KitchenText + "\nThe pan is a flibber.\n");
        Write(Lamps, LampsText);
        BuildResult Build() => _compiler.Build(new BuildRequest(project, new GameSettings(), Path.Combine(project, "Build")), default);
        var problem = Assert.Single(Build().Problems);
        Assert.Equal((5, At(Kitchen)), (problem.Line, problem.File));
        Assert.StartsWith("kitchen.i7, line 5: The sentence 'The pan is a flibber' appears to say", problem.ToString());
        Write(Kitchen, KitchenText);
        Write(Lamps, LampsText.Replace("device", "flibber"));
        problem = Assert.Single(Build().Problems);
        Assert.Equal((3, At(Lamps)), (problem.Line, problem.File));
        Assert.StartsWith("Lamps.i7x, line 3: You wrote 'A lamp is a kind of flibber': but", problem.ToString());
    }

    [Fact]
    public void AHeadingMakesItsFileAndSaveAsTakesThemAll()
    {
        Write(Lamps, LampsText);
        _ui.Spawn("Intfic", Game(Cave)); _ui.Drain();
        _ui.Press("ctrl+shift+s"); _ui.Press("tab"); _ui.Type("Second"); _ui.Press("enter");
        _ui.Expect("Saved. Created kitchen.i7.", "story.ni edit multi line \"Cave\" by Viv Test with help");
        Assert.Equal("Part 1 - Kitchen\n\n", File.ReadAllText(At("Second.materials\\Source\\kitchen.i7")));
        Assert.Equal(LampsText, File.ReadAllText(At("Second.materials\\Extensions\\Viv Test\\Lamps.i7x")));
        Assert.Equal(Cave, File.ReadAllText(InformProject.SourceOf(At("Second.inform"))));
        Assert.False(File.Exists(At(Kitchen)));
        // What is changed from now on is the copy's.
        while (Source.Name != "Lamps by Viv Test") _ui.Press("ctrl+pagedown");
        _ui.Press("ctrl+end"); _ui.Type("x"); _ui.Press("ctrl+s");
        Assert.Equal(LampsText, File.ReadAllText(At(Lamps)));
        Assert.Equal(LampsText + "x", File.ReadAllText(At("Second.materials\\Extensions\\Viv Test\\Lamps.i7x")));
    }

    [Fact]
    public void AGameThatIsNotSavedRunsWithItsParts()
    {
        _ui.Spawn("Intfic", "ide:inform7");
        _ui.Press("escape");
        Source.Text = "\"Cave\" by Viv Test\n\nThe Hall is a room. \"A grand hall.\"\n\nPart 1 - Kitchen (see \"kitchen.i7\")\n";
        _ui.Drain();
        _ui.Press("f5");
        _ui.UntilHeard(s => s.Contains("A grand hall."), "the game", timeoutMs: 30000);
        _ui.Press("alt+s"); _ui.Press("ctrl+pagedown");
        Assert.Equal("kitchen.i7", Source.Name);
        Assert.Equal("Part 1 - Kitchen\n\n", Source.Text);
        Assert.False(File.Exists(At(Kitchen)));
    }

    [Fact]
    public void AnExtensionIsOneFile()
    {
        _ui.Spawn("Intfic", Write("Lamps.i7x", LampsText)); _ui.Drain();
        _ui.Press("ctrl+n"); _ui.Expect("An extension is a single file.");
        _ui.Press("shift+tab"); _ui.Drain();
        _ui.Press("delete"); _ui.Expect("An extension is a single file.");
    }

    [Fact]
    public void DeleteTakesAPartOutAndLeavesItsFile()
    {
        Game(Cave);
        Write(Kitchen, KitchenText);
        Write(Lamps, LampsText);
        _ui.Spawn("Intfic", At(Kitchen)); _ui.Drain();
        _ui.Press("shift+tab"); _ui.Expect("Files list kitchen.i7 with help");
        _ui.Press("delete"); _ui.Expect("Lamps by Viv Test");
        _ui.Press("home"); _ui.Press("enter");
        Assert.Equal("story.ni", Source.Name);
        Assert.DoesNotContain("kitchen", Source.Text);
        Assert.Contains("Include Lamps", Source.Text);
        Assert.True(File.Exists(At(Kitchen)));
    }

    [Fact]
    public void APartOpensItsGameAndOnesFromElsewhereAreCopiedIn()
    {
        var project = Game(Cave);
        Write(Kitchen, KitchenText);
        Write(Lamps, LampsText);
        _ui.Spawn("Intfic", At(Kitchen));
        _ui.Expect("Cave, Intfic", "kitchen.i7 edit multi line Part 1 - Kitchen with help");

        var attic = Write("other\\attic.i7", "Part 2 - Attic\n\nThe Attic is a room.\n");
        Assert.Equal((At("Cave.materials\\Source\\attic.i7"), null), Seven.BringIn(project, attic));
        Assert.True(File.Exists(attic));
        Assert.Equal((null, "bare.i7 has to start with a heading, such as Part - Kitchen."), Seven.BringIn(project, Write("other\\bare.i7", "The Attic is a room.\n")));
        Assert.Equal((At(Lamps), null), Seven.BringIn(project, Write("other\\Lamps.i7x", LampsText)));
        Assert.Equal((null, "This game already has a different Lamps by Viv Test."), Seven.BringIn(project, Write("other\\Lamps.i7x", LampsText + "More.")));
    }

    [Fact]
    public void ExtraFoldersAreLookedInLast()
    {
        var folders = (SettingDescriptor.PathList)IntficProgram.DeclareSettings(_ui.Shell).Single(d => d.Name == "Extra Inform 7 extension folders");
        Write("more\\Extensions\\Viv Test\\Lamps.i7x", LampsText);
        Directory.CreateDirectory(At("empty"));
        Assert.Equal((false, "There is no Extensions folder in it"), folders.Add(At("empty")));
        Assert.Equal((false, "Not a folder"), folders.Add(At("nowhere")));
        Assert.Equal((true, $"Added {At("more")}"), folders.Add(At("more\\Extensions")));
        Assert.Equal((false, "Already listed"), folders.Add(At("more")));

        var project = Game("\"Cave\"\n\nInclude Lamps by Viv Test.\n\nThe Hall is a room. The torch is a lamp in the Hall.\n");
        var request = new BuildRequest(project, new GameSettings(), Path.Combine(project, "Build"));
        Assert.Null(_compiler.Build(request, default).Story);
        var compiler = new GameCompiler(At("data"), new IntficSettings { ExtensionFolders = folders.Get() });
        Assert.NotNull(compiler.Build(request, default).Story);
        // An installed one is used before it.
        Write("Inform\\Extensions\\Viv Test\\Lamps.i7x", LampsText.Replace("device", "flibber"));
        Assert.Null(compiler.Build(request, default).Story);
        Assert.Equal($"Removed {At("more")}", folders.Remove(At("more")));
        Assert.Empty(folders.Get());
    }
}
