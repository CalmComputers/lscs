using Lightspeed.Core;
using Lightspeed.Home;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>System-wide bindings: a global command's system combo is
/// registered with the OS while something can answer it, a press
/// dispatches the command from wherever focus was, and the window
/// comes forward only when the dispatch tried to switch tasks.</summary>
public sealed class SystemHotkeyTests
{
    private static readonly KeyCombo Toggle = KeyCombo.WinAlt(Key.Char('k'));

    private sealed class Counter
    {
        public int Toggles;
    }

    /// <summary>A program with one global command shipping a
    /// system-wide default.</summary>
    private static (ProgramDefinition definition, Counter counter) Player()
    {
        var counter = new Counter();
        var definition = new ProgramDefinition
        {
            Name = "Player",
            Build = context =>
            {
                _ = new ListBox(context.App, "Tracks", new[] { "one" });
                context.AppCommands.Add(new Command
                {
                    Name = "Toggle",
                    Category = "Playback",
                    Scope = CommandScope.Global,
                    Binding = KeyCombo.WithCtrl(Key.Char('p')),
                    SystemBinding = Toggle,
                    Execute = () => counter.Toggles++,
                });
            },
        };
        return (definition, counter);
    }

    [Fact]
    public void ASystemDefaultIsRegisteredWhileAnInstanceRunsAndReleasedWhenItCloses()
    {
        var (player, _) = Player();
        using var ui = new ShellTestUi(player, TestPrograms.Program("Prog"));
        Assert.False(ui.Hotkeys.Holds(Toggle));

        var instance = ui.Spawn("Player")!;
        ui.Tick();
        Assert.True(ui.Hotkeys.Holds(Toggle));

        instance.Close();
        ui.Tick();
        Assert.False(ui.Hotkeys.Holds(Toggle));
    }

    [Fact]
    public void ASystemComboIsAlsoAnOrdinaryBinding()
    {
        var (player, counter) = Player();
        using var ui = new ShellTestUi(player);
        ui.Spawn("Player");

        Assert.True(ui.Press("win+alt+k"));
        Assert.Equal(1, counter.Toggles);
    }

    [Fact]
    public void APressRunsTheCommandInPlaceWithoutRaisingTheWindow()
    {
        var (player, counter) = Player();
        using var ui = new ShellTestUi(player, TestPrograms.Program("Prog"));
        ui.Spawn("Player");
        var prog = ui.Spawn("Prog")!;
        ui.Tick();

        ui.Hotkey("win+alt+k");
        Assert.Equal(1, counter.Toggles);
        Assert.True(prog.IsActive);
        Assert.Equal(0, ui.Shell.WindowRaised);
    }

    [Fact]
    public void AGoHereBoundSystemWideSwitchesAndRaisesTheWindow()
    {
        using var ui = new ShellTestUi(TestPrograms.Program("Player"), TestPrograms.Program("Prog"));
        var player = ui.Spawn("Player")!;
        ui.Spawn("Prog");
        var jump = KeyCombo.WinAlt(Key.Char('j'));
        ui.Shell.Bindings.SetOverride(
            new CommandIdentity(CommandScope.Global, "Player", Shell.GoHereName),
            new[] { jump }, new[] { jump });
        ui.Tick();
        Assert.True(ui.Hotkeys.Holds(jump));

        ui.Hotkey("win+alt+j");
        ui.Expect("Player", "Player list list empty");
        Assert.True(player.IsActive);
        Assert.Equal(1, ui.Shell.WindowRaised);

        // Already there: the switch is a no-op, the raise is not - the
        // press came from another window, and the user wants this one.
        ui.Hotkey("win+alt+j");
        Assert.Equal(2, ui.Shell.WindowRaised);
    }

