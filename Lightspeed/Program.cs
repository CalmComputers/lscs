// Lightspeed's entry point: one MultiAppHost, with Home as the shell
// root. Programs register here as they come into existence; until
// then this is the smallest thing that opens the window and speaks.

using Srui;

using var host = new MultiAppHost("Lightspeed");

var home = host.Add("Home");
_ = new ListBox(home.App, "Programs", Array.Empty<string>(), numbered: true);

host.Run();
