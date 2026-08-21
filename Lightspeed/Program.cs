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
    AudioSettings.Key,
    AudioJsonContext.Default.AudioSettings).PeriodFrames;

// What every program may ask the shell for. Compiled-in programs come
// through the same entry points loaded ones will, so there is one path
// rather than two, and step 7 replaces this list with discovery without
// touching a program.
var services = new ProgramServices
{
    Index = index,
    Subscriptions = subscriptions,
    IndexLog = log,
    Settings = settings,
};
IProgramEntry[] entries =
{
    new HomeEntry(),
    new ExplorerEntry(),
    new EditorEntry(),
    new MediaPlayerEntry(),
    new SettingsEntry(),
    new WikipediaEntry(),
};

var shell = new Shell(
    host,
    entries.SelectMany(entry => entry.Programs(services)).ToList(),
    settings,
    new WindowsFileOpener());
shell.HomeProgram = "Home";
shell.OpenWithChooser = (path, isDirectory) =>
{
    if (shell.Active is { } active)
        OpenWithDialog.Push(active.App, shell, path, isDirectory);
};

// Index announcements should be heard wherever the user is. Home is
// the one program whose failure is not survivable — there would be no
// shell root to fall back to and nowhere to say so — so it is the one
// spawn that refuses to carry on.
if (shell.Spawn("Home") is not { } home)
    throw new InvalidOperationException("Home failed to start; there is no shell without it.");
home.AnnouncesInBackground = true;

host.Run();
// The guarded quit already flushed while the apps were alive. This
// catches the paths that bypass it — a killed window, a host that
// stops for its own reasons — where a silent failure is the best
// available outcome because there is no longer anywhere to speak.
shell.SaveState();
