using Lightspeed.Intfic;
using Lightspeed.Testing;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>Inform 7 extensions in the game creator, with the real
/// compiler and interpreter wherever something is run.</summary>
[Collection(IntficTemplateTests.Compilers)]
public sealed class IntficExtensionTests : IDisposable
{
    private readonly IndexSandbox _sandbox = new();
    private readonly string _home = InformExtension.Home;
    private readonly GameCompiler _compiler;
    private readonly ShellTestUi _ui;

    public IntficExtensionTests()
    {
        // Never the real one, which is in the user's documents.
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

    private const string Lamps = """
        Version 2 of Lamps by Viv Test begins here.

        "Adds lamps."

        Chapter 1 - The kind

        A lamp is a kind of device.

        Lamps ends here.

        ---- DOCUMENTATION ----

        A lamp is a device:

        	The torch is a lamp.

        Section: Using them

        Example: * Den - One lamp.

        	*: "Den"

        	Include Lamps by Viv Test.

        	The Den is a room. "A brass den."

        Then we add the lamp.

        	{**}The brass lamp is a lamp in the Den.

        Example: ** Attic - Another.

        	*: "Attic"

        	Include version 2 of Lamps by Viv Test.

        	The Attic is a room. "A dusty attic."

        """;

    private static string Text => Lamps.ReplaceLineEndings("\n");

    private string Write(string source, string name = "Lamps.i7x")
    {
        var path = _sandbox.Path(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, source);
        return path;
    }

    private BuildResult Build(string path, string? example = null) => _compiler.Build(
        new BuildRequest(path, Inform7ExtensionLanguage.Instance.Settings(path, File.ReadAllText(path)), _sandbox.Path("build")) { Example = example }, default);

    private static int LineOf(string source, string text) => Array.FindIndex(source.Split('\n'), l => l.Contains(text)) + 1;

    [Theory]
    [InlineData("Version 1 of Lamps by Viv Test begins here.\n", "Lamps", "Viv Test")]
    [InlineData("Version 3/040426 of Lamps (for Glulx only) by Viv Test begins here.", "Lamps", "Viv Test")]
    [InlineData("Version 1.2.3 of Lamps And More by Viv begins here.", "Lamps And More", "Viv")]
    [InlineData("Lamps by Viv begins here.", "Lamps", "Viv")]
    [InlineData("\"Lamps\" by Viv\n", "", "")]
    public void TheFirstLineIsRead(string source, string title, string author) => Assert.Equal((title, author), InformExtension.TitleOf(source));

    [Fact]
    public void ATitleIsChangedEverywhereItIsUsed()
    {
        var changed = InformExtension.Retitled(Text, "Lanterns", "Rory");
        Assert.Equal(Text.Replace("Lamps by Viv Test", "Lanterns by Rory").Replace("Lamps ends", "Lanterns ends"), changed);
    }

    [Fact]
    public void ExamplesArePastedAsInformDoes()
    {
        var examples = InformExtension.Examples(Text);
        Assert.Equal(["Den", "Attic"], examples.Select(e => e.Title));
        var test = InformExtension.Test(Text, null);
        Assert.StartsWith("\"Den\"\n\nInclude Lamps by Viv Test.\n\nThe Den is a room. \"A brass den.\"\n", test.Source);
        Assert.EndsWith("\nThe brass lamp is a lamp in the Den.\n\n", test.Source);
        Assert.DoesNotContain("Then we add", test.Source);
        Assert.StartsWith("\"Attic\"", InformExtension.Test(Text, "Attic").Source);
        // One that forgets to include it does all the same.
        Assert.Contains("Include Lamps by Viv Test.", InformExtension.Test(Text.Replace("\tInclude", "\tIgnore"), null).Source);
        Assert.Contains("Include Lamps by Viv Test.", InformExtension.Test("Lamps by Viv Test begins here.\n\nLamps ends here.\n", null).Source);
    }

    [Fact]
    public void HeadingsAndExamplesAreListed() => Assert.Equal(
        ["Chapter 1 - The kind", "Section: Using them", "Example: * Den - One lamp.", "Example: ** Attic - Another."],
        InformExtension.Outline(Text).Select(h => h.Text));

    [Fact]
    public void ErrorsAreOnTheExtensionsOwnLines()
    {
        var inIt = Text.Replace("a kind of device", "a kind of flibber");
        var problem = Build(Write(inIt)).Problems[0];
        Assert.Equal(LineOf(inIt, "flibber"), problem.Line);
        Assert.Null(problem.File);
        Assert.StartsWith("You wrote 'A lamp is a kind of flibber': but I don't recognise that", problem.Text);

        var inExample = Text.Replace("lamp in the Den.", "flibber in the Den.");
        problem = Assert.Single(Build(Write(inExample)).Problems);
        Assert.Equal(LineOf(inExample, "flibber"), problem.Line);
        Assert.DoesNotContain("source text, line", problem.Text);
        // The other example has nothing wrong with it.
        Assert.NotNull(Build(Write(inExample), "Attic").Story);

        problem = Assert.Single(Build(Write(Text.Replace("Version 2 of ", "\"Lamps\"\n"))).Problems);
        Assert.Equal(1, problem.Line);
    }

    [Fact]
    public void TheCopyBeingWrittenIsUsedAndItsNeighboursAreFound()
    {
        // A newer one that is installed, and doesn't compile.
        Write(Text.Replace("Version 2 of", "Version 9 of").Replace("kind of device", "kind of flibber"), "Inform\\Extensions\\Viv Test\\Lamps.i7x");
        Assert.NotNull(Build(Write(Text)).Story);
        // In a game's materials, beside one it needs.
        Write("Version 1 of Oil by Viv Test begins here.\n\nAn oil is a kind of thing.\n\nOil ends here.\n", "Cave.materials\\Extensions\\Viv Test\\Oil.i7x");
        var beside = Write(Text.Replace("A lamp is a kind of device.", "Include Oil by Viv Test.\n\nA lamp is a kind of oil."), "Cave.materials\\Extensions\\Viv Test\\Lamps.i7x");
        var built = Build(beside);
        Assert.Empty(built.Problems);
        Assert.NotNull(built.Story);
        // One that is a folder.
        built = Build(Write(Text, "Lamps-v2.i7xd\\Source\\Lamps.i7x"));
        Assert.Empty(built.Problems);
        Assert.NotNull(built.Story);
        Assert.False(File.Exists(_sandbox.Path("Lamps-v2.i7xd\\extension_metadata.json")));
    }

    [Fact]
    public void ANewExtensionIsATemplateAndRunsUnsaved()
    {
        _ui.Spawn("Intfic", "ide:inform7");
        _ui.Expect("Untitled, Intfic", "list Standard Rules");
        _ui.Press("end"); _ui.Expect("Extension, for other games to use");
        _ui.Wait(60);
        _ui.Press("tab"); _ui.Expect("Title edit selected Untitled");
        _ui.Type("Lamps");
        // It has no format and nothing to test with, but needs an author.
        _ui.Press("tab"); _ui.Expect("Author edit blank");
        _ui.Press("tab"); _ui.Expect("Create button");
        _ui.Press("enter"); _ui.Expect("Enter an author.");
        _ui.Press("shift+tab"); _ui.Type("Viv Test");
        _ui.Press("enter"); _ui.Expect("Untitled.i7x edit multi line Version 1 of Lamps by Viv Test begins here. with help");
        Assert.Contains("\nLamps ends here.\n", Source.Text);
        Assert.Contains("\tInclude Lamps by Viv Test.\n", Source.Text);
        _ui.Press("f5");
        _ui.UntilHeard(s => s.Contains("Example Location"), "the example", timeoutMs: 30000);
        Assert.Equal("Untitled, Intfic", _ui.Shell.Active!.Name);
    }

    [Fact]
    public void TheExampleAtTheCursorIsRunAndThenAgain()
    {
        _ui.Spawn("Intfic", Write(Text));
        _ui.Expect("Lamps, Intfic", "Lamps.i7x edit multi line Version 2 of Lamps by Viv Test begins here. with help");
        _ui.Press("f5");
        _ui.UntilHeard(s => s.Contains("A brass den."), "the first example", timeoutMs: 30000);
        _ui.Press("alt+s");
        Source.CursorPosition = Text.IndexOf("The Attic", StringComparison.Ordinal);
        _ui.Press("f5");
        _ui.UntilHeard(s => s.Contains("A dusty attic."), "the example at the cursor", timeoutMs: 30000);
        _ui.Press("alt+s");
        Source.CursorPosition = 0;
        _ui.Press("f5");
        _ui.UntilHeard(s => s.Contains("A dusty attic."), "the same one again", timeoutMs: 30000);
    }

    [Fact]
    public void InstallingPutsItWhereGamesFindIt()
    {
        var path = Write(Text);
        var installed = _sandbox.Path("Inform\\Extensions\\Viv Test\\Lamps.i7x");
        _ui.Spawn("Intfic", path); _ui.Drain();
        _ui.Press("f6"); _ui.Expect("Install for list All of your games");
        _ui.Press("enter"); _ui.Expect("Installed Lamps by Viv Test.", "Lamps.i7x edit multi line Version 2 of Lamps by Viv Test begins here. with help");
        Assert.Equal(File.ReadAllText(path), File.ReadAllText(installed));
        var game = _sandbox.Path("Cave.inform");
        InformProject.Write(game, "\"Cave\"\n\nInclude Lamps by Viv Test.\n\nThe Lab is a room. The torch is a lamp in the Lab.\n");
        Assert.NotNull(_compiler.Build(new BuildRequest(game, new GameSettings(), Path.Combine(game, "Build")), default).Story);

        _ui.Press("ctrl+end"); _ui.Type("More."); _ui.Drain();
        _ui.Press("f6"); _ui.Expect("Install for list All of your games");
        _ui.Press("enter"); _ui.Expect("Lamps by Viv Test is already installed. Replace it? Yes button alt y");
        Assert.DoesNotContain("More.", File.ReadAllText(installed));
        _ui.Press("enter"); _ui.Expect("Installed Lamps by Viv Test.", "Lamps.i7x edit multi line More. with help");
        Assert.EndsWith("More.", File.ReadAllText(installed));

        // In the materials of one game.
        _sandbox.Index.ApplyCreate(game, isDirectory: true);
        _ui.Press("f6"); _ui.Press("down"); _ui.Expect("One game");
        _ui.Press("enter"); _ui.Type("Cave.inform"); _ui.Drain();
        _ui.Press("enter"); _ui.Expect("Installed Lamps by Viv Test in Cave.", "Lamps.i7x edit multi line More. with help");
        Assert.True(File.Exists(_sandbox.Path("Cave.materials\\Extensions\\Viv Test\\Lamps.i7x")));

        _ui.Spawn("Intfic", installed); _ui.Drain();
        _ui.Press("f6"); _ui.Drain();
        _ui.Press("enter"); _ui.Expect("This is the installed copy.", "Lamps.i7x edit multi line Version 2 of Lamps by Viv Test begins here. with help");
    }

    [Fact]
    public void AGameAndAnExtensionOpenInOneEditorAndTheTitleIsASetting()
    {
        var game = _sandbox.Path("Cave.inform");
        InformProject.Write(game, "\"Cave\"\n\nThe Lab is a room.\n");
        var lamps = Write(Text);
        _sandbox.Index.ApplyCreate(lamps, isDirectory: false);
        var here = _ui.Spawn("Intfic", game);
        _ui.Press("ctrl+o");
        _ui.Type("Lamps.i7x"); _ui.Press("enter");
        Assert.Same(here, _ui.Shell.Active);
        Assert.Equal("Lamps, Intfic", here!.Name);
        Assert.Equal(Text, Source.Text);
        _ui.Drain();
        _ui.Press("f7"); _ui.Expect("Title edit selected Lamps");
        _ui.Type("Lanterns");
        _ui.Press("tab"); _ui.Expect("Author edit selected Viv Test");
        _ui.Press("tab"); _ui.Expect("Save button");
        _ui.Press("enter");
        Assert.Equal(Text.Replace("Lamps by", "Lanterns by").Replace("Lamps ends", "Lanterns ends"), Source.Text);
        // All one edit.
        _ui.Press("ctrl+z");
        Assert.Equal(Text, Source.Text);
    }

    [Fact]
    public void AParagraphOfAnExampleStaysIndented()
    {
        _ui.Spawn("Intfic", Write(Text));
        Source.CursorPosition = Text.IndexOf(" \"A dusty attic.\"", StringComparison.Ordinal);
        _ui.Press("end"); _ui.Press("enter"); _ui.Press("enter"); _ui.Type("x");
        Assert.Contains("\tThe Attic is a room. \"A dusty attic.\"\n\n\tx\n", Source.Text);
        // Outside one, a paragraph starts at the margin as ever.
        Source.CursorPosition = Text.IndexOf("Lamps ends", StringComparison.Ordinal) - 1;
        _ui.Press("ctrl+]"); _ui.Press("enter"); _ui.Type("y");
        Assert.Contains("a kind of device.\n\ny\nLamps ends here.", Source.Text);
    }

    [Fact]
    public void ExtensionFilesRouteToIntfic() => Assert.Equal(new Lightspeed.Core.OpenRoute.Internal("Intfic"),
        new Lightspeed.Core.FileRouter([IntficProgram.Create(_sandbox.Index)]).Resolve(_sandbox.Path("Lamps.i7x"), isDirectory: false));
}
