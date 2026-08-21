using Lightspeed.Core;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>Go Here: the palette's per-task jump entries and the
/// bindable per-program jump that fires from anywhere, spawning when
/// nothing runs.</summary>
public sealed class GoHereTests
{
    private static ProgramDefinition Plain(string name) => new()
    {
        Name = name,
        Build = context => _ = new ListBox(context.App, name + " body", new[] { "x" }),
    };

    [Fact]
    public void PaletteListsGoHerePerOtherTaskAndSwitches()
    {
        using var ui = new ShellTestUi(Plain("Player"), Plain("Prog"));
        var player = ui.Shell.Spawn("Player")!;
        ui.Shell.Spawn("Prog");
        ui.Drain();

        ui.Combo(KeyCombo.CtrlShift(Key.Char('p')));
        ui.Drain();
        foreach (var c in "go here")
            ui.Host.HandleInput(InputEvent.TypeChar(c));
        var spoken = ui.Spoken();
        Assert.Contains(spoken, s =>
            s.Contains("Go Here") && s.Contains("from Player") && s.Contains("Switch to Player"));

        ui.Input(InputKind.Activate);
        ui.Drain();
        Assert.True(player.IsActive);
    }

    [Fact]
    public void ABoundGoHereJumpsFromAnywhere()
    {
        using var ui = new ShellTestUi(Plain("Player"), Plain("Prog"));
        var player = ui.Shell.Spawn("Player")!;
        var prog = ui.Shell.Spawn("Prog")!;
        ui.Drain();
        ui.Shell.Bindings.SetOverride(
            new CommandIdentity(CommandScope.Global, "Player", Shell.GoHereName),
            new[] { KeyCombo.WithCtrl(Key.Char('j')) });

        Assert.True(prog.IsActive);
        Assert.True(ui.Combo(KeyCombo.WithCtrl(Key.Char('j'))));
        ui.Drain();
        Assert.True(player.IsActive);
    }

    [Fact]
    public void ABoundGoHereSpawnsWhenNothingRuns()
    {
        using var ui = new ShellTestUi(Plain("Player"), Plain("Prog"));
        ui.Shell.Spawn("Prog");
        ui.Drain();
        ui.Shell.Bindings.SetOverride(
            new CommandIdentity(CommandScope.Global, "Player", Shell.GoHereName),
            new[] { KeyCombo.WithCtrl(Key.Char('j')) });

        Assert.True(ui.Combo(KeyCombo.WithCtrl(Key.Char('j'))));
        ui.Drain();
        var player = Assert.Single(ui.Shell.InstancesOf("Player"));
        Assert.True(player.IsActive);
    }
}
