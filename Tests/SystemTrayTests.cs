using Lightspeed.Core;
using Lightspeed.Home;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The window in the system tray: closing it quits unless the
/// user set it to hide, hiding closes nothing and is said once the
/// focus has gone, the icon and the system-wide keys bring it back,
/// and Quit Lightspeed quits either way.</summary>
public sealed class SystemTrayTests
{
    /// <summary>A program whose instances refuse to close while
    /// <paramref name="refuses"/> says so.</summary>
    private static ProgramDefinition Guarded(string name, Func<bool> refuses) => new()
    {
        Name = name,
        Build = context =>
        {
            _ = new ListBox(context.App, name + " list", Array.Empty<string>());
            context.CloseGuard = () => !refuses();
        },
    };

    [Fact]
    public void ClosingTheWindowQuitsByDefaultAndThereIsNoIcon()
    {
        using var ui = new ShellTestUi(TestPrograms.Program("Prog"));
        var prog = ui.Spawn("Prog")!;
        ui.Tick();
        Assert.False(ui.Tray.HasIcon);

        Assert.True(ui.Host.RequestQuit());
        Assert.True(prog.IsClosed);
        Assert.False(ui.Tray.IsWindowHidden);
    }

    [Fact]
    public void TheIconIsThereWhileClosingHidesAndGoesWhenItDoesNot()
    {
        using var ui = new ShellTestUi(TestPrograms.Program("Prog"));
        ui.Spawn("Prog");

        ui.Shell.Window.CloseHides = true;
        ui.Tick();
        Assert.True(ui.Tray.HasIcon);
        Assert.Equal("Lightspeed", ui.Tray.Tooltip);
        Assert.Equal(
            new[] { "Open Lightspeed", "Quit Lightspeed" },
            ui.Tray.Menu.Select(item => item.Label));

        ui.Shell.Window.CloseHides = false;
        ui.Tick();
        Assert.False(ui.Tray.HasIcon);
    }

    [Fact]
    public void ClosingHidesWithoutClosingAnythingAndSaysWhereItWent()
    {
        using var ui = new ShellTestUi(TestPrograms.Program("Prog"));
        var prog = ui.Spawn("Prog")!;
        ui.Shell.Window.CloseHides = true;
        ui.Tick();

        Assert.False(ui.Host.RequestQuit());
        Assert.True(ui.Tray.IsWindowHidden);
        Assert.False(prog.IsClosed);

        // Not at once: the screen reader is reading where the focus
        // landed, and would cut it off.
        ui.Wait(100);
        ui.ExpectNoSpeech();
        ui.Wait(400);
        ui.Expect("Lightspeed is in the system tray");
    }

    [Fact]
    public void HidingAsksNoCloseGuard()
    {
        var asked = 0;
        using var ui = new ShellTestUi(Guarded("Doc", () =>
        {
            asked++;
            return true;
        }));
        ui.Spawn("Doc");
        ui.Shell.Window.CloseHides = true;
        ui.Tick();

        Assert.False(ui.Host.RequestQuit());
        Assert.True(ui.Tray.IsWindowHidden);
        Assert.Equal(0, asked);
    }

    [Fact]
    public void ActivatingTheIconBringsTheWindowBackWhereTheUserWas()
    {
        using var ui = new ShellTestUi(TestPrograms.Program("Prog"), TestPrograms.Program("Other"));
        ui.Spawn("Other");
        var prog = ui.Spawn("Prog")!;
        ui.Shell.Window.CloseHides = true;
        ui.Tick();
        ui.Host.RequestQuit();

        ui.Host.TrayActivated!();
        Assert.False(ui.Tray.IsWindowHidden);
        Assert.True(prog.IsActive);
        Assert.Equal(1, ui.Shell.WindowRaised);

        // Back before the notice was due: there is nothing to say.
        ui.Wait(1000);
        ui.ExpectNoSpeech();
    }

