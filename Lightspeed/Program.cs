// Lightspeed's entry point: services, the program registry, and one
// MultiAppHost with Home as the shell root. The null opener is a
// placeholder until the Windows shell opener lands with the file tools.

using Lightspeed.Core;
using Lightspeed.Home;
using Srui;

using var host = new MultiAppHost("Lightspeed");
var shell = new Shell(
    host,
    new[] { HomeProgram.Definition },
    SettingsStore.ForUser(),
    new NullFileOpener());
shell.HomeProgram = "Home";

shell.Spawn("Home");
host.Run();
shell.SaveState();
