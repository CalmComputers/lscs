using Lightspeed.Core;
using Lightspeed.Explorer;
using Lightspeed.Files;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

public sealed class ExplorerProgramTests : IDisposable
{
    private readonly string _root;
    private readonly FileIndexService _index;

    public ExplorerProgramTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "lightspeed-exp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, "docs"));
        File.WriteAllText(Path.Combine(_root, "notes.txt"), "x");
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

    private static ProgramDefinition Editor(Action<object?> onSpawn) => new()
    {
        Name = "Editor",
        Capabilities = new Capability[] { new Capability.OpensFiles("txt") },
        Build = context =>
        {
            onSpawn(context.Argument);
            _ = new ListBox(context.App, "Editor list", Array.Empty<string>());
        },
    };

    [Fact]
    public void LaunchArgumentWinsAndActivatedFilesRouteThroughTheShell()
    {
        object? editorArgument = null;
        using var ui = new ShellTestUi(
            ExplorerProgram.Create(_index), Editor(arg => editorArgument = arg));
        ui.Shell.Spawn("Explorer", argument: _root);
        ui.Drain();

        // docs first, notes.txt second.
        ui.Input(InputKind.MoveDown);
        ui.Input(InputKind.Activate);
        ui.Drain();

        Assert.Equal(Path.Combine(_root, "notes.txt"), editorArgument);
        Assert.True(ui.Shell.InstancesOf("Editor").Single().IsActive);
        Assert.Equal(Path.Combine(_root, "notes.txt"), ui.Shell.Recency.RecentPaths[0].Path);
    }

    [Fact]
    public void FolderChangesPersistAndTouchRecency()
    {
        using var ui = new ShellTestUi(ExplorerProgram.Create(_index));
        ui.Shell.Spawn("Explorer", argument: _root);
        ui.Drain();

        ui.Input(InputKind.Activate); // into docs
        ui.Drain();

        Assert.Equal(Path.Combine(_root, "docs"), ui.Shell.Recency.RecentPaths[0].Path);
        var saved = ui.Shell.Settings.Get(
            "explorer", ExplorerJsonContext.Default.ExplorerSettings);
        Assert.Equal(Path.Combine(_root, "docs"), saved.LastFolder);
    }

    [Fact]
    public void NextLaunchStartsInThePersistedFolder()
    {
        using var ui = new ShellTestUi(ExplorerProgram.Create(_index));
        ui.Shell.Settings.Replace("explorer",
            new ExplorerSettings { LastFolder = Path.Combine(_root, "docs") },
            ExplorerJsonContext.Default.ExplorerSettings);

        ui.Shell.Spawn("Explorer");
        // The pane is named for the folder it shows.
        Assert.Contains(ui.Spoken(), s => s.Contains("docs"));

        ui.Input(InputKind.MoveLeft); // ascend: proves we started in docs
        Assert.Contains(ui.Spoken(), s => s.Contains(Path.GetFileName(_root)));
    }

    [Fact]
    public void ShiftEnterOpensTheChooser()
    {
        using var ui = new ShellTestUi(ExplorerProgram.Create(_index));
        ui.Shell.Spawn("Explorer", argument: _root);
        ui.Drain();

        ui.Input(InputKind.SecondaryActivate); // on docs (a folder)
        // No folder-opening programs besides Explorer itself.
        Assert.Contains(ui.Spoken(), s => s.Contains("Explorer, internal"));
    }
}
