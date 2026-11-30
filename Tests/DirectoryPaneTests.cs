using Lightspeed.Core;
using Lightspeed.Files;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

public sealed class DirectoryPaneTests : IDisposable
{
    private readonly IndexSandbox _sandbox = new();
    private string Root => _sandbox.Root;

    public DirectoryPaneTests()
    {
        _sandbox.Folder("docs");
        _sandbox.Folder("music");
        _sandbox.File("zebra.txt", "z");
        _sandbox.File("apple.txt", "aa");
        _sandbox.File(@"docs\inner.md", "x");
    }

    public void Dispose() => _sandbox.Dispose();

    private (TestApp ui, DirectoryPane pane) Open(string? directory = null)
    {
        var ui = new TestApp();
        var pane = new DirectoryPane(ui.App, _sandbox.Index, directory ?? Root)
        {
            EnterOnFolder = FolderActivation.Descend,
        };
        pane.Clipboard = new FileClipboard();
        pane.Focus();
        return (ui, pane);
    }

    /// <summary>A folder that cannot be read is refused in place: the
    /// pane stays where it was, listing and directory both, and no
    /// directory change is reported.</summary>
    [Fact]
    public void AnUnreadableFolderLeavesThePaneWhereItWas()
    {
        using var bare = new FileIndexService(Array.Empty<string>());
        bare.Start();
        using var ui = new TestApp();
        var pane = new DirectoryPane(ui.App, bare, Root)
        {
            EnterOnFolder = FolderActivation.Descend,
        };
        pane.Focus();
        var changed = false;
        pane.DirectoryChanged += _ => changed = true;
        // Listed, then gone from the disk before it is entered: the
        // same refusal a permission error produces.
        Directory.Delete(_sandbox.Path("docs"), recursive: true);

        ui.Press("enter"); // docs
        ui.Expect("Cannot read docs");
        Assert.Equal(Root, pane.CurrentDirectory);
        Assert.Equal("docs", pane.SelectedItem?.Name);
        ui.Press("right");
        ui.Expect("Cannot read docs");
        Assert.Equal(Root, pane.CurrentDirectory);
        Assert.False(changed);
    }

    [Fact]
    public void BrowsingNeedsNoIndexedRoots()
    {
        using var bare = new FileIndexService(Array.Empty<string>());
        bare.Start();
        using var ui = new TestApp();
        var pane = new DirectoryPane(ui.App, bare, Root)
        {
            EnterOnFolder = FolderActivation.Descend,
        };
        pane.Focus();

        // The listing came from a shallow fill, not a configured root.
        Assert.Equal(new[] { "docs", "music", "apple.txt", "zebra.txt" },
            pane.Items.Select(e => e.Name));

        // Descending fills the child the same way.
        Assert.True(ui.Press("enter"));
        Assert.Contains(pane.Items, e => e.Name == "inner.md");

        // Crumbs are cached; refresh is their way back to the disk.
        _sandbox.File(@"docs\fresh.md", "x");
        Assert.DoesNotContain(pane.Items, e => e.Name == "fresh.md");
        pane.RefreshListing();
        Assert.Contains(pane.Items, e => e.Name == "fresh.md");
    }

    // -- Following the disk --

    /// <summary>Real time until the watcher has moved the index's
    /// stamp for the root past what the pane listed under, then the
    /// pane's own tick.</summary>
    private void LetThePaneNotice(TestApp ui, long before)
    {
        Poll.Until(() => _sandbox.Index.DirectoryVersion(Root) != before,
            "the watcher to stamp the root");
        ui.Wait(DirectoryPane.WatchIntervalMs);
    }

    [Fact]
    public void AFileAppearingElsewhereJoinsTheListingSilently()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;
        ui.Drain();
        var before = _sandbox.Index.DirectoryVersion(Root);
        _sandbox.File("banana.txt", "x");

        LetThePaneNotice(ui, before);

