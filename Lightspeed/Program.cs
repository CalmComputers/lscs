// Lightspeed's entry point: services, the program registry, and one
// MultiAppHost with Home as the shell root.

using Lightspeed.Core;
using Lightspeed.Editor;
using Lightspeed.Explorer;
using Lightspeed.Files;
using Lightspeed.Home;
using Lightspeed.MediaPlayer;
using Lightspeed.Settings;
using Lightspeed.Wikipedia;
using Srui;

var store = SettingsStore.ForUser();
// The one settings service for the whole process: every consumer
// shares its document cache, so nothing is ever loaded twice.
var settings = new SettingsService(store);
var log = new IndexLog(store.DirectoryPath);

// The index covers what the user subscribed (Settings → Indexed
// folders; empty by default) plus whatever find pulls in for the
// session. Browsing needs no coverage at all.
using var index = new FileIndexService(log: log.Append);
var subscriptions = new IndexSubscriptions(index, settings);
index.Start();
subscriptions.Startup();

#if DEBUG
// From-source runs carry the local build counter in the window title,
// so "which build am I on?" is answerable from the title bar.
using var host = new MultiAppHost($"Lightspeed (build {Lightspeed.BuildInfo.Number})");
#else
using var host = new MultiAppHost("Lightspeed");
#endif

// The shared device's buffer size (Settings → Audio), applied before
// anything touches audio so the device is born at the saved size
// instead of reconfiguring mid-startup.
host.AudioPeriodFrames = settings.Get(
    SettingsProgram.AudioSettingsKey,
    AudioJsonContext.Default.AudioSettings).PeriodFrames;

var shell = new Shell(
    host,
    new[]
    {
        HomeProgram.Create(index),
        ExplorerProgram.Create(index),
        EditorProgram.Create(index),
        MediaPlayerProgram.Create(index),
        SettingsProgram.Create(subscriptions, log),
        WikipediaProgram.Create(),
    },
    settings,
    new WindowsFileOpener());
shell.HomeProgram = "Home";
shell.OpenWithChooser = (path, isDirectory) =>
{
    if (shell.Active is { } active)
        OpenWithDialog.Push(active.App, shell, path, isDirectory);
};

// Index announcements should be heard wherever the user is.
shell.Spawn("Home").AnnouncesInBackground = true;
host.Run();
shell.SaveState();
