// Lightspeed's entry point: services, the program registry, and one
// MultiAppHost with Home as the shell root.

using Lightspeed.Core;
using Lightspeed.Editor;
using Lightspeed.Explorer;
using Lightspeed.Files;
using Lightspeed.Home;
using Lightspeed.MediaPlayer;
using Srui;

using var index = new FileIndexService();
index.Start();

using var host = new MultiAppHost("Lightspeed");
var shell = new Shell(
    host,
    new[]
    {
        HomeProgram.Create(index),
        ExplorerProgram.Create(index),
        EditorProgram.Create(index),
        MediaPlayerProgram.Create(index),
    },
    SettingsStore.ForUser(),
    new WindowsFileOpener());
shell.HomeProgram = "Home";
shell.OpenWithChooser = (path, isDirectory) =>
{
    if (shell.Active is { } active)
        OpenWithDialog.Push(active.App, shell, path, isDirectory);
};

// Index readiness should be heard wherever the user is.
shell.Spawn("Home").AnnouncesInBackground = true;
host.Run();
shell.SaveState();
