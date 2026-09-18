using Lightspeed.Core;
using Lightspeed.Editor;
using Lightspeed.Testing;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

public sealed class EditorProgramTests : IDisposable
{
    private readonly IndexSandbox _sandbox = new();

    public EditorProgramTests() =>
        _sandbox.File("notes.txt", "alpha line\nbeta line\nAlpha again\n");

    public void Dispose() => _sandbox.Dispose();

    private ShellTestUi Ui() => new(EditorProgram.Create(_sandbox.Index));

    private HostedApp SpawnWith(ShellTestUi ui, string? file = null) =>
        ui.Spawn("Editor", argument: file is null ? null : _sandbox.Path(file))!;

    [Fact]
    public void OpensItsArgumentAndNamesTheTask()
    {
        using var ui = Ui();
        var hosted = SpawnWith(ui, "notes.txt");

        Assert.Equal("notes.txt, Editor", hosted.Name);
        ui.Input(InputKind.SpeakFocus);
        ui.Expect("edit multi line alpha line");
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

        ui.Press("ctrl+shift+p");
        // Typing the exact name selects "Find" itself - the shorter
        // line outranks "Find Next" on the tied fuzzy score.
        ui.Type("find");
        ui.Press("enter");
        ui.Expect("edit blank");
    }

    [Fact]
    public void OpeningAFileThroughTheDialogReadsTheDocumentAtItsFirstLine()
    {
        // The load lands before the dialog closes, so the closing
        // restore reads the box with the document's first line as its
        // value - one line, never a chunk of the file as though the
        // user had typed it.
        using var ui = Ui();
        ui.Shell.Settings.Replace("editor",
            new EditorSettings { LastFolder = _sandbox.Root }, EditorJsonContext.Default.EditorSettings);
        SpawnWith(ui);

        Assert.True(ui.Press("ctrl+o"));
        // notes.txt is the sandbox's only entry; Enter picks it.
        ui.Press("enter");
        ui.Expect("edit multi line alpha line");
    }

    [Fact]
    public void TypingDirtiesAndSaveCleans()
    {
        using var ui = Ui();
        var hosted = SpawnWith(ui, "notes.txt");

        ui.Type("x"); // Changed delivers at dispatch; the star follows it
        Assert.Equal("*notes.txt, Editor", hosted.Name);

        Assert.True(ui.Press("ctrl+s"));
        ui.Expect("Saved notes.txt");
        Assert.Equal("notes.txt, Editor", hosted.Name);
        Assert.StartsWith("x", File.ReadAllText(_sandbox.Path("notes.txt")));
    }

    [Fact]
    public void SaveOnAnUntitledDocumentGoesThroughSaveAs()
    {
        using var ui = Ui();
        // Persist a last folder so the Save dialog starts in the
        // sandbox, never the real Documents.
        ui.Shell.Settings.Replace("editor",
            new EditorSettings { LastFolder = _sandbox.Root }, EditorJsonContext.Default.EditorSettings);
        SpawnWith(ui);
        ui.Type("h");

        Assert.True(ui.Press("ctrl+s"));
        ui.Expect($"{Path.GetFileName(_sandbox.Root)} list notes.txt 1 of 1");

        // Type a name into the name field and hit Save; the dotless
        // name earns ".txt".
        ui.Press("tab"); // pane -> name field
        ui.Type("fresh");
        ui.Press("enter");

        ui.Expect("Saved fresh.txt", "edit multi line h");
        Assert.Equal("h", File.ReadAllText(_sandbox.Path("fresh.txt")));
    }

    [Fact]
    public void ACrlfFileKeepsCrlfThroughEditsAndSave()
    {
        _sandbox.File("dos.txt", "one\r\ntwo\r\n");
        using var ui = Ui();
        SpawnWith(ui, "dos.txt");

        // The buffer is LF: the CR is not a character the cursor can land on.
        ui.Type("x");
        ui.Press("enter");
        ui.Press("ctrl+s");
        ui.Expect("Saved dos.txt");
        Assert.Equal("x\r\none\r\ntwo\r\n", File.ReadAllText(_sandbox.Path("dos.txt")));
    }

    [Fact]
    public void AnLfFileStaysLfWhenALineIsAdded()
    {
        using var ui = Ui();
        SpawnWith(ui, "notes.txt");

        ui.Type("x");
        ui.Press("enter");
        ui.Press("ctrl+s");
        ui.Expect("Saved notes.txt");
        Assert.Equal("x\nalpha line\nbeta line\nAlpha again\n",
            File.ReadAllText(_sandbox.Path("notes.txt")));
    }

    [Fact]
    public void DetectNewlineReadsTheFirstLineAndDefaultsToLf()
    {
        Assert.Equal("\n", EditorProgram.DetectNewline(""));
        Assert.Equal("\n", EditorProgram.DetectNewline("no newline"));
        Assert.Equal("\r\n", EditorProgram.DetectNewline("a\r\nb"));
        Assert.Equal("\n", EditorProgram.DetectNewline("a\nb\r\n"));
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

        ui.Press("ctrl+f");
        ui.Type("alpha");
        ui.Press("enter");
        ui.Expect("1 of 2, alpha line", "edit multi line selected alpha");

        // The jump selected the match, so typing replaces it.
        Assert.True(ui.Type('Z'));
        ui.Input(InputKind.SpeakFocus);
        ui.Expect("edit multi line Z line");
        ui.Press("ctrl+s");
        Assert.StartsWith(
            "Z line", File.ReadAllText(_sandbox.Path("notes.txt")));
    }

