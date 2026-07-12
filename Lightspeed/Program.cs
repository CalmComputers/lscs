// Lightspeed's entry point: services, the program registry, and one
// MultiAppHost with Home as the shell root. The null opener is a
// placeholder until the Windows shell opener lands with the file tools.

using Lightspeed.Core;
using Lightspeed.Files;
using Lightspeed.Home;
using Srui;

using var index = new FileIndexService();
index.Start();

using var host = new MultiAppHost("Lightspeed");
var shell = new Shell(
    host,
    new[] { HomeProgram.Create(index) },
    SettingsStore.ForUser(),
    new NullFileOpener());
shell.HomeProgram = "Home";

// Index readiness should be heard wherever the user is.
shell.Spawn("Home").AnnouncesInBackground = true;
host.Run();
shell.SaveState();