        Assert.Contains(pane.Items, e => e.Name == "banana.txt");
        Assert.Equal("docs", pane.SelectedItem?.Name);
        ui.ExpectNoSpeech();
    }

    [Fact]
    public void TheEntryUnderTheCursorVanishingReadsTheSurvivor()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;
        ui.Press("down"); // music
        ui.Press("down"); // apple.txt
        ui.Drain();
        var before = _sandbox.Index.DirectoryVersion(Root);
        File.Delete(_sandbox.Path("apple.txt"));

        LetThePaneNotice(ui, before);

        // The next entry slid into the cursor's place and is read as
        // an arrow move would read it.
        Assert.Equal("zebra.txt", pane.SelectedItem?.Name);
        ui.Expect("zebra.txt 3 of 3");
    }

    [Fact]
    public void AReloadKeepsThePrefixBeingTyped()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;
        var other = new ListBox(ui.App, "Other", new[] { "item" });
        ui.Type('z'); // zebra.txt
        var before = _sandbox.Index.DirectoryVersion(Root);
        _sandbox.File("zulu.txt", "x");
        Poll.Until(() => _sandbox.Index.DirectoryVersion(Root) != before,
            "the watcher to stamp the root");

        // A reload driven by the arrival check, with no clock moved:
        // the prefix is still live, and the second letter extends it
        // instead of starting over.
        other.Focus();
        pane.Focus();
        Assert.Contains(pane.Items, e => e.Name == "zulu.txt");
        ui.Type('u');

        Assert.Equal("zulu.txt", pane.SelectedItem?.Name);
    }

    [Fact]
    public void ThePaneStopsAskingOnceFocusHasLeft()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;
        var other = new ListBox(ui.App, "Other", new[] { "item" });
        other.Focus();
        ui.Wait(DirectoryPane.WatchIntervalMs); // the ticker notices and stops
        ui.Drain();
        var before = _sandbox.Index.DirectoryVersion(Root);
        _sandbox.File("banana.txt", "x");
        Poll.Until(() => _sandbox.Index.DirectoryVersion(Root) != before,
            "the watcher to stamp the root");
        ui.Wait(DirectoryPane.WatchIntervalMs * 2);
        Assert.DoesNotContain(pane.Items, e => e.Name == "banana.txt");

        // The arrival is the check.
        pane.Focus();
        Assert.Contains(pane.Items, e => e.Name == "banana.txt");
    }

    [Fact]
    public void AnOutsideRenameKeepsTheCursorAndMarkAndReadsTheNewName()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;
        ui.Press("down"); // music
        ui.Press("down"); // apple.txt
        ui.Press("ctrl+space"); // marked
        var entry = pane.SelectedItem!;
        ui.Drain();
        var before = _sandbox.Index.DirectoryVersion(Root);
        File.Move(_sandbox.Path("apple.txt"), _sandbox.Path("apricot.txt"));

        LetThePaneNotice(ui, before);

        // The watcher's rename kept the index's node, so the pane kept
        // its entry: same object, same mark, new name - which is the
        // one thing that changed under the cursor, so it is read.
        Assert.Same(entry, pane.SelectedItem);
        Assert.Equal("apricot.txt", pane.SelectedItem!.Name);
        Assert.True(pane.SelectedItem.Marked);
        ui.Expect("apricot.txt, marked");
    }

    [Fact]
    public void ACrumbRenameIsMatchedByCreationTime()
    {
        using var bare = new FileIndexService(Array.Empty<string>());
        bare.Start();
        using var ui = new TestApp();
        var pane = new DirectoryPane(ui.App, bare, Root);
        var other = new ListBox(ui.App, "Other", new[] { "item" });
        pane.Focus();
        ui.Press("down"); // music
        ui.Press("down"); // apple.txt
        var entry = pane.SelectedItem!;
        other.Focus();
        Directory.SetLastWriteTimeUtc(Root, DateTime.UtcNow.AddSeconds(-5));
        File.Move(_sandbox.Path("apple.txt"), _sandbox.Path("apricot.txt"));

        pane.Focus();

        Assert.Same(entry, pane.SelectedItem);
        Assert.Equal("apricot.txt", pane.SelectedItem!.Name);
    }

    [Fact]
    public void ACrumbIsRevalidatedOnArrival()
    {
        // No roots: the pane's folder is a crumb nothing watches.
        using var bare = new FileIndexService(Array.Empty<string>());
        bare.Start();
        using var ui = new TestApp();
        var pane = new DirectoryPane(ui.App, bare, Root);
        var other = new ListBox(ui.App, "Other", new[] { "item" });
        pane.Focus();
        other.Focus();
        // The folder's own modified time must move, and NTFS keeps it
        // to a resolution a fast test can beat.
        Directory.SetLastWriteTimeUtc(Root, DateTime.UtcNow.AddSeconds(-5));
        _sandbox.File("banana.txt", "x");
        Assert.DoesNotContain(pane.Items, e => e.Name == "banana.txt");

        pane.Focus();

        Assert.Contains(pane.Items, e => e.Name == "banana.txt");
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

        Assert.True(ui.Press("enter"));
        Assert.Equal(_sandbox.Path("docs"), pane.CurrentDirectory);
        ui.Expect("inner.md 1 of 1");
    }

    [Fact]
    public void AscendingNamesTheParentAndLandsOnTheFolderLeft()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;
        ui.Press("enter"); // into docs

        // One reading: the pane's new name and the folder left, its
        // position among the parent's entries.
        Assert.True(ui.Press("left"));
        Assert.Equal(Root, pane.CurrentDirectory);
        ui.Expect($"{Path.GetFileName(Root)} docs 1 of 4");
    }

    [Fact]
    public void AscendingAtTheDriveRootSaysSo()
    {
        using var fixture = new DisposableTuple(Open(@"C:\"));
        var (ui, pane) = fixture.Value;

        Assert.True(ui.Press("backspace"));
        Assert.Equal(@"C:", pane.CurrentDirectory.TrimEnd('\\'));
        ui.Expect("Top of drive");
    }

    [Fact]
    public void EnterOnAFileRaisesFileActivatedAtDrainTime()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;
        string? activated = null;
        pane.FileActivated += path => activated = path;
        pane.SelectedIndex = 2; // apple.txt

        // HARNESS: a step dispatches on return, so the "not yet" half of
        // this test has no step to express it; the input goes to the app
        // directly and the dispatch is the Drain.
        ui.App.HandleInput(InputEvent.Simple(InputKind.Activate));
        Assert.Null(activated); // not yet - drain-time
        ui.Drain();
        Assert.Equal(_sandbox.Path("apple.txt"), activated);
    }

    [Fact]
    public void EnteringAFolderResetsTypeaheadImmediately()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;

        // Type toward docs, enter it, and type again at once - the new
        // keystroke must start a fresh prefix search, not extend "do"
        // within the 400 ms typeahead window (host time is frozen here,
        // so without the reset the old buffer always lingers).
        ui.Type("do");
        ui.Press("enter"); // into docs

        ui.Type("i");
        ui.Expect("inner.md 1 of 1");
    }

    [Fact]
    public void GoToDriveJumpsToTheChosenRoot()
    {
        // One local drive, and a remote beside it: the picker lists
        // both, and picking the remote lists it through its drive.
        _sandbox.Drives.LocalDrivesForTest = () => new[] { new LocalDrive("C", "Windows") };
        var remote = new FakeDrive("nas");
        remote.Folder("albums");
        remote.File("readme.txt", "hello");
        _sandbox.Drives.Add(remote);

        using var fixture = new DisposableTuple(Open(_sandbox.Path("docs")));
        var (ui, pane) = fixture.Value;

        Assert.True(ui.Press("ctrl+d"));
        // The pane's own drive is preselected.
        ui.Expect("list C:, Windows");

        ui.Press("down"); // -> nas
        ui.Press("enter");

        Assert.Equal("nas:/", pane.CurrentDirectory);
        Assert.Equal(new[] { "albums", "readme.txt" }, pane.Items.Select(e => e.Name));
        Assert.Equal(5, pane.Items[1].Size);
    }

    [Fact]
    public void ShiftEnterRequestsOpenWith()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;
        string? requested = null;
        pane.OpenWithRequested += path => requested = path;

        ui.Press("shift+enter");
        Assert.Equal(_sandbox.Path("docs"), requested);
    }

    [Fact]
    public void MarksToggleAndFeedMarkedPaths()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;

        Assert.True(ui.Press("ctrl+space"));
        ui.Expect("Marked");
        ui.Press("down");
        ui.Press("ctrl+space");

        Assert.Equal(new[]
        {
            _sandbox.Path("docs"),
            _sandbox.Path("music"),
        }, pane.MarkedPaths());

        ui.Press("ctrl+shift+a");
        ui.Expect("Marks cleared");
        Assert.Single(pane.MarkedPaths()); // falls back to the selection
    }

    [Fact]
    public void MarkRangeFillsBetweenTheTwoMarks()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;

        pane.SelectedIndex = 0; // docs
        ui.Press("ctrl+space");
        pane.SelectedIndex = 3; // zebra.txt
        ui.Press("ctrl+space");

        Assert.True(ui.Press("ctrl+shift+space"));
        ui.Expect("Marked 4");
        Assert.All(pane.Items, e => Assert.True(e.Marked));
    }

    [Fact]
    public void MarkRangeNeedsExactlyTwoMarks()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;

        pane.SelectedIndex = 0; // a single mark is not enough
        ui.Press("ctrl+space");

        Assert.True(ui.Press("ctrl+shift+space"));
        ui.Expect("Mark range needs 2 marks");
        Assert.Equal(1, pane.Items.Count(e => e.Marked));
    }

    [Fact]
    public void CopyDescendPasteCopiesAndIndexes()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;
        pane.SelectedIndex = 3; // zebra.txt

        ui.Press("ctrl+c");
        ui.Expect("Copied zebra.txt");
        pane.SelectedIndex = 0;
        ui.Press("enter"); // into docs
        ui.Press("ctrl+v");

        // The outcome, then the cursor landing on the pasted copy.
        ui.Expect("Pasted 1", "zebra.txt 2 of 2");
        Assert.True(File.Exists(_sandbox.Path(@"docs\zebra.txt")));
        Assert.Equal(2, _sandbox.Index.Search("zebra", 10, CancellationToken.None).Count);
        // The original is still on disk (copy, not move) and the
        // clipboard survives for another paste.
        Assert.True(File.Exists(_sandbox.Path("zebra.txt")));
        Assert.False(pane.Clipboard.IsEmpty);
    }

    [Fact]
    public void CutPasteMovesAndConsumesTheClipboard()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;
        pane.SelectedIndex = 3; // zebra.txt

        ui.Press("ctrl+x");
        pane.SelectedIndex = 0;
        ui.Press("enter");
        ui.Press("ctrl+v");

        ui.Expect("Moved 1", "zebra.txt 2 of 2");
        Assert.True(File.Exists(_sandbox.Path(@"docs\zebra.txt")));
        Assert.False(File.Exists(_sandbox.Path("zebra.txt")));
        Assert.True(pane.Clipboard.IsEmpty);
    }

    [Fact]
    public void PasteSkipsExistingNames()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;
        pane.SelectedIndex = 2; // apple.txt
        ui.Press("ctrl+c");

        ui.Press("ctrl+v"); // same folder: name taken
        ui.Expect("Pasted 0, 1 already here");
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

        ui.Press("delete");
        ui.Expect("Delete apple.txt? No button");

        // Enter on the focused No cancels.
        ui.Press("enter");
        Assert.Empty(recycled);
        Assert.True(File.Exists(_sandbox.Path("apple.txt")));

        // Again, and this time pick Yes.
        ui.Press("delete");
        ui.Press("tab"); // No -> Yes
        ui.Press("enter");

        // The closing restore re-reads the pane with the selection
        // where it landed: the next surviving entry, file-manager
        // style.
        ui.Expect("apple.txt moved to the recycle bin",
            $"{Path.GetFileName(_sandbox.Root)} list zebra.txt 3 of 3");
        Assert.Equal(new[] { _sandbox.Path("apple.txt") }, recycled);
        Assert.False(File.Exists(_sandbox.Path("apple.txt")));
        Assert.DoesNotContain(pane.Items, e => e.Name == "apple.txt");
    }

    [Fact]
    public void RenameDialogRenamesOnDiskAndInTheIndex()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;
        pane.SelectedIndex = 3; // zebra.txt

        ui.Press("f2");
        // The old name is selected up to its extension; typing
        // replaces it and the extension stays.
        var box = Assert.IsType<EditBox>(ui.App.FocusedWidget);
        Assert.Equal("zebra", box.SelectedText);
        ui.Type("stripes");
        Assert.Equal("stripes.txt", box.Text);
        ui.Press("enter"); // primary: Rename

        // The closing restore re-reads the pane, its line carrying the
        // new name.
        ui.Expect("Renamed to stripes.txt",
            $"{Path.GetFileName(_sandbox.Root)} list stripes.txt 4 of 4");
        Assert.True(File.Exists(_sandbox.Path("stripes.txt")));
        Assert.False(File.Exists(_sandbox.Path("zebra.txt")));
        Assert.Single(_sandbox.Index.Search("stripes", 10, CancellationToken.None));
        Assert.Equal("stripes.txt", pane.SelectedItem?.Name);
    }

    [Fact]
    public void RenameToATakenNameSpeaksAndKeepsTheDialog()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;
        pane.SelectedIndex = 3; // zebra.txt

        ui.Press("f2");
        ui.Type("apple"); // the extension stays
        ui.Press("enter");

        ui.Expect("apple.txt already exists");
        Assert.True(File.Exists(_sandbox.Path("zebra.txt")));
    }

    [Fact]
    public void NewFolderDialogCreates()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;

        ui.Press("ctrl+shift+n");
        ui.Type("fresh");
        ui.Press("enter");

        ui.Expect("Created fresh",
            $"{Path.GetFileName(_sandbox.Root)} list fresh 2 of 5");
        Assert.True(Directory.Exists(_sandbox.Path("fresh")));
        Assert.Equal("fresh", pane.SelectedItem?.Name);
    }

    [Fact]
    public void SortBySizeOrdersFilesAndRepeatFlips()
    {
        using var fixture = new DisposableTuple(Open());
        var (ui, pane) = fixture.Value;

        ui.Press("ctrl+shift+3");
        ui.Expect("Sorted by size");
        // zebra.txt (1 byte) before apple.txt (2 bytes); folders stay first.
        Assert.Equal(new[] { "docs", "music", "zebra.txt", "apple.txt" },
            pane.Items.Select(e => e.Name));

        ui.Press("ctrl+shift+3");
        ui.Expect("Sorted by size, descending");
        Assert.Equal(new[] { "docs", "music", "apple.txt", "zebra.txt" },
            pane.Items.Select(e => e.Name));
    }

    [Fact]
    public void RevealPathJumpsAndSelects()
    {
        using var fixture = new DisposableTuple(Open());
        var (_, pane) = fixture.Value;

        Assert.True(pane.RevealPath(_sandbox.Path(@"docs\inner.md")));
        Assert.Equal(_sandbox.Path("docs"), pane.CurrentDirectory);
        Assert.Equal("inner.md", pane.SelectedItem?.Name);
    }

    /// <summary>Wraps the (ui, pane) tuple so using disposes the app.</summary>
    private sealed class DisposableTuple : IDisposable
    {
        public (TestApp ui, DirectoryPane pane) Value { get; }

        public DisposableTuple((TestApp, DirectoryPane) value) => Value = value;

        public void Dispose() => Value.ui.Dispose();
    }
}
