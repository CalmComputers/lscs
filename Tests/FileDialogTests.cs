using Lightspeed.Core;
using Lightspeed.Files;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

public sealed class FileDialogTests : IDisposable
{
    private readonly string _root;
    private readonly FileIndexService _index;
    private readonly AppTestUi _ui = new();
    private readonly FileDialogs _dialogs;

    public FileDialogTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "lightspeed-dlg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, "sub"));
        File.WriteAllText(Path.Combine(_root, "existing.txt"), "x");
        _index = new FileIndexService(new[] { _root });
        _index.Start();
        for (var i = 0; i < 500 && !_index.IsReady; i++)
            Thread.Sleep(10);
        // Something to return focus to when dialogs close.
        _ = new ListBox(_ui.App, "Background", new[] { "item" });
        _ui.App.EnsureFocus();
        _ui.Drain();
        _dialogs = new FileDialogs(_ui.App, _index);
    }

    public void Dispose()
    {
        _ui.Dispose();
        _index.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void OpenDialogDeliversTheActivatedFile()
    {
        string? result = "unset";
        _dialogs.PushOpenFile(_root, path => result = path);
Assert.Contains(_ui.Spoken(), s => s.Contains(Path.GetFileName(_root)));

        _ui.Input(InputKind.MoveDown); // sub -> existing.txt
        _ui.Input(InputKind.Activate);
        _ui.Drain();

        Assert.Equal(Path.Combine(_root, "existing.txt"), result);
    }

    [Fact]
    public void OpenDialogEscapeDeliversNull()
    {
        string? result = "unset";
        _dialogs.PushOpenFile(_root, path => result = path);
        _ui.Drain();

        _ui.Input(InputKind.Dismiss);
        _ui.Drain();

        Assert.Null(result);
    }

    [Fact]
    public void OpenDialogBrowsesIntoFoldersWithoutResolving()
    {
        string? result = "unset";
        _dialogs.PushOpenFile(_root, path => result = path);
        _ui.Drain();

        _ui.Input(InputKind.Activate); // into sub (empty folder)
        Assert.Equal("unset", result);
        Assert.Contains(_ui.Spoken(), s => s.Contains("empty"));
    }

    [Fact]
    public void SaveDialogJoinsDirectoryAndTypedName()
    {
        string? result = "unset";
        _dialogs.PushSaveFile(_root, "draft.txt", path => result = path);
        _ui.Drain();

        // Descend into sub, then commit the suggested name from the
        // name field via the primary Save button.
        _ui.Input(InputKind.Activate); // into sub
        _ui.Input(InputKind.NavigateNext); // to the name field
        _ui.Input(InputKind.Activate); // primary: Save
        _ui.Drain();

        Assert.Equal(Path.Combine(_root, "sub", "draft.txt"), result);
    }

    [Fact]
    public void SaveDialogPrefillsFromAnActivatedFile()
    {
        string? result = "unset";
        _dialogs.PushSaveFile(_root, "", path => result = path);
        _ui.Drain();

        _ui.Input(InputKind.MoveDown); // existing.txt
        _ui.Input(InputKind.Activate); // prefill, stays open
        _ui.Drain();
        Assert.Equal("unset", result);

        // Overwriting asks first; Yes is the primary.
        _ui.Input(InputKind.NavigateNext);
        _ui.Input(InputKind.Activate); // Save -> overwrite confirm
        Assert.Contains(_ui.Spoken(), s => s.Contains("Overwrite"));
        _ui.Input(InputKind.Activate); // Yes
        _ui.Drain();

        Assert.Equal(Path.Combine(_root, "existing.txt"), result);
    }

    [Fact]
    public void SaveDialogRefusesAnEmptyName()
    {
        string? result = "unset";
        _dialogs.PushSaveFile(_root, "", path => result = path);
        _ui.Drain();

        _ui.Input(InputKind.NavigateNext); // name field
        _ui.Input(InputKind.Activate); // Save
        Assert.Contains(_ui.Spoken(), s => s.Contains("empty"));
        Assert.Equal("unset", result);
    }
}