    [Fact]
    public void SavingTouchesRecency()
    {
        using var ui = Ui();
        SpawnWith(ui, "notes.txt");

        ui.Type("x");
        Assert.True(ui.Press("ctrl+s"));
        ui.Expect("Saved notes.txt");

        Assert.Contains(ui.Shell.Recency.RecentPaths, r =>
            string.Equals(r.Path, _sandbox.Path("notes.txt"),
                StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void FindJumpsSelectsAndSpeaksPosition()
    {
        using var ui = Ui();
        SpawnWith(ui, "notes.txt");

        Assert.True(ui.Press("ctrl+f"));
        ui.Expect("edit blank");
        ui.Type("alpha");
        ui.Press("enter");

        // Case-insensitive: two matches; the first is at the cursor (0).
        ui.Expect("1 of 2, alpha line", "edit multi line selected alpha");

        ui.Press("f3");
        ui.Expect("2 of 2, Alpha again");

        ui.Press("f3");
        ui.Expect("wrapped, 1 of 2, alpha line");

        ui.Press("shift+f3");
        ui.Expect("wrapped, 2 of 2, Alpha again");
    }

    [Fact]
    public void FindMovesTheCursorBeforeFocusReturnsToTheDocument()
    {
        // Regression: the find dialog used to close before the jump,
        // so the closing focus restore read the box at the cursor the
        // user was leaving, not at the match.
        using var ui = Ui();
        SpawnWith(ui, "notes.txt");

        ui.Press("ctrl+f");
        ui.Type("beta");
        ui.Press("enter");

        // The closing focus restore reads the selected match, not the
        // line the cursor came from.
        ui.Expect("1 of 1, beta line", "edit multi line selected beta");
    }

    [Fact]
    public void FindWithNoMatchesSpeaksAndStaysPut()
    {
        using var ui = Ui();
        SpawnWith(ui, "notes.txt");

        ui.Press("ctrl+f");
        ui.Type("zzz");
        ui.Press("enter");

        // The cursor never moved; the outcome leads and the restore
        // re-reads the box where it stands.
        ui.Expect("No matches for zzz", "edit multi line alpha line");
    }

    [Fact]
    public void GoToLineMovesTheCursorAndTheRestoreReadsTheLine()
    {
        using var ui = Ui();
        SpawnWith(ui, "notes.txt");

        Assert.True(ui.Press("ctrl+g"));
        ui.Expect("edit blank");
        ui.Type("3");
        ui.Press("enter");

        // No announcement of its own: the closing restore reads the
        // box at the line it landed on.
        ui.Expect("edit multi line Alpha again");
    }

    [Fact]
    public void GoToLinePastTheEndSpeaksTheCountAndStaysPut()
    {
        using var ui = Ui();
        SpawnWith(ui, "notes.txt");

        ui.Press("ctrl+g");
        ui.Type("9");
        ui.Press("enter");
        // Three lines plus the trailing newline's empty fourth.
        ui.Expect("Only 4 lines", "edit multi line alpha line");

        ui.Press("ctrl+g");
        ui.Type("x");
        ui.Press("enter");
        ui.Expect("Not a line number", "edit multi line alpha line");
    }

    [Fact]
    public void CloseWithUnsavedChangesBlocksAndCancelKeepsItOpen()
    {
        using var ui = Ui();
        var hosted = SpawnWith(ui, "notes.txt");
        ui.Type("x");

        Assert.True(ui.Press("ctrl+w"));
        ui.Expect("notes.txt has unsaved changes. Save button");
        ui.Tick();
        Assert.False(hosted.IsClosed);

        // Cancel (the dialog's cancel; Escape reaches it too).
        ui.Press("escape");
        ui.Tick();
        Assert.False(hosted.IsClosed);
    }

    [Fact]
    public void CloseBlockerDontSaveCloses()
    {
        using var ui = Ui();
        var hosted = SpawnWith(ui, "notes.txt");
        ui.Type("x");

        ui.Press("ctrl+w");
        ui.Press("tab"); // Save -> Don't Save
        ui.Press("enter");

        Assert.True(hosted.IsClosed);
        // The disk copy is untouched.
        Assert.StartsWith("alpha", File.ReadAllText(_sandbox.Path("notes.txt")));
    }

    [Fact]
    public void CloseBlockerSaveSavesThenCloses()
    {
        using var ui = Ui();
        var hosted = SpawnWith(ui, "notes.txt");
        ui.Type("x");

        ui.Press("ctrl+w");
        ui.Press("enter"); // Save (primary and first focus)

        Assert.True(hosted.IsClosed);
        Assert.StartsWith("x", File.ReadAllText(_sandbox.Path("notes.txt")));
    }

    [Fact]
    public void CleanEditorsCloseWithoutCeremony()
    {
        using var ui = Ui();
        var hosted = SpawnWith(ui, "notes.txt");

        ui.Press("ctrl+w");
        ui.Tick();
        Assert.True(hosted.IsClosed);
    }
}
