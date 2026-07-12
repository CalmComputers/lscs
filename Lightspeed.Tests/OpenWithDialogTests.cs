using Lightspeed.Core;
using Lightspeed.Files;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

public sealed class OpenWithDialogTests
{
    private sealed class HandlerOpener : IFileOpener
    {
        public List<string> Calls { get; } = new();

        public void OpenWithExe(string path, string exe) => Calls.Add($"exe:{exe}:{path}");

        public void OpenWithSystemDefault(string path) => Calls.Add($"default:{path}");

        public void OpenWithSystemDialog(string path) => Calls.Add($"dialog:{path}");

        public IReadOnlyList<ShellHandler> EnumerateHandlers(string extension) =>
            new[] { new ShellHandler("Notepad", @"C:\notepad.exe") };
    }

    private static ProgramDefinition Editor => new()
    {
        Name = "Editor",
        Capabilities = new Capability[] { new Capability.OpensFiles("txt") },
        Build = context => _ = new ListBox(context.App, "Editor list", Array.Empty<string>()),
    };

    private static (ShellTestUi ui, HandlerOpener opener) Setup()
    {
        var opener = new HandlerOpener();
        var ui = new ShellTestUi(opener, Editor);
        return (ui, opener);
    }

    [Fact]
    public void ListsInternalShellAndCatchAllEntries()
    {
        var (ui, _) = Setup();
        using var _ui = ui;
        var hosted = ui.Shell.Spawn("Editor");
        ui.Drain();

        OpenWithDialog.Push(hosted.App, ui.Shell, @"C:\notes.txt", isDirectory: false);
        Assert.Contains(ui.Spoken(), s => s.Contains("Open notes.txt with"));

        var labels = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            ui.Input(InputKind.SpeakFocus);
            labels.AddRange(ui.Spoken());
            ui.Input(InputKind.MoveDown);
            ui.Drain();
        }
        Assert.Contains(labels, s => s.Contains("Editor, internal"));
    }

    [Fact]
    public void PickingAShellHandlerLaunchesIt()
    {
        var (ui, opener) = Setup();
        using var _ui = ui;
        var hosted = ui.Shell.Spawn("Editor");
        ui.Drain();

        OpenWithDialog.Push(hosted.App, ui.Shell, @"C:\notes.txt", isDirectory: false);
        ui.Drain();
        ui.Input(InputKind.MoveDown); // Editor, internal -> Notepad
        ui.Input(InputKind.Activate);
        ui.Drain();

        Assert.Equal(new[] { @"exe:C:\notepad.exe:C:\notes.txt" }, opener.Calls);
    }

    [Fact]
    public void RememberWritesTheOverride()
    {
        var (ui, _) = Setup();
        using var _ui = ui;
        var hosted = ui.Shell.Spawn("Editor");
        ui.Drain();

        OpenWithDialog.Push(hosted.App, ui.Shell, @"C:\notes.txt", isDirectory: false);
        ui.Drain();
        ui.Input(InputKind.MoveDown); // Notepad
        // Tab to the checkbox, tick it with Space, come back, pick.
        ui.Input(InputKind.NavigateNext);
        ui.Host.HandleInput(InputEvent.TypeChar(' '));
        ui.Input(InputKind.NavigatePrev);
        ui.Input(InputKind.Activate);
        ui.Drain();

        var saved = ui.Shell.Router.OverrideFor("txt");
        Assert.NotNull(saved);
        Assert.Equal(OpenerKind.External, saved!.Kind);
        Assert.Equal(@"C:\notepad.exe", saved.Exe);
    }

    [Fact]
    public void FoldersListOnlyFolderOpeners()
    {
        var explorer = new ProgramDefinition
        {
            Name = "Explorer",
            Capabilities = new Capability[] { new Capability.OpensFolders() },
            Build = context => _ = new ListBox(context.App, "Files", Array.Empty<string>()),
        };
        var opener = new HandlerOpener();
        using var ui = new ShellTestUi(opener, Editor, explorer);
        var hosted = ui.Shell.Spawn("Editor");
        ui.Drain();

        OpenWithDialog.Push(hosted.App, ui.Shell, @"C:\Users", isDirectory: true);
        ui.Drain();
        ui.Input(InputKind.SpeakFocus);
        Assert.Contains(ui.Spoken(), s => s.Contains("Explorer, internal") && s.Contains("1 of 1"));
    }
}