    [Fact]
    public void ASystemWideJumpShowsAHiddenWindow()
    {
        using var ui = new ShellTestUi(TestPrograms.Program("Player"), TestPrograms.Program("Prog"));
        var player = ui.Spawn("Player")!;
        ui.Spawn("Prog");
        var jump = KeyCombo.WinAlt(Key.Char('j'));
        ui.Shell.Bindings.SetOverride(
            new CommandIdentity(CommandScope.Global, "Player", Shell.GoHereName),
            new[] { jump }, new[] { jump });
        ui.Shell.Window.CloseHides = true;
        ui.Tick();
        ui.Host.RequestQuit();
        Assert.True(ui.Tray.IsWindowHidden);
        // The registration outlives the window.
        Assert.True(ui.Hotkeys.Holds(jump));

        ui.Hotkey("win+alt+j");
        Assert.False(ui.Tray.IsWindowHidden);
        Assert.True(player.IsActive);
    }

    [Fact]
    public void TheMenusQuitQuitsAndItsOpenShows()
    {
        using var ui = new ShellTestUi(TestPrograms.Program("Prog"));
        var prog = ui.Spawn("Prog")!;
        ui.Shell.Window.CloseHides = true;
        ui.Tick();
        ui.Host.RequestQuit();
        var open = ui.Tray.Menu.Single(item => item.Label == "Open Lightspeed").Id;
        var quit = ui.Tray.Menu.Single(item => item.Label == "Quit Lightspeed").Id;

        ui.Host.TrayCommand!(open);
        Assert.False(ui.Tray.IsWindowHidden);
        Assert.False(prog.IsClosed);

        ui.Host.RequestQuit();
        ui.Host.TrayCommand!(quit);
        ui.Tick();
        Assert.True(prog.IsClosed);
    }

    [Fact]
    public void QuitLightspeedQuitsEvenWhenClosingHides()
    {
        using var ui = new ShellTestUi(HomeProgram.Create(), TestPrograms.Program("Prog"));
        ui.Spawn("Home");
        var prog = ui.Spawn("Prog")!;
        ui.Shell.Window.CloseHides = true;
        ui.Tick();

        // Home's command, from another task: it is global. The quit
        // itself is the end of the iteration's, not the key's.
        Assert.True(ui.Press("alt+shift+f4"));
        ui.Tick();
        Assert.True(prog.IsClosed);
        Assert.False(ui.Tray.IsWindowHidden);
    }

    [Fact]
    public void AQuitFromTheTrayThatAGuardRefusesBringsTheWindowBack()
    {
        var unsaved = true;
        using var ui = new ShellTestUi(Guarded("Doc", () => unsaved));
        var doc = ui.Spawn("Doc")!;
        ui.Shell.Window.CloseHides = true;
        ui.Tick();
        ui.Host.RequestQuit();
        Assert.True(ui.Tray.IsWindowHidden);

        ui.Shell.Quit();
        ui.Tick();
        // The guard's question needs the window.
        Assert.False(doc.IsClosed);
        Assert.False(ui.Tray.IsWindowHidden);

        unsaved = false;
        ui.Shell.Quit();
        ui.Tick();
        Assert.True(doc.IsClosed);
    }

    [Fact]
    public void ATrayThatRefusesTheIconKeepsTheWindowOpenAndSaysWhy()
    {
        using var ui = new ShellTestUi(TestPrograms.Program("Prog"));
        var prog = ui.Spawn("Prog")!;
        ui.Tray.Refuses = "the system tray did not take the icon";
        ui.Shell.Window.CloseHides = true;
        ui.Tick();
        ui.Expect("Lightspeed cannot hide: the system tray did not take the icon");
        // Once, not on every tick.
        ui.Tick();
        ui.ExpectNoSpeech();

        // A hidden window with no icon is one the user cannot find.
        Assert.False(ui.Host.RequestQuit());
        Assert.False(ui.Tray.IsWindowHidden);
        Assert.False(prog.IsClosed);
        ui.Expect("Lightspeed stays open: the system tray did not take the icon");
    }

    [Fact]
    public void TheSessionEndingClosesEveryInstanceWithoutAsking()
    {
        var asked = 0;
        using var ui = new ShellTestUi(Guarded("Doc", () =>
        {
            asked++;
            return true;
        }));
        var doc = ui.Spawn("Doc")!;

        ui.Host.SessionEnding!();
        Assert.True(doc.IsClosed);
        Assert.Equal(0, asked);
    }
}
