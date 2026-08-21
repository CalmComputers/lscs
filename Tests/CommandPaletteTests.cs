using Lightspeed.Core;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

public sealed class CommandPaletteTests
{
    /// <summary>A list carrying widget-owned commands.</summary>
    private sealed class OwnerList : ListBox, ICommandOwner
    {
        public CommandSet Commands { get; }

        public OwnerList(IWidgetContainer parent, CommandBindings bindings)
            : base(parent, "Things", new[] { "one" })
        {
            Commands = new CommandSet(bindings, "Things");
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
                var list = new OwnerList(context.App, context.Shell.Bindings);
                list.Commands.Add(new Command
                {
                    Name = "Do Thing",
                    Category = "Edit",
                    Description = "does the thing",
                    Binding = KeyCombo.WithCtrl(Key.Char('d')),
                    Execute = () => counters.WidgetRuns++,
                    Enabled = () => widgetEnabled,
                });
                context.AppCommands.Add(new Command
                {
                    Name = "Transport",
                    Category = "Playback",
                    Binding = KeyCombo.WithCtrl(Key.Char('j')),
                    Execute = () => counters.AppRuns++,
                });
            },
        };
        return (definition, counters);
    }

    /// <summary>A program whose app set carries one global command.</summary>
    private static (ProgramDefinition definition, Counters counters) GlobalProgram()
    {
        var counters = new Counters();
        var definition = new ProgramDefinition
        {
            Name = "Player",
            Build = context =>
            {
                _ = new ListBox(context.App, "Deck", new[] { "x" });
                context.AppCommands.Add(new Command
                {
                    Name = "Ping",
                    Category = "Playback",
                    Description = "Answer from anywhere",
                    Scope = CommandScope.Global,
                    Binding = KeyCombo.CtrlShift(Key.Char('9')),
                    Execute = () =>
                    {
                        counters.AppRuns++;
                        context.App.Announce("Pinged");
                    },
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
        // No title label: the opening announcement is the All list.
        Assert.Contains(spoken, s => s.Contains("All"));
        Assert.Contains(spoken, s => s.Contains("Do Thing, control d, does the thing"));

        ui.Input(InputKind.Activate);
        ui.Drain();
        Assert.Equal(1, counters.WidgetRuns);
        // The palette closed; focus is back on the list.
        ui.Input(InputKind.SpeakFocus);
        Assert.Contains(ui.Spoken(), s => s.Contains("Things"));
    }

    [Fact]
    public void CategoriesGetTheirOwnListsAfterAllCommands()
    {
        var (definition, _) = TestProgram();
        using var ui = new ShellTestUi(definition);
        ui.Shell.Spawn("Prog");
        ui.Drain();

        ui.Combo(KeyCombo.CtrlShift(Key.Char('p')));
        // Focus opens on the All list.
        ui.Drain();
        ui.Input(InputKind.SpeakFocus);
        Assert.Contains(ui.Spoken(), s => s.Contains("All"));

        // Next list is Edit (category order), holding only Do Thing.
        ui.Input(InputKind.NavigateNext);
        var edit = ui.Spoken();
        Assert.Contains(edit, s => s.Contains("Edit"));
        Assert.Contains(edit, s => s.Contains("Do Thing"));

        ui.Input(InputKind.NavigateNext);
        var playback = ui.Spoken();
        Assert.Contains(playback, s => s.Contains("Playback"));
        Assert.Contains(playback, s => s.Contains("Transport"));
    }

    [Fact]
    public void AltLettersJumpBetweenThePaletteLists()
    {
        var (definition, counters) = TestProgram();
        using var ui = new ShellTestUi(definition);
        ui.Shell.Spawn("Prog");
        ui.Drain();

        ui.Combo(KeyCombo.CtrlShift(Key.Char('p')));
        ui.Drain();

        // First free letter of each list name: All a, Edit e,
        // Playback p.
        Assert.True(ui.Combo(KeyCombo.WithAlt(Key.Char('p'))));
        var playback = ui.Spoken();
        Assert.Contains(playback, s => s.Contains("Playback"));
        Assert.Contains(playback, s => s.Contains("Transport"));

        Assert.True(ui.Combo(KeyCombo.WithAlt(Key.Char('e'))));
        Assert.Contains(ui.Spoken(), s => s.Contains("Edit"));

        Assert.True(ui.Combo(KeyCombo.WithAlt(Key.Char('a'))));
        Assert.Contains(ui.Spoken(), s => s.Contains("All"));

        // The jump landed somewhere activation works from.
        ui.Input(InputKind.Activate);
        ui.Drain();
        Assert.Equal(1, counters.WidgetRuns);
    }

    [Fact]
    public void ActivatingFromACategoryListExecutes()
    {
        var (definition, counters) = TestProgram();
        using var ui = new ShellTestUi(definition);
        ui.Shell.Spawn("Prog");
        ui.Drain();

        ui.Combo(KeyCombo.CtrlShift(Key.Char('p')));
        ui.Drain();
        ui.Input(InputKind.NavigateNext); // All -> Edit
        ui.Input(InputKind.NavigateNext); // Edit -> Playback
        ui.Drain();
        ui.Input(InputKind.Activate); // Transport
        ui.Drain();
        Assert.Equal(1, counters.AppRuns);
    }

    [Fact]
    public void AltTapOpensThePalette()
    {
        var (definition, _) = TestProgram();
        using var ui = new ShellTestUi(definition);
        ui.Shell.Spawn("Prog");
        ui.Drain();

        ui.Host.AltTap!.Invoke();
        Assert.Contains(ui.Spoken(), s => s.Contains("All"));
    }

    [Fact]
    public void DialogsHideWidgetCommandsButNotAppCommands()
    {
        var (definition, _) = TestProgram();
        using var ui = new ShellTestUi(definition);
        var hosted = ui.Shell.Spawn("Prog")!;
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
    public void GlobalCommandsFireFromOtherAppsWithoutSwitching()
    {
        var (player, playerCounters) = GlobalProgram();
        var (prog, _) = TestProgram();
        using var ui = new ShellTestUi(player, prog);
        ui.Shell.Spawn("Player");
        var active = ui.Shell.Spawn("Prog")!;
        ui.Drain();

        Assert.True(ui.Combo(KeyCombo.CtrlShift(Key.Char('9'))));
        Assert.Equal(1, playerCounters.AppRuns);
        // The user stayed where they were, and heard the answer.
        Assert.True(active.IsActive);
        Assert.Contains(ui.Spoken(), s => s.Contains("Pinged"));
    }

    [Fact]
    public void PaletteListsOtherAppsGlobalsWithTheirSource()
    {
        var (player, playerCounters) = GlobalProgram();
        var (prog, _) = TestProgram();
        using var ui = new ShellTestUi(player, prog);
        ui.Shell.Spawn("Player");
        var active = ui.Shell.Spawn("Prog")!;
        ui.Drain();

        ui.Combo(KeyCombo.CtrlShift(Key.Char('p')));
        ui.Drain();
        // Walk down the All list: Do Thing, Transport, then the entry
        // from Player, suffixed with its source.
        ui.Input(InputKind.MoveDown);
        ui.Input(InputKind.MoveDown);
        var spoken = ui.Spoken();
        Assert.Contains(spoken, s =>
            s.Contains("Ping") && s.Contains("from Player") && s.Contains("Answer from anywhere"));

        // Activating it executes in Player without leaving Prog.
        ui.Input(InputKind.Activate);
        ui.Drain();
        Assert.Equal(1, playerCounters.AppRuns);
        Assert.True(active.IsActive);
    }

    [Fact]
    public void BindingOverAnotherAppsGlobalCoexistsAfterConfirmation()
    {
        var (player, playerCounters) = GlobalProgram();
        var (prog, counters) = TestProgram();
        using var ui = new ShellTestUi(player, prog);
        ui.Shell.Spawn("Player");
        ui.Shell.Spawn("Prog");
        ui.Drain();

        // Bind Ping's combo onto Do Thing (first entry in the palette).
        ui.Combo(KeyCombo.CtrlShift(Key.Char('p')));
        ui.Drain();
        ui.Combo(KeyCombo.WithCtrl(Key.Space));
        ui.Drain();
        ui.Combo(KeyCombo.CtrlShift(Key.Char('9')));
        Assert.Contains(ui.Spoken(), s => s.Contains(
            "is also bound to Ping from Player. Bind anyway?"));
        ui.Input(InputKind.Activate); // Yes
        ui.Drain();
        ui.Input(InputKind.Dismiss); // leave the palette
        ui.Drain();

        // Both keep the combo: the active app's own command wins here,
        // and Player still answers it from elsewhere once Do Thing is
        // out of reach.
        ui.Combo(KeyCombo.CtrlShift(Key.Char('9')));
        Assert.Equal(1, counters.WidgetRuns);
        Assert.Equal(0, playerCounters.AppRuns);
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
