using Lightspeed.Core;
using Lightspeed.Files;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

public sealed class FileDialogTests : IDisposable
{
    private readonly IndexSandbox _sandbox = new();
    private readonly TestApp _ui = new();
    private readonly FileDialogs _dialogs;
    private string Root => _sandbox.Root;

    public FileDialogTests()
    {
        _sandbox.Folder("sub");
        _sandbox.File("existing.txt", "x");
        // Something to return focus to when dialogs close.
        _ = new ListBox(_ui.App, "Background", new[] { "item" });
        _ui.App.EnsureFocus();
        _dialogs = new FileDialogs(_ui.App, _sandbox.Index);
    }

    public void Dispose()
    {
        _ui.Dispose();
        _sandbox.Dispose();
    }

    [Fact]
    public void OpenDialogDeliversTheActivatedFile()
    {
        string? result = "unset";
        _ui.Drain();
        _dialogs.PushOpenFile(Root, path => result = path);
        _ui.Expect(Path.GetFileName(Root) + " list sub 1 of 2");

        _ui.Press("down"); // sub -> existing.txt
        _ui.Press("enter");

        Assert.Equal(_sandbox.Path("existing.txt"), result);
    }

    private ListBox DrivePickerWithARemote(Action push)
    {
        _sandbox.Drives.LocalDrivesForTest = () => new[] { new LocalDrive("C", "Windows") };
        _sandbox.Drives.Add(new FakeDrive("nas"));
        push();
        Assert.True(_ui.Press("ctrl+d"));
        return Assert.IsType<ListBox>(_ui.App.FocusedWidget);
    }

    [Fact]
    public void ADialogStaysOnLocalDrivesUnlessItsCallerTakesDrivePaths()
    {
        // The answer goes to ordinary file APIs, where nas:/ names
        // nothing: the picker offers no way onto it.
        var drives = DrivePickerWithARemote(() => _dialogs.PushPickFolder(Root, _ => { }));

        Assert.Equal(1, drives.Items.Count);
    }

    [Fact]
    public void ADialogWhoseCallerTakesDrivePathsListsRemotes()
    {
        var drives = DrivePickerWithARemote(
            () => _dialogs.PushOpenFile(Root, _ => { }, allowRemote: true));

        Assert.Equal(2, drives.Items.Count);
    }

    [Fact]
    public void ARemoteStartFolderInALocalDialogFallsBack()
    {
        _sandbox.Drives.Add(new FakeDrive("nas"));
        string? result = "unset";
        _dialogs.PushPickFolder("nas:/", path => result = path);

        _ui.Press("alt+o"); // choose the folder the pane opened in

        Assert.True(Drives.IsLocal(result!));
    }

    [Fact]
    public void OpenDialogEscapeDeliversNull()
    {
        string? result = "unset";
        _dialogs.PushOpenFile(Root, path => result = path);

        _ui.Press("escape");

        Assert.Null(result);
    }

    [Fact]
    public void OpenDialogBrowsesIntoFoldersWithoutResolving()
    {
        string? result = "unset";
        _dialogs.PushOpenFile(Root, path => result = path);

        _ui.Press("enter"); // into sub (empty folder)
        Assert.Equal("unset", result);
        _ui.Expect("empty");
    }

    [Fact]
    public void SaveDialogJoinsDirectoryAndTypedName()
    {
        string? result = "unset";
        _dialogs.PushSaveFile(Root, "draft.txt", path => result = path);

        // Descend into sub, then commit the suggested name from the
        // name field via the primary Save button.
        _ui.Press("enter"); // into sub
        _ui.Press("tab"); // to the name field
        _ui.Press("enter"); // primary: Save

        Assert.Equal(_sandbox.Path(@"sub\draft.txt"), result);
    }