    [Fact]
    public void ARebindMovesTheRegistrationAndUnbindingReleasesIt()
    {
        var (player, counter) = Player();
        using var ui = new ShellTestUi(player);
        ui.Spawn("Player");
        var identity = new CommandIdentity(CommandScope.Global, "Player", "Toggle");
        var other = KeyCombo.WinAlt(Key.Char('m'));

        ui.Shell.Bindings.SetOverride(identity, new[] { other }, new[] { other });
        ui.Tick();
        Assert.False(ui.Hotkeys.Holds(Toggle));
        Assert.True(ui.Hotkeys.Holds(other));
        ui.Hotkey("win+alt+m");
        Assert.Equal(1, counter.Toggles);

        ui.Shell.Bindings.SetOverride(identity, new[] { KeyCombo.WithCtrl(Key.Char('p')) });
        ui.Tick();
        Assert.Empty(ui.Hotkeys.Registered);

        ui.Shell.Bindings.RemoveOverride(identity);
        ui.Tick();
        Assert.True(ui.Hotkeys.Holds(Toggle));
    }

    [Fact]
    public void ARefusedComboIsAnnouncedOnceAndRetriedQuietly()
    {
        var (player, _) = Player();
        using var ui = new ShellTestUi(player);
        ui.Hotkeys.Taken.Add(Toggle);

        ui.Spawn("Player");
        ui.Expect("Player", "Tracks list one");
        ui.Tick();
        ui.Expect("windows alt k is already taken by another program");
        Assert.Equal("is already taken by another program", ui.Shell.RefusedHotkeys[Toggle]);

        // Another sync (a rebind of anything) retries without repeating itself.
        ui.Shell.Bindings.SetOverride(
            new CommandIdentity(CommandScope.Global, "Player", Shell.GoHereName),
            new[] { KeyCombo.WithCtrl(Key.Char('j')) });
        ui.Tick();
        ui.ExpectNoSpeech();

        // The other program let go: the next sync lands it.
        ui.Hotkeys.Taken.Remove(Toggle);
        ui.Shell.Bindings.RemoveOverride(
            new CommandIdentity(CommandScope.Global, "Player", Shell.GoHereName));
        ui.Tick();
        Assert.True(ui.Hotkeys.Holds(Toggle));
        Assert.Empty(ui.Shell.RefusedHotkeys);
    }

    [Fact]
    public void TheBindDialogOffersSystemWideOnAGlobalCommand()
    {
        var (player, counter) = Player();
        using var ui = new ShellTestUi(player);
        ui.Spawn("Player");

        ui.Press("ctrl+shift+p");
        ui.Type("toggle");
        ui.Expect("Toggle, control p, windows alt k system-wide 1 of 1");
        ui.Press("ctrl+space");
        ui.Expect("Bind Toggle. Currently control p, windows alt k system-wide. New shortcut shortcut field blank");
        ui.Press("tab");
        ui.Expect("System-wide check box not checked");
        ui.Press("space");
        ui.Expect("checked");
        ui.Press("shift+tab");
        ui.Press("win+alt+m");
        ui.Expect(
            "Bound Toggle to windows alt m system-wide",
            "All list Toggle, control p, windows alt k system-wide, windows alt m system-wide 1 of 1 filter toggle alt a");
        ui.Press("escape");

        ui.Tick();
        Assert.True(ui.Hotkeys.Holds(KeyCombo.WinAlt(Key.Char('m'))));
        ui.Hotkey("win+alt+m");
        Assert.Equal(1, counter.Toggles);

        var saved = ui.Shell.Settings.Get("bindings", BindingJsonContext.Default.BindingSettings);
        var entry = Assert.Single(saved.Entries, e => e.Command == "Toggle");
        Assert.Equal(new[] { "ctrl+p", "win+alt+k", "win+alt+m" }, entry.Combos);
        Assert.Equal(new[] { "win+alt+k", "win+alt+m" }, entry.System);
    }

