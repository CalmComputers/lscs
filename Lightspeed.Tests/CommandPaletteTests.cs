using Lightspeed.Core;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

public sealed class CommandPaletteTests
{
    /// <summary>A list carrying widget-owned commands.</summary>
    private sealed class OwnerList : ListBox, ICommandOwner
    {
        public CommandSet Commands { get; } = new();

        public OwnerList(IWidgetContainer parent)
            : base(parent, "Things", new[] { "one" })
        {
        }

        protected override bool OnInput(in InputEvent input) =>
            Commands.TryHandle(input) || base.OnInput(input);
    }

    private sealed class Counters
    {
        public int WidgetRuns;
        public int AppRuns;
    }

    private static (ProgramDefinition definition, Counters counters) TestProgram(
        bool widgetEnabled = true)
    {
        var counters = new Counters();
        var definition = new ProgramDefinition
        {
            Name = "Prog",
            Build = context =>
            {
                var list = new OwnerList(context.App);
                list.Commands.Add(new Command
                {
                    Name = "Do Thing",
                    Description = "does the thing",
                    Binding = KeyCombo.WithCtrl(Key.Char('d')),
                    Execute = () => counters.WidgetRuns++,
                    Enabled = () => widgetEnabled,
                });
                context.AppCommands.Add(new Command
                {
                    Name = "Transport",
                    Binding = KeyCombo.WithCtrl(Key.Char('j')),
                    Execute = () => counters.AppRuns++,
                });
            },
        };
        return (definition, counters);
    }

    [Fact]
    public void PaletteListsWidgetAndAppCommandsAndExecutes()
    {
        var (definition, counters) = TestProgram();
        using var ui = new ShellTestUi(definition);
        ui.Shell.Spawn("Prog");
        ui.Drain();

        Assert.True(ui.Combo(KeyCombo.CtrlShift(Key.Char('p'))));
        var spoken = ui.Spoken();
        Assert.Contains(spoken, s => s.Contains("Commands"));
        Assert.Contains(spoken, s => s.Contains("Do Thing, control d, does the thing"));

        ui.Input(InputKind.Activate);
        ui.Drain();
        Assert.Equal(1, counters.WidgetRuns);
        // The palette closed; focus is back on the list.
        ui.Input(InputKind.SpeakFocus);
        Assert.Contains(ui.Spoken(), s => s.Contains("Things"));
    }

    [Fact]
    public void AltTapOpensThePalette()
    {
        var (definition, _) = TestProgram();
        using var ui = new ShellTestUi(definition);
        ui.Shell.Spawn("Prog");
        ui.Drain();

        ui.Host.AltTap!.Invoke();
        Assert.Contains(ui.Spoken(), s => s.Contains("Commands"));
    }

    [Fact]
    public void DialogsHideWidgetCommandsButNotAppCommands()
    {
        var (definition, _) = TestProgram();
        using var ui = new ShellTestUi(definition);
        var hosted = ui.Shell.Spawn("Prog");
        ui.Drain();

        hosted.App.ShowMessage("Busy now");
        ui.Drain();
        ui.Combo(KeyCombo.CtrlShift(Key.Char('p')));
        ui.Drain();

        // Only the app command is visible: "1 of 1".
        ui.Input(InputKind.SpeakFocus);
        var spoken = ui.Spoken();
        Assert.Contains(spoken, s => s.Contains("Transport"));
        Assert.DoesNotContain(spoken, s => s.Contains("Do Thing"));
    }

    [Fact]
    public void AppCommandBindingsDispatchWhenTheAppDeclines()
    {
        var (definition, counters) = TestProgram();
        using var ui = new ShellTestUi(definition);
        ui.Shell.Spawn("Prog");
        ui.Drain();

        Assert.True(ui.Combo(KeyCombo.WithCtrl(Key.Char('j'))));
        Assert.Equal(1, counters.AppRuns);

        // Widget bindings still belong to the widget, not the shell.
        Assert.True(ui.Combo(KeyCombo.WithCtrl(Key.Char('d'))));
        Assert.Equal(1, counters.WidgetRuns);
    }

    [Fact]
    public void DisabledCommandsAreListedUnavailableAndRefuse()
    {
        var (definition, counters) = TestProgram(widgetEnabled: false);
        using var ui = new ShellTestUi(definition);
        ui.Shell.Spawn("Prog");
        ui.Drain();

        ui.Combo(KeyCombo.CtrlShift(Key.Char('p')));
        Assert.Contains(ui.Spoken(), s => s.Contains("Do Thing") && s.Contains("unavailable"));

        ui.Input(InputKind.Activate);
        Assert.Contains(ui.Spoken(), s => s.Contains("Do Thing is unavailable"));
        Assert.Equal(0, counters.WidgetRuns);
    }

    [Fact]
    public void TypingFiltersThePalette()
    {
        var (definition, _) = TestProgram();
        using var ui = new ShellTestUi(definition);
        ui.Shell.Spawn("Prog");
        ui.Drain();

        ui.Combo(KeyCombo.CtrlShift(Key.Char('p')));
        ui.Drain();
        foreach (var c in "transp")
            ui.Host.HandleInput(InputEvent.TypeChar(c));

        var spoken = ui.Spoken();
        Assert.Contains(spoken, s => s.Contains("Transport") && s.Contains("1"));
    }

    [Fact]
    public void NoCommandsAnywhereAnnounces()
    {
        var bare = new ProgramDefinition
        {
            Name = "Bare",
            Build = context => _ = new ListBox(context.App, "Plain", new[] { "x" }),
        };
        using var ui = new ShellTestUi(bare);
        ui.Shell.Spawn("Bare");
        ui.Drain();

        ui.Combo(KeyCombo.CtrlShift(Key.Char('p')));
        Assert.Contains(ui.Spoken(), s => s.Contains("No commands here"));
    }
}
