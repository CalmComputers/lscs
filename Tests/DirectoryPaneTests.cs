using Lightspeed.Core;
using Lightspeed.Files;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

public sealed class DirectoryPaneTests : IDisposable
{
    private readonly string _root;
    private readonly FileIndexService _index;

    public DirectoryPaneTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "lightspeed-pane-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, "docs"));
        Directory.CreateDirectory(Path.Combine(_root, "music"));
        File.WriteAllText(Path.Combine(_root, "zebra.txt"), "z");
        File.WriteAllText(Path.Combine(_root, "apple.txt"), "aa");
        File.WriteAllText(Path.Combine(_root, "docs", "inner.md"), "x");
        _index = new FileIndexService(new[] { _root });
        _index.Start();
        for (var i = 0; i < 500 && !_index.IsReady; i++)
            Thread.Sleep(10);
    }

    public void Dispose()
    {
        _index.Dispose();
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private (AppTestUi ui, DirectoryPane pane) Open(string? directory = null)
    {
        var ui = new AppTestUi();
        var pane = new DirectoryPane(ui.App, _index, directory ?? _root);
        pane.Clipboard = new FileClipboard();
        pane.Focus();
        ui.Drain();
        return (ui, pane);
    }

    [Fact]
    public void BrowsingNeedsNoIndexedRoots()
    {
        using var bare = new FileIndexService(Array.Empty<string>());
        bare.Start();
        using var ui = new AppTestUi();
        var pane = new DirectoryPane(ui.App, bare, _root);
        pane.Focus();
        ui.Drain();

        // The listing came from a shallow fill, not a configured root.
        Assert.Equal(new[] { "docs", "music", "apple.txt", "zebra.txt" },
            pane.Items.Select(e => e.Name));

        // Descending fills the child the same way.
        Assert.True(ui.Input(InputKind.Activate));
        Assert.Contains(pane.Items, e => e.Name == "inner.md");

        // Crumbs are cached; refresh is their way back to the disk.
        File.WriteAllText(Path.Combine(_root, "docs", "fresh.md"), "x");
        Assert.DoesNotContain(pane.Items, e => e.Name == "fresh.md");
        pane.RefreshListing();
        Assert.Contains(pane.Items, e => e.Name == "fresh.md");
    }

    [Fact]
    public void ListsFoldersFirstThenFilesByName()
    {
        using var fixture = new DisposableTuple(Open());
        var (_, pane) = fixture.Value;
        Assert.Equal(new[] { "docs", "music", "apple.txt", "zebra.txt" },
            pane.Items.Select(e => e.Name));
    }

    [Fact]
    public void EnterOnAFolderDescendsAndSpeaksItsContents()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;

        Assert.True(ui.Input(InputKind.Activate));
        Assert.Equal(Path.Combine(_root, "docs"), pane.CurrentDirectory);
        Assert.Contains(ui.Spoken(), s => s.Contains("inner.md") && s.Contains("1 of 1"));
    }

    [Fact]
    public void AscendingNamesTheParentAndLandsOnTheFolderLeft()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;
        ui.Input(InputKind.Activate); // into docs
        ui.Drain();

        Assert.True(ui.Input(InputKind.MoveLeft));
        Assert.Equal(_root, pane.CurrentDirectory);
        var spoken = ui.Spoken();
        Assert.Contains(spoken, s => s.Contains(Path.GetFileName(_root)));
        Assert.Contains(spoken, s => s.Contains("docs") && s.Contains("1 of 4"));
    }

    [Fact]
    public void AscendingAtTheDriveRootSaysSo()
    {
        using var fixture = new DisposableTuple(Open(@"C:\"));
        var (ui, pane) = fixture.Value;

        Assert.True(ui.Input(InputKind.DeleteBackward));
        Assert.Equal(@"C:", pane.CurrentDirectory.TrimEnd('\\'));
        Assert.Contains(ui.Spoken(), s => s.Contains("Top of drive"));
    }

    [Fact]
    public void EnterOnAFileRaisesFileActivatedAtDrainTime()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;
        string? activated = null;
        pane.FileActivated += path => activated = path;
        pane.SelectedIndex = 2; // apple.txt
        ui.Drain();

        ui.Input(InputKind.Activate);
        Assert.Null(activated); // not yet — drain-time
        ui.Drain();
        Assert.Equal(Path.Combine(_root, "apple.txt"), activated);
    }

    [Fact]
    public void EnteringAFolderResetsTypeaheadImmediately()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;

        // Type toward docs, enter it, and type again at once — the new
        // keystroke must start a fresh prefix search, not extend "do"
        // within the 400 ms typeahead window (host time is frozen here,
        // so without the reset the old buffer always lingers).
        ui.Type('d');
        ui.Type('o');
        ui.Drain();
        ui.Input(InputKind.Activate); // into docs
        ui.Drain();

        ui.Type('i');
        Assert.Contains(ui.Spoken(), s => s.Contains("inner.md"));
    }

    [Fact]
    public void GoToDriveJumpsToTheChosenRoot()
    {
        FileDialogs.DrivesForTest = () => new[]
        {
            new FileDialogs.DriveEntry(@"C:\", "C:, Windows"),
            new FileDialogs.DriveEntry(_root, "T:, Sandbox"),
        };
        try
        {
            using var fixture = new DisposableTuple(Open(Path.Combine(_root, "docs")));
            var (ui, pane) = fixture.Value;

            Assert.True(ui.Combo(KeyCombo.WithCtrl(Key.Char('d'))));
            var spoken = ui.Spoken();
            Assert.Contains(spoken, s => s.Contains("Go to drive"));
            // The pane's own drive is preselected.
            Assert.Contains(spoken, s => s.Contains("C:, Windows"));

            ui.Input(InputKind.MoveDown); // -> the sandbox "drive"
            ui.Drain();
            ui.Input(InputKind.Activate);
            ui.Drain();

            Assert.Equal(_root, pane.CurrentDirectory);
            Assert.Equal(new[] { "docs", "music", "apple.txt", "zebra.txt" },
                pane.Items.Select(e => e.Name));
        }
        finally
        {
            FileDialogs.DrivesForTest = null;
        }
    }

    [Fact]
    public void ShiftEnterRequestsOpenWith()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;
        string? requested = null;
        pane.OpenWithRequested += path => requested = path;

        ui.Input(InputKind.SecondaryActivate);
        ui.Drain();
        Assert.Equal(Path.Combine(_root, "docs"), requested);
    }

    [Fact]
    public void MarksToggleAndFeedMarkedPaths()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;

        Assert.True(ui.Combo(KeyCombo.WithCtrl(Key.Space)));
        Assert.Contains("Marked", ui.Spoken());
        ui.Input(InputKind.MoveDown);
        ui.Combo(KeyCombo.WithCtrl(Key.Space));
        ui.Drain();

        Assert.Equal(new[]
        {
            Path.Combine(_root, "docs"),
            Path.Combine(_root, "music"),
        }, pane.MarkedPaths());

        ui.Combo(KeyCombo.CtrlShift(Key.Char('a')));
        Assert.Contains("Marks cleared", ui.Spoken());
        Assert.Single(pane.MarkedPaths()); // falls back to the selection
    }

    [Fact]
    public void MarkRangeFillsBetweenTheTwoMarks()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;

        pane.SelectedIndex = 0; // docs
        ui.Combo(KeyCombo.WithCtrl(Key.Space));
        pane.SelectedIndex = 3; // zebra.txt
        ui.Combo(KeyCombo.WithCtrl(Key.Space));
        ui.Drain();

        Assert.True(ui.Combo(KeyCombo.CtrlShift(Key.Space)));
        Assert.Contains("Marked 4", ui.Spoken());
        Assert.All(pane.Items, e => Assert.True(e.Marked));
    }

    [Fact]
    public void MarkRangeNeedsExactlyTwoMarks()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;

        pane.SelectedIndex = 0; // a single mark is not enough
        ui.Combo(KeyCombo.WithCtrl(Key.Space));
        ui.Drain();

        Assert.True(ui.Combo(KeyCombo.CtrlShift(Key.Space)));
        Assert.Contains("Mark range needs 2 marks", ui.Spoken());
        Assert.Equal(1, pane.Items.Count(e => e.Marked));
    }

    [Fact]
    public void CopyDescendPasteCopiesAndIndexes()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;
        pane.SelectedIndex = 3; // zebra.txt
        ui.Drain();

        ui.Combo(KeyCombo.WithCtrl(Key.Char('c')));
        Assert.Contains(ui.Spoken(), s => s.Contains("Copied zebra.txt"));
        pane.SelectedIndex = 0;
        ui.Input(InputKind.Activate); // into docs
        ui.Drain();
        ui.Combo(KeyCombo.WithCtrl(Key.Char('v')));

        Assert.Contains(ui.Spoken(), s => s.Contains("Pasted 1"));
        Assert.True(File.Exists(Path.Combine(_root, "docs", "zebra.txt")));
        Assert.Equal(2, _index.Search("zebra", 10, CancellationToken.None).Count);
        // The original is still on disk (copy, not move) and the
        // clipboard survives for another paste.
        Assert.True(File.Exists(Path.Combine(_root, "zebra.txt")));
        Assert.False(pane.Clipboard.IsEmpty);
    }

    [Fact]
    public void CutPasteMovesAndConsumesTheClipboard()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;
        pane.SelectedIndex = 3; // zebra.txt
        ui.Drain();

        ui.Combo(KeyCombo.WithCtrl(Key.Char('x')));
        pane.SelectedIndex = 0;
        ui.Input(InputKind.Activate);
        ui.Drain();
        ui.Combo(KeyCombo.WithCtrl(Key.Char('v')));

        Assert.Contains(ui.Spoken(), s => s.Contains("Moved 1"));
        Assert.True(File.Exists(Path.Combine(_root, "docs", "zebra.txt")));
        Assert.False(File.Exists(Path.Combine(_root, "zebra.txt")));
        Assert.True(pane.Clipboard.IsEmpty);
    }

    [Fact]
    public void PasteSkipsExistingNames()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;
        pane.SelectedIndex = 2; // apple.txt
        ui.Drain();
        ui.Combo(KeyCombo.WithCtrl(Key.Char('c')));
        ui.Drain();

        ui.Combo(KeyCombo.WithCtrl(Key.Char('v'))); // same folder: name taken
        Assert.Contains(ui.Spoken(), s => s.Contains("already here"));
    }

    [Fact]
    public void DeleteConfirmDefaultsToNoAndYesRecycles()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;
        var recycled = new List<string>();
        pane.RecycleDelete = paths =>
        {
            recycled.AddRange(paths);
            foreach (var path in paths)
                File.Delete(path);
            return true;
        };
        pane.SelectedIndex = 2; // apple.txt
        ui.Drain();

        ui.Combo(KeyCombo.Plain(Key.Delete));
        Assert.Contains(ui.Spoken(), s => s.Contains("Delete apple.txt?") && s.Contains("No"));

        // Enter on the focused No cancels.
        ui.Input(InputKind.Activate);
        ui.Drain();
        Assert.Empty(recycled);
        Assert.True(File.Exists(Path.Combine(_root, "apple.txt")));

        // Again, and this time pick Yes.
        ui.Combo(KeyCombo.Plain(Key.Delete));
        ui.Drain();
        ui.Input(InputKind.NavigateNext); // No -> Yes
        ui.Input(InputKind.Activate);

        Assert.Contains(ui.Spoken(), s => s.Contains("recycle bin"));
        Assert.Equal(new[] { Path.Combine(_root, "apple.txt") }, recycled);
        Assert.False(File.Exists(Path.Combine(_root, "apple.txt")));
        Assert.DoesNotContain(pane.Items, e => e.Name == "apple.txt");
    }

    [Fact]
    public void RenameDialogRenamesOnDiskAndInTheIndex()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;
        pane.SelectedIndex = 3; // zebra.txt
        ui.Drain();

        ui.Combo(KeyCombo.Plain(Key.F(2)));
        ui.Drain();
        // The old name is selected; typing replaces it.
        foreach (var c in "stripes.txt")
            ui.Type(c);
        ui.Input(InputKind.Activate); // primary: Rename

        Assert.Contains(ui.Spoken(), s => s.Contains("Renamed to stripes.txt"));
        Assert.True(File.Exists(Path.Combine(_root, "stripes.txt")));
        Assert.False(File.Exists(Path.Combine(_root, "zebra.txt")));
        Assert.Single(_index.Search("stripes", 10, CancellationToken.None));
        Assert.Equal("stripes.txt", pane.SelectedItem?.Name);
    }

    [Fact]
    public void RenameToATakenNameSpeaksAndKeepsTheDialog()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;
        pane.SelectedIndex = 3; // zebra.txt
        ui.Drain();

        ui.Combo(KeyCombo.Plain(Key.F(2)));
        ui.Drain();
        foreach (var c in "apple.txt")
            ui.Type(c);
        ui.Input(InputKind.Activate);

        Assert.Contains(ui.Spoken(), s => s.Contains("already exists"));
        Assert.True(File.Exists(Path.Combine(_root, "zebra.txt")));
    }

    [Fact]
    public void NewFolderDialogCreates()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;

        ui.Combo(KeyCombo.CtrlShift(Key.Char('n')));
        ui.Drain();
        foreach (var c in "fresh")
            ui.Type(c);
        ui.Input(InputKind.Activate);

        Assert.Contains(ui.Spoken(), s => s.Contains("Created fresh"));
        Assert.True(Directory.Exists(Path.Combine(_root, "fresh")));
        Assert.Equal("fresh", pane.SelectedItem?.Name);
    }

    [Fact]
    public void SortBySizeOrdersFilesAndRepeatFlips()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;

        ui.Combo(KeyCombo.CtrlShift(Key.Char('3')));
        Assert.Contains(ui.Spoken(), s => s.Contains("Sorted by size"));
        // zebra.txt (1 byte) before apple.txt (2 bytes); folders stay first.
        Assert.Equal(new[] { "docs", "music", "zebra.txt", "apple.txt" },
            pane.Items.Select(e => e.Name));

        ui.Combo(KeyCombo.CtrlShift(Key.Char('3')));
        Assert.Contains(ui.Spoken(), s => s.Contains("descending"));
        Assert.Equal(new[] { "docs", "music", "apple.txt", "zebra.txt" },
            pane.Items.Select(e => e.Name));
    }

    [Fact]
    public void RevealPathJumpsAndSelects()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;
        ui.Drain();

        Assert.True(pane.RevealPath(Path.Combine(_root, "docs", "inner.md")));
        Assert.Equal(Path.Combine(_root, "docs"), pane.CurrentDirectory);
        Assert.Equal("inner.md", pane.SelectedItem?.Name);
    }

    /// <summary>Wraps the (ui, pane) tuple so using disposes the app.</summary>
    private sealed class DisposableTuple : IDisposable
    {
        public (AppTestUi ui, DirectoryPane pane) Value { get; }

        public DisposableTuple((AppTestUi, DirectoryPane) value) => Value = value;

        public void Dispose() => Value.ui.Dispose();
    }
}
