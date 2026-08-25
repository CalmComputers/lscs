using Lightspeed.Core;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>Go Here: the palette's per-task jump entries and the
/// bindable per-program jump that fires from anywhere, spawning when
/// nothing runs.</summary>
public sealed class GoHereTests
{
    [Fact]
    public void PaletteListsGoHerePerOtherTaskAndSwitches()
    {
        using var ui = new ShellTestUi(TestPrograms.Program("Player"), TestPrograms.Program("Prog"));
        var player = ui.Spawn("Player")!;
        ui.Spawn("Prog");

        ui.Press("ctrl+shift+p");
        ui.Type("go here");
        ui.Expect("Go Here, from Player, Switch to Player 1 of 1");

        ui.Press("enter");
        Assert.True(player.IsActive);
    }

    [Fact]
    public void ABoundGoHereJumpsFromAnywhere()
    {
        using var ui = new ShellTestUi(TestPrograms.Program("Player"), TestPrograms.Program("Prog"));
        var player = ui.Spawn("Player")!;
        var prog = ui.Spawn("Prog")!;
        ui.Shell.Bindings.SetOverride(
            new CommandIdentity(CommandScope.Global, "Player", Shell.GoHereName),
            new[] { KeyCombo.WithCtrl(Key.Char('j')) });

        Assert.True(prog.IsActive);
        Assert.True(ui.Press("ctrl+j"));
        Assert.True(player.IsActive);
    }

    [Fact]
    public void ABoundGoHereSpawnsWhenNothingRuns()
    {
        using var ui = new ShellTestUi(TestPrograms.Program("Player"), TestPrograms.Program("Prog"));
        ui.Spawn("Prog");
        ui.Shell.Bindings.SetOverride(
            new CommandIdentity(CommandScope.Global, "Player", Shell.GoHereName),
            new[] { KeyCombo.WithCtrl(Key.Char('j')) });

        Assert.True(ui.Press("ctrl+j"));
        var player = Assert.Single(ui.Shell.InstancesOf("Player"));
        Assert.True(player.IsActive);
    }
}
