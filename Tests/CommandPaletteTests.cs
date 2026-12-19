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
        ui.Spawn("Prog");

        Assert.True(ui.Press("ctrl+shift+p"));
        // No title label: the opening announcement is the All list.
        // SPEECH: "no filter" and the "alt a" mnemonic ride on every palette open; the selected entry has no position.
        ui.Expect("All list Do Thing, control d, does the thing 1 of 2 no filter alt a");

        ui.Press("enter");
        Assert.Equal(1, counters.WidgetRuns);
        // The palette closed; focus is back on the list.
        ui.Input(InputKind.SpeakFocus);
        ui.Expect("Things list one");
    }

    [Theory]
    [InlineData("applications")]
    [InlineData("shift+f10")]
    public void TheContextMenuKeysOpenThePalette(string key)
    {
        var (definition, _) = TestProgram();
        using var ui = new ShellTestUi(definition);
        ui.Spawn("Prog");

        Assert.True(ui.Press(key));
        ui.Expect("All list Do Thing, control d, does the thing 1 of 2 no filter alt a");
    }

    [Fact]
    public void CommandsAboutWhereTheUserIsComeFirstAndHaveTheirOwnList()
    {
        var here = true;
        var definition = new ProgramDefinition
        {
            Name = "Prog",
            Build = context =>
            {
                _ = new ListBox(context.App, "Things", new[] { "one" });
                context.AppCommands.Add(new Command
                {
                    Name = "Alpha", Category = "Edit", Execute = () => { },
                });
                context.AppCommands.Add(new Command
                {
                    Name = "Edit Table", Category = "Edit", Execute = () => { }, Here = () => here,
                });
            },
        };
        using var ui = new ShellTestUi(definition);
        ui.Spawn("Prog");

        ui.Press("applications");
        ui.Expect("All list Edit Table 1 of 2 no filter alt a");
        ui.Press("tab");
        ui.Expect("Here list Edit Table 1 of 1 no filter alt h");
        // A typed filter ranks it with the rest.
        ui.Press("alt+a");
        ui.Spoken();
        ui.Type("alp");
        Assert.Contains(ui.Spoken(), line => line.Contains("Alpha"));
        ui.Press("escape");
        ui.Press("escape");
        ui.Spoken();

        // Elsewhere, the palette is as it always was.
        here = false;
        ui.Press("ctrl+shift+p");
        ui.Expect("All list Alpha 1 of 2 no filter alt a");
        ui.Press("tab");
        ui.Expect("Edit list Alpha 1 of 2 no filter alt e");
    }

    [Fact]
    public void CategoriesGetTheirOwnListsAfterAllCommands()
    {
        var (definition, _) = TestProgram();
        using var ui = new ShellTestUi(definition);
        ui.Spawn("Prog");

        ui.Press("ctrl+shift+p");
        // Focus opens on the All list.
        ui.Input(InputKind.SpeakFocus);
        ui.Expect("All list Do Thing, control d, does the thing 1 of 2 no filter alt a");

        // Next list is Edit (category order), holding only Do Thing.
        ui.Press("tab");
        ui.Expect("Edit list Do Thing, control d, does the thing 1 of 1 no filter alt e");

        ui.Press("tab");
        ui.Expect("Playback list Transport, control j 1 of 1 no filter alt p");
    }

    [Fact]
    public void AltLettersJumpBetweenThePaletteLists()
    {
        var (definition, counters) = TestProgram();
        using var ui = new ShellTestUi(definition);
        ui.Spawn("Prog");

        ui.Press("ctrl+shift+p");

        // First free letter of each list name: All a, Edit e,
        // Playback p.
        Assert.True(ui.Press("alt+p"));
        ui.Expect("Playback list Transport, control j 1 of 1 no filter alt p");

        Assert.True(ui.Press("alt+e"));
        ui.Expect("Edit list Do Thing, control d, does the thing 1 of 1 no filter alt e");

        Assert.True(ui.Press("alt+a"));
        ui.Expect("All list Do Thing, control d, does the thing 1 of 2 no filter alt a");

        // The jump landed somewhere activation works from.
        ui.Press("enter");
        Assert.Equal(1, counters.WidgetRuns);
    }

    [Fact]
    public void ActivatingFromACategoryListExecutes()
    {
        var (definition, counters) = TestProgram();
        using var ui = new ShellTestUi(definition);
        ui.Spawn("Prog");

        ui.Press("ctrl+shift+p");
        ui.Press("tab"); // All -> Edit
        ui.Press("tab"); // Edit -> Playback
        ui.Press("enter"); // Transport
        Assert.Equal(1, counters.AppRuns);
    }

    [Fact]
    public void AltTapOpensThePalette()
    {
        var (definition, _) = TestProgram();
        using var ui = new ShellTestUi(definition);
        ui.Spawn("Prog");

        ui.Drain();
        ui.Host.AltTap!.Invoke();
        ui.Expect("All list Do Thing, control d, does the thing 1 of 2 no filter alt a");
    }

    [Fact]
    public void OpeningThePaletteTwiceIsANoOp()
    {
        var (definition, _) = TestProgram();
        using var ui = new ShellTestUi(definition);
        ui.Spawn("Prog");

        ui.Press("ctrl+shift+p");
        ui.Expect("All list Do Thing, control d, does the thing 1 of 2 no filter alt a");
        ui.Press("ctrl+shift+p");
        ui.ExpectNoSpeech();
        ui.Drain();
        ui.Host.AltTap!.Invoke();
        ui.ExpectNoSpeech();
        ui.Press("escape");
        ui.Press("ctrl+shift+p");
        ui.Expect("All list Do Thing, control d, does the thing 1 of 2 no filter alt a");
    }

    /// <summary>A palette left open in one program is that program's
    /// alone: it opens in another, and is still there to come back to.</summary>
    [Fact]
    public void APaletteOpenInOneProgramDoesNotStopAnother()
    {
        var (player, _) = GlobalProgram();
        var (prog, _) = TestProgram();
        using var ui = new ShellTestUi(player, prog);
        var first = ui.Spawn("Player")!;
        ui.Press("ctrl+shift+p");
        ui.Expect("All list Ping, control shift 9, Answer from anywhere 1 of 1 no filter alt a");

        ui.Spawn("Prog");
        ui.Press("ctrl+shift+p");
        ui.Expect("All list Do Thing, control d, does the thing 1 of 4 no filter alt a");
        ui.Press("escape");

        // Back where it was left open, a second open is still a no-op.
        ui.Shell.Activate(first);
        ui.Drain();
        ui.Press("ctrl+shift+p");
        ui.ExpectNoSpeech();
        Assert.True(first.App.HasOpenDialog);
        ui.Press("escape");
        Assert.False(first.App.HasOpenDialog);
    }

    /// <summary>A program closed with its palette open takes the palette
    /// with it, and every other program can still open one.</summary>
    [Fact]
    public void AProgramClosedWithItsPaletteOpenLeavesThePaletteWorking()
    {
        var (player, _) = GlobalProgram();
        var (prog, _) = TestProgram();
        using var ui = new ShellTestUi(player, prog);
        ui.Spawn("Prog");
        var closing = ui.Spawn("Player")!;
        ui.Press("ctrl+shift+p");
        closing.Close();
        ui.Drain();
        Assert.True(closing.IsClosed);

        ui.Press("ctrl+shift+p");
        ui.Expect("All list Do Thing, control d, does the thing 1 of 2 no filter alt a");
    }

    [Fact]
    public void DialogsHideWidgetCommandsButNotAppCommands()
    {
        var (definition, _) = TestProgram();
        using var ui = new ShellTestUi(definition);
        var hosted = ui.Spawn("Prog")!;

        hosted.App.ShowMessage("Busy now");
        ui.Press("ctrl+shift+p");

        // Only the app command is visible: "1 of 1".
        ui.Input(InputKind.SpeakFocus);
        ui.Expect("All list Transport, control j 1 of 1 no filter alt a");
    }

    [Fact]
    public void AppCommandBindingsDispatchWhenTheAppDeclines()
    {
        var (definition, counters) = TestProgram();
        using var ui = new ShellTestUi(definition);
        ui.Spawn("Prog");

        Assert.True(ui.Press("ctrl+j"));
        Assert.Equal(1, counters.AppRuns);

        // Widget bindings still belong to the widget, not the shell.
        Assert.True(ui.Press("ctrl+d"));
        Assert.Equal(1, counters.WidgetRuns);
    }

    [Fact]
    public void GlobalCommandsFireFromOtherAppsWithoutSwitching()
    {
        var (player, playerCounters) = GlobalProgram();
        var (prog, _) = TestProgram();
        using var ui = new ShellTestUi(player, prog);
        ui.Spawn("Player");
        var active = ui.Spawn("Prog")!;

        Assert.True(ui.Press("ctrl+shift+9"));
        Assert.Equal(1, playerCounters.AppRuns);
        // The user stayed where they were, and heard the answer.
        Assert.True(active.IsActive);
        ui.Expect("Pinged");
    }

    [Fact]
    public void PaletteListsOtherAppsGlobalsWithTheirSource()
    {
        var (player, playerCounters) = GlobalProgram();
        var (prog, _) = TestProgram();
        using var ui = new ShellTestUi(player, prog);
        ui.Spawn("Player");
        var active = ui.Spawn("Prog")!;

        ui.Press("ctrl+shift+p");
        // Walk down the All list: Do Thing, Transport, then the entry
        // from Player, suffixed with its source.
        ui.Press("down");
        ui.Press("down");
        ui.Expect("Ping, control shift 9, from Player, Answer from anywhere 3 of 4");

        // Activating it executes in Player without leaving Prog.
        ui.Press("enter");
        Assert.Equal(1, playerCounters.AppRuns);
        Assert.True(active.IsActive);
    }

    [Fact]
    public void BindingOverAnotherAppsGlobalCoexistsAfterConfirmation()
    {
        var (player, playerCounters) = GlobalProgram();
        var (prog, counters) = TestProgram();
        using var ui = new ShellTestUi(player, prog);
        ui.Spawn("Player");
        ui.Spawn("Prog");

        // Bind Ping's combo onto Do Thing (first entry in the palette).
        ui.Press("ctrl+shift+p");
        ui.Press("ctrl+space");
        ui.Press("ctrl+shift+9");
        ui.Expect("control shift 9 is also bound to Ping from Player. Bind anyway? Yes button alt y");
        ui.Press("enter"); // Yes
        ui.Press("escape"); // leave the palette

        // Both keep the combo: the active app's own command wins here,
        // and Player still answers it from elsewhere once Do Thing is
        // out of reach.
        ui.Press("ctrl+shift+9");
        Assert.Equal(1, counters.WidgetRuns);
        Assert.Equal(0, playerCounters.AppRuns);
    }

    [Fact]
    public void DisabledCommandsAreListedUnavailableAndRefuse()
    {
        var (definition, counters) = TestProgram(widgetEnabled: false);
        using var ui = new ShellTestUi(definition);
        ui.Spawn("Prog");

        ui.Press("ctrl+shift+p");
        ui.Expect("All list Do Thing, unavailable, control d, does the thing 1 of 2 no filter alt a");

        ui.Press("enter");
        ui.Expect("Do Thing is unavailable");
        Assert.Equal(0, counters.WidgetRuns);
    }

    [Fact]
    public void TypingFiltersThePalette()
    {
        var (definition, _) = TestProgram();
        using var ui = new ShellTestUi(definition);
        ui.Spawn("Prog");

        ui.Press("ctrl+shift+p");
        ui.Type("transp");

        ui.Expect("Transport, control j 1 of 1");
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
        ui.Spawn("Bare");

        ui.Press("ctrl+shift+p");
        ui.Expect("No commands here");
    }
}