    [Fact]
    public void CapturingASystemComboAgainUnregistersIt()
    {
        var (player, _) = Player();
        using var ui = new ShellTestUi(player);
        ui.Spawn("Player");

        ui.Press("ctrl+shift+p");
        ui.Type("toggle");
        ui.Press("ctrl+space");
        ui.Press("win+alt+k");
        ui.Expect("windows alt k unbound from Toggle",
            "All list Toggle, control p 1 of 1 filter toggle alt a");
        ui.Press("escape");
        ui.Tick();
        Assert.Empty(ui.Hotkeys.Registered);
    }

    [Fact]
    public void ALocalCommandsDialogHasNoSystemWideCheck()
    {
        using var ui = new ShellTestUi(new ProgramDefinition
        {
            Name = "Prog",
            Build = context =>
            {
                _ = new ListBox(context.App, "Things", new[] { "one" });
                context.AppCommands.Add(new Command
                {
                    Name = "Local Thing",
                    Category = "Edit",
                    Binding = KeyCombo.WithCtrl(Key.Char('d')),
                    Execute = () => { },
                });
            },
        });
        ui.Spawn("Prog");
        ui.Press("ctrl+shift+p");
        ui.Press("ctrl+space");
        ui.Press("tab");
        ui.Expect("Unbind All button");
    }

    [Fact]
    public void QuickSearchGoesHomeToABlankHubAndRaisesTheWindow()
    {
        using var ui = new ShellTestUi(HomeProgram.Create(), TestPrograms.Program("Editor"));
        ui.Spawn("Home");
        ui.Type("ed");
        ui.Spawn("Editor");
        ui.Tick();
        Assert.True(ui.Hotkeys.Holds(KeyCombo.WinAlt(Key.Space)));

        ui.Hotkey("win+alt+space");
        ui.Expect("Search list blank alt s");
        Assert.Equal(1, ui.Shell.WindowRaised);
        Assert.Equal("Home", ui.Shell.Active?.Name);

        // In-window, from another program, the same by its ordinary combo.
        ui.Spawn("Editor");
        Assert.True(ui.Press("ctrl+shift+f"));
        ui.Expect("Search list blank alt s");
        Assert.Equal(1, ui.Shell.WindowRaised);
    }

    [Fact]
    public void BringLightspeedForwardRaisesTheWindowAndLeavesTheTask()
    {
        using var ui = new ShellTestUi(HomeProgram.Create(), TestPrograms.Program("Editor"));
        ui.Spawn("Home");
        var editor = ui.Spawn("Editor")!;
        var forward = KeyCombo.WinAlt(Key.Char('l'));
        // Unbound until the user binds it.
        ui.Tick();
        Assert.False(ui.Hotkeys.Holds(forward));
        ui.Shell.Bindings.SetOverride(
            new CommandIdentity(CommandScope.Global, "Home", "Bring Lightspeed Forward"),
            new[] { forward }, new[] { forward });
        ui.Tick();
        Assert.True(ui.Hotkeys.Holds(forward));

        ui.Hotkey("win+alt+l");
        ui.ExpectNoSpeech();
        Assert.True(editor.IsActive);
        Assert.Equal(1, ui.Shell.WindowRaised);

        // Inside the window it is already forward.
        Assert.True(ui.Press("win+alt+l"));
        ui.ExpectNoSpeech();
        Assert.True(editor.IsActive);
        Assert.Equal(1, ui.Shell.WindowRaised);
    }

    [Fact]
    public void QuickSearchFromHomeItselfReturnsToTheHub()
    {
        using var ui = new ShellTestUi(HomeProgram.Create(), TestPrograms.Program("Editor"));
        ui.Spawn("Home");
        ui.Tick();
        ui.Press("alt+p");
        ui.Expect("Programs list Editor alt p");

        ui.Hotkey("win+alt+space");
        ui.Expect("Search list blank alt s");
        Assert.Equal(1, ui.Shell.WindowRaised);
    }
}