    [Fact]
    public void SaveDialogPrefillsFromAnActivatedFile()
    {
        string? result = "unset";
        _dialogs.PushSaveFile(Root, "", path => result = path);

        _ui.Press("down"); // existing.txt
        _ui.Press("enter"); // prefill, stays open
        Assert.Equal("unset", result);

        // Overwriting asks first; Yes is the primary.
        _ui.Press("tab");
        _ui.Press("enter"); // Save -> overwrite confirm
        _ui.Expect("existing.txt already exists. Overwrite? Yes button alt y");
        _ui.Press("enter"); // Yes

        Assert.Equal(_sandbox.Path("existing.txt"), result);
    }

    [Fact]
    public void SaveDialogRefusesAnEmptyName()
    {
        string? result = "unset";
        _dialogs.PushSaveFile(Root, "", path => result = path);

        _ui.Press("tab"); // name field
        _ui.Press("enter"); // Save
        _ui.Expect("The file name is empty");
        Assert.Equal("unset", result);
    }

    [Fact]
    public void PickFolderEnterOnAFolderDeliversIt()
    {
        string? result = "unset";
        _ui.Drain();
        _dialogs.PushPickFolder(Root, path => result = path);
        _ui.Expect(Path.GetFileName(Root) + " list sub 1 of 2");

        _ui.Press("enter"); // sub is the answer, not a place to go

        Assert.Equal(_sandbox.Path("sub"), result);
    }

    [Fact]
    public void PickFolderRightEntersAndChooseThisFolderDeliversWhereThePaneIs()
    {
        string? result = "unset";
        _dialogs.PushPickFolder(Root, path => result = path);

        _ui.Press("right"); // into sub
        _ui.Expect("empty");
        Assert.Equal("unset", result);
        _ui.Press("tab");
        // The first button is named for where the pane is now.
        _ui.Expect("Choose sub button alt o");
        // Nothing is under the cursor in an empty folder, so there is
        // no second button: Tab wraps back to the pane.
        _ui.Press("tab");
        _ui.Expect("sub list empty");
        _ui.Press("tab");
        _ui.Press("enter");

        Assert.Equal(_sandbox.Path("sub"), result);
    }

    [Fact]
    public void PickFolderSecondButtonIsNamedForTheSelectedFolderAndDeliversIt()
    {
        string? result = "unset";
        _dialogs.PushPickFolder(Root, path => result = path);

        _ui.Press("tab");
        _ui.Expect("Choose " + Path.GetFileName(Root) + " button alt o");
        _ui.Press("tab");
        _ui.Expect("Choose sub button alt i");
        _ui.Press("enter");

        Assert.Equal(_sandbox.Path("sub"), result);
    }

    [Fact]
    public void PickFolderSecondButtonGoesAwayOnAFile()
    {
        string? result = "unset";
        _dialogs.PushPickFolder(Root, path => result = path);

        _ui.Press("down"); // existing.txt
        _ui.Expect("existing.txt 2 of 2");
        _ui.Press("tab");
        _ui.Expect("Choose " + Path.GetFileName(Root) + " button alt o");
        _ui.Press("tab");
        _ui.Expect(Path.GetFileName(Root) + " list existing.txt 2 of 2");
        // Enter on a file is not an answer here.
        _ui.Press("enter");
        Assert.Equal("unset", result);
        _ui.Press("up");
        _ui.Press("tab");
        _ui.Press("tab");
        _ui.Expect("Choose sub button alt i");
        _ui.Press("escape");

        Assert.Null(result);
    }

    [Fact]
    public void PickFolderAltOChoosesOuterAndAltIChoosesInnerFromThePane()
    {
        string? result = "unset";
        _dialogs.PushPickFolder(Root, path => result = path);

        // The inner button is hidden on a file, so its shortcut is inert.
        _ui.Press("down"); // existing.txt
        _ui.Press("alt+i");
        Assert.Equal("unset", result);
        _ui.Press("up"); // sub
        Assert.True(_ui.Press("alt+i"));
        Assert.Equal(_sandbox.Path("sub"), result);

        result = "unset";
        _dialogs.PushPickFolder(Root, path => result = path);
        _ui.Press("right"); // into sub
        Assert.True(_ui.Press("alt+o"));
        Assert.Equal(_sandbox.Path("sub"), result);
    }
}
