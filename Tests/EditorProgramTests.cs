using Lightspeed.Core;
using Lightspeed.Editor;
using Lightspeed.Files;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

public sealed class EditorProgramTests : IDisposable
{
    private readonly string _root;
    private readonly FileIndexService _index;

    public EditorProgramTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "lightspeed-ed-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "notes.txt"), "alpha line\nbeta line\nAlpha again\n");
        _index = new FileIndexService(new[] { _root });
        _index.Start();
        for (var i = 0; i < 500 && !_index.IsReady; i++)
            Thread.Sleep(10);
    }

    public void Dispose()
    {
        _index.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private ShellTestUi Ui() => new(EditorProgram.Create(_index));

    private HostedApp SpawnWith(ShellTestUi ui, string? file = null)
    {
        var hosted = ui.Shell.Spawn("Editor",
            argument: file is null ? null : Path.Combine(_root, file))!;
        ui.Drain();
        return hosted;
    }

    [Fact]
    public void OpensItsArgumentAndNamesTheTask()
    {
        using var ui = Ui();
        var hosted = SpawnWith(ui, "notes.txt");

        Assert.Equal("notes.txt, Editor", hosted.Name);
        ui.Input(InputKind.SpeakFocus);
        Assert.Contains(ui.Spoken(), s => s.Contains("alpha line"));
    }

    [Fact]
    public void APaletteCommandOpensItsDialogWithoutReSpeakingTheEditor()
    {
        // Regression: command Executes used to defer their dialog
        // pushes (a Rust habit the retained model does not need), so
        // the palette's closing focus restore read the editor box -
        // its current line - before the dialog opened over it.
        using var ui = Ui();
        SpawnWith(ui, "notes.txt");

        ui.Combo(KeyCombo.CtrlShift(Key.Char('p')));
        ui.Drain();
        // Typing the exact name selects "Find" itself - the shorter
        // line outranks "Find Next" on the tied fuzzy score.
        foreach (var c in "find")
            ui.Host.HandleInput(InputEvent.TypeChar(c));
        ui.Drain();
        ui.Input(InputKind.Activate);

        var spoken = ui.Spoken();
Assert.Contains(spoken, s => s.Contains("edit"));
        Assert.DoesNotContain(spoken, s => s.Contains("alpha line"));
    }

    [Fact]
    public void OpeningAFileThroughTheDialogSpeaksNoDocumentText()
    {
        // Regression: Load ended with a plain CursorPosition set, whose
        // setter speaks like a user cursor move - so the focused editor
        // read a piece of the file as though the user had typed it.
        using var ui = Ui();
        ui.Shell.Settings.Replace("editor",
            new EditorSettings { LastFolder = _root }, EditorJsonContext.Default.EditorSettings);
        SpawnWith(ui);

        Assert.True(ui.Combo(KeyCombo.WithCtrl(Key.Char('o'))));
        ui.Drain();
        // notes.txt is the sandbox's only entry; Enter picks it.
        ui.Input(InputKind.Activate);

        var spoken = ui.Spoken();
        Assert.DoesNotContain(spoken, s => s.Contains("alpha"));
        Assert.DoesNotContain(spoken, s => s == "a");

        ui.Input(InputKind.SpeakFocus);
        Assert.Contains(ui.Spoken(), s => s.Contains("alpha line"));
    }

    [Fact]
    public void TypingDirtiesAndSaveCleans()
    {
        using var ui = Ui();
        var hosted = SpawnWith(ui, "notes.txt");

        ui.Host.HandleInput(InputEvent.TypeChar('x'));
        ui.Drain(); // Changed delivers at drain; the star follows it
        Assert.Equal("*notes.txt, Editor", hosted.Name);

        Assert.True(ui.Combo(KeyCombo.WithCtrl(Key.Char('s'))));
        Assert.Contains(ui.Spoken(), s => s.Contains("Saved notes.txt"));
        Assert.Equal("notes.txt, Editor", hosted.Name);
        Assert.StartsWith("x", File.ReadAllText(Path.Combine(_root, "notes.txt")));
    }

    [Fact]
    public void SaveOnAnUntitledDocumentGoesThroughSaveAs()
    {
        using var ui = Ui();
        // Persist a last folder so the Save dialog starts in the
        // sandbox, never the real Documents.
        ui.Shell.Settings.Replace("editor",
            new EditorSettings { LastFolder = _root }, EditorJsonContext.Default.EditorSettings);
        SpawnWith(ui);
        ui.Host.HandleInput(InputEvent.TypeChar('h'));
        ui.Drain();

        Assert.True(ui.Combo(KeyCombo.WithCtrl(Key.Char('s'))));
Assert.Contains(ui.Spoken(), s => s.Contains(Path.GetFileName(_root)));

        // Type a name into the name field and hit Save; the dotless
        // name earns ".txt".
        ui.Input(InputKind.NavigateNext); // pane -> name field
        foreach (var c in "fresh")
            ui.Host.HandleInput(InputEvent.TypeChar(c));
        ui.Input(InputKind.Activate);

        Assert.Contains(ui.Spoken(), s => s.Contains("Saved fresh.txt"));
        Assert.Equal("h", File.ReadAllText(Path.Combine(_root, "fresh.txt")));
    }

    [Fact]
    public void DefaultTxtExtensionOnlyWhenNoDotAtAll()
    {
        Assert.Equal(@"C:\x\notes.txt", EditorProgram.DefaultTxtExtension(@"C:\x\notes"));
        Assert.Equal(@"C:\x\notes.md", EditorProgram.DefaultTxtExtension(@"C:\x\notes.md"));
        Assert.Equal(@"C:\x\.gitignore", EditorProgram.DefaultTxtExtension(@"C:\x\.gitignore"));
    }

    [Fact]
    public void TypingAfterAFindReplacesTheMatch()
    {
        using var ui = Ui();
        SpawnWith(ui, "notes.txt");

        ui.Combo(KeyCombo.WithCtrl(Key.Char('f')));
        foreach (var c in "alpha")
            ui.Host.HandleInput(InputEvent.TypeChar(c));
        ui.Input(InputKind.Activate);
        Assert.Contains(ui.Spoken(), s => s.Contains("1 of 2"));
        ui.Input(InputKind.SpeakFocus);
        Assert.Contains(ui.Spoken(), s => s.Contains("selected"));

        // The jump selected the match, so typing replaces it.
        Assert.True(ui.Host.HandleInput(InputEvent.TypeChar('Z')));
        ui.Input(InputKind.SpeakFocus);
        Assert.Contains(ui.Spoken(), s => s.Contains("Z line"));
        ui.Combo(KeyCombo.WithCtrl(Key.Char('s')));
        ui.Drain();
        Assert.StartsWith(
            "Z line", File.ReadAllText(Path.Combine(_root, "notes.txt")));
    }

    [Fact]
    public void SavingTouchesRecency()
    {
        using var ui = Ui();
        SpawnWith(ui, "notes.txt");

        ui.Host.HandleInput(InputEvent.TypeChar('x'));
        ui.Drain();
        Assert.True(ui.Combo(KeyCombo.WithCtrl(Key.Char('s'))));
        Assert.Contains(ui.Spoken(), s => s.Contains("Saved notes.txt"));

        Assert.Contains(ui.Shell.Recency.RecentPaths, r =>
            string.Equals(r.Path, Path.Combine(_root, "notes.txt"),
                StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void FindJumpsSelectsAndSpeaksPosition()
    {
        using var ui = Ui();
        SpawnWith(ui, "notes.txt");

        Assert.True(ui.Combo(KeyCombo.WithCtrl(Key.Char('f'))));
        Assert.Contains(ui.Spoken(), s => s.Contains("edit"));
        foreach (var c in "alpha")
            ui.Host.HandleInput(InputEvent.TypeChar(c));
        ui.Input(InputKind.Activate);

        // Case-insensitive: two matches; the first is at the cursor (0).
        Assert.Contains(ui.Spoken(), s => s.Contains("1 of 2, alpha line"));

        ui.Combo(KeyCombo.Plain(Key.F(3)));
        Assert.Contains(ui.Spoken(), s => s.Contains("2 of 2, Alpha again"));

        ui.Combo(KeyCombo.Plain(Key.F(3)));
        Assert.Contains(ui.Spoken(), s => s.Contains("wrapped, 1 of 2, alpha line"));

        ui.Combo(KeyCombo.WithShift(Key.F(3)));
        Assert.Contains(ui.Spoken(), s => s.Contains("wrapped, 2 of 2, Alpha again"));
    }

    [Fact]
    public void FindMovesTheCursorBeforeFocusReturnsToTheDocument()
    {
        // Regression: the find dialog used to close before the jump,
        // so the closing focus restore read the box at the cursor the
        // user was leaving, not at the match.
        using var ui = Ui();
        SpawnWith(ui, "notes.txt");

        ui.Combo(KeyCombo.WithCtrl(Key.Char('f')));
        ui.Drain();
        foreach (var c in "beta")
            ui.Host.HandleInput(InputEvent.TypeChar(c));
        ui.Input(InputKind.Activate);

        var spoken = ui.Spoken();
        Assert.Contains(spoken, s => s.Contains("1 of 1, beta line"));
        // The closing focus restore reads the selected match, not the
        // line the cursor came from.
        var restore = Assert.Single(spoken, s => s.Contains("edit multi line"));
        Assert.Contains("selected beta", restore);
    }

    [Fact]
    public void FindWithNoMatchesSpeaksAndStaysPut()
    {
        using var ui = Ui();
        SpawnWith(ui, "notes.txt");

        ui.Combo(KeyCombo.WithCtrl(Key.Char('f')));
        ui.Drain();
        foreach (var c in "zzz")
            ui.Host.HandleInput(InputEvent.TypeChar(c));
        ui.Input(InputKind.Activate);

        Assert.Contains(ui.Spoken(), s => s.Contains("No matches for zzz"));
    }

    [Fact]
    public void CloseWithUnsavedChangesBlocksAndCancelKeepsItOpen()
    {
        using var ui = Ui();
        var hosted = SpawnWith(ui, "notes.txt");
        ui.Host.HandleInput(InputEvent.TypeChar('x'));
        ui.Drain();

        Assert.True(ui.Combo(KeyCombo.WithCtrl(Key.Char('w'))));
        ui.Tick();
        Assert.False(hosted.IsClosed);
        Assert.Contains(ui.Spoken(), s => s.Contains("unsaved changes"));

        // Cancel (the dialog's cancel; Escape reaches it too).
        ui.Input(InputKind.Dismiss);
        ui.Tick();
        Assert.False(hosted.IsClosed);
    }

    [Fact]
    public void CloseBlockerDontSaveCloses()
    {
        using var ui = Ui();
        var hosted = SpawnWith(ui, "notes.txt");
        ui.Host.HandleInput(InputEvent.TypeChar('x'));
        ui.Drain();

        ui.Combo(KeyCombo.WithCtrl(Key.Char('w')));
        ui.Drain();
        ui.Input(InputKind.NavigateNext); // Save -> Don't Save
        ui.Input(InputKind.Activate);
        ui.Drain();

        Assert.True(hosted.IsClosed);
        // The disk copy is untouched.
        Assert.StartsWith("alpha", File.ReadAllText(Path.Combine(_root, "notes.txt")));
    }

    [Fact]
    public void CloseBlockerSaveSavesThenCloses()
    {
        using var ui = Ui();
        var hosted = SpawnWith(ui, "notes.txt");
        ui.Host.HandleInput(InputEvent.TypeChar('x'));
        ui.Drain();

        ui.Combo(KeyCombo.WithCtrl(Key.Char('w')));
        ui.Drain();
        ui.Input(InputKind.Activate); // Save (primary and first focus)
        ui.Drain();

        Assert.True(hosted.IsClosed);
        Assert.StartsWith("x", File.ReadAllText(Path.Combine(_root, "notes.txt")));
    }

    [Fact]
    public void CleanEditorsCloseWithoutCeremony()
    {
        using var ui = Ui();
        var hosted = SpawnWith(ui, "notes.txt");

        ui.Combo(KeyCombo.WithCtrl(Key.Char('w')));
        ui.Tick();
        Assert.True(hosted.IsClosed);
    }
}
