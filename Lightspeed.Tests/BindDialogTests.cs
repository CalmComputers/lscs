using Lightspeed.Core;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The palette's bind dialog: capture, the unbind toggle,
/// reserved refusals, conflict moves, defaults, persistence, and live
/// re-application across instances.</summary>
public sealed class BindDialogTests
{
    private sealed class OwnerList : ListBox, ICommandOwner
    {
        public CommandSet Commands { get; }

        public OwnerList(IWidgetContainer parent, CommandBindings bindings)
            : base(parent, "Things", new[] { "one" })
        {
            Commands = new CommandSet(bindings);
        }

        protected override bool OnInput(in InputEvent input) =>
            Commands.TryHandle(input) || base.OnInput(input);

        public override bool ReservesKey(KeyCombo combo) =>
            Commands.Reserves(combo) || base.ReservesKey(combo);
    }

    private sealed class Counters
    {
        public int Thing;
        public int Other;
    }

    private static (ProgramDefinition definition, Counters counters) Program()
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
                    Binding = KeyCombo.WithCtrl(Key.Char('d')),
                    Execute = () => counters.Thing++,
                });
                list.Commands.Add(new Command
                {
                    Name = "Other Thing",
                    Binding = KeyCombo.WithCtrl(Key.Char('j')),
                    Execute = () => counters.Other++,
                });
            },
        };
        return (definition, counters);
    }

    /// <summary>Open the palette on "Do Thing" and enter bind mode.</summary>
    private static void OpenBind(ShellTestUi ui)
    {
        ui.Combo(KeyCombo.CtrlShift(Key.Char('p')));
        ui.Drain();
        ui.Combo(KeyCombo.WithCtrl(Key.Space));
        ui.Drain(); // the posted bind request opens the dialog
    }

    [Fact]
    public void CapturingAComboRebindsEverywhereAndPersists()
    {
        var (definition, counters) = Program();
        using var ui = new ShellTestUi(definition);
        ui.Shell.Spawn("Prog");
        ui.Drain();

        OpenBind(ui);
        ui.Combo(KeyCombo.WithCtrl(Key.Char('g')));
        Assert.Contains(ui.Spoken(), s => s.Contains("Bound Do Thing to control g"));
        ui.Input(InputKind.Dismiss); // leave the palette
        ui.Drain();

        // The new combo fires; the old default does nothing.
        Assert.True(ui.Combo(KeyCombo.WithCtrl(Key.Char('g'))));
        Assert.Equal(1, counters.Thing);
        ui.Combo(KeyCombo.WithCtrl(Key.Char('d')));
        Assert.Equal(1, counters.Thing);

        // And it stuck in the settings document.
        var saved = ui.Shell.Settings.Get("bindings", BindingJsonContext.Default.BindingSettings);
        Assert.Contains(saved.Entries, e => e.Command == "Do Thing" && e.Combo == "ctrl+g");
    }

    [Fact]
    public void CapturingTheCurrentBindingUnbinds()
    {
        var (definition, counters) = Program();
        using var ui = new ShellTestUi(definition);
        ui.Shell.Spawn("Prog");
        ui.Drain();

        OpenBind(ui);
        ui.Combo(KeyCombo.WithCtrl(Key.Char('d')));
        Assert.Contains(ui.Spoken(), s => s.Contains("Unbound Do Thing"));
        ui.Input(InputKind.Dismiss);
        ui.Drain();

        ui.Combo(KeyCombo.WithCtrl(Key.Char('d')));
        Assert.Equal(0, counters.Thing);
    }

    [Fact]
    public void ReservedCombosAreRefusedAndTheDialogStays()
    {
        var (definition, _) = Program();
        using var ui = new ShellTestUi(definition);
        ui.Shell.Spawn("Prog");
        ui.Drain();

        OpenBind(ui);
        ui.Combo(KeyCombo.CtrlShift(Key.Char('p')));
        var spoken = ui.Spoken();
        Assert.Contains(spoken, s => s.Contains("reserved for the command palette"));

        // Still in the dialog: another capture works.
        ui.Combo(KeyCombo.WithCtrl(Key.Char('g')));
        Assert.Contains(ui.Spoken(), s => s.Contains("Bound Do Thing to control g"));
    }

    [Fact]
    public void ConflictsMoveTheComboAfterConfirmation()
    {
        var (definition, counters) = Program();
        using var ui = new ShellTestUi(definition);
        ui.Shell.Spawn("Prog");
        ui.Drain();

        OpenBind(ui);
        ui.Combo(KeyCombo.WithCtrl(Key.Char('j'))); // Other Thing's combo
        Assert.Contains(ui.Spoken(),
            s => s.Contains("control j is bound to Other Thing. Move it to Do Thing?"));

        ui.Input(InputKind.Activate); // Yes is the primary
        Assert.Contains(ui.Spoken(), s => s.Contains("Bound Do Thing to control j"));
        ui.Input(InputKind.Dismiss);
        ui.Drain();

        ui.Combo(KeyCombo.WithCtrl(Key.Char('j')));
        Assert.Equal(1, counters.Thing);
        Assert.Equal(0, counters.Other); // its combo moved away
    }

    [Fact]
    public void DecliningTheConflictKeepsEverything()
    {
        var (definition, counters) = Program();
        using var ui = new ShellTestUi(definition);
        ui.Shell.Spawn("Prog");
        ui.Drain();

        OpenBind(ui);
        ui.Combo(KeyCombo.WithCtrl(Key.Char('j')));
        ui.Drain();
        ui.Input(InputKind.NavigateNext); // Yes -> No
        ui.Input(InputKind.Activate);
        ui.Drain();

        // Escape all the way out, then check nothing changed.
        ui.Input(InputKind.Dismiss);
        ui.Input(InputKind.Dismiss);
        ui.Drain();
        ui.Combo(KeyCombo.WithCtrl(Key.Char('j')));
        Assert.Equal(1, counters.Other);
        Assert.Equal(0, counters.Thing);
    }

    [Fact]
    public void ResetRestoresTheCodeDefault()
    {
        var (definition, counters) = Program();
        using var ui = new ShellTestUi(definition);
        ui.Shell.Spawn("Prog");
        ui.Drain();
        ui.Shell.Bindings.SetOverride("Do Thing", KeyCombo.WithCtrl(Key.Char('g')));

        OpenBind(ui);
        ui.Input(InputKind.NavigateNext); // field -> Unbind
        ui.Input(InputKind.NavigateNext); // Unbind -> Reset to Default
        ui.Input(InputKind.Activate);
        Assert.Contains(ui.Spoken(), s => s.Contains("Reset Do Thing to control d"));
        ui.Input(InputKind.Dismiss);
        ui.Drain();

        ui.Combo(KeyCombo.WithCtrl(Key.Char('d')));
        Assert.Equal(1, counters.Thing);
    }

    [Fact]
    public void RebindsLandInEveryLiveInstance()
    {
        var (definition, counters) = Program();
        using var ui = new ShellTestUi(definition);
        var first = ui.Shell.Spawn("Prog");
        var second = ui.Shell.Spawn("Prog");
        ui.Drain();

        ui.Shell.Bindings.SetOverride("Do Thing", KeyCombo.WithCtrl(Key.Char('g')));

        // Fires in the active (second) instance…
        ui.Combo(KeyCombo.WithCtrl(Key.Char('g')));
        Assert.Equal(1, counters.Thing);
        // …and in the first once it is active again.
        ui.Host.Activate(first);
        ui.Drain();
        ui.Combo(KeyCombo.WithCtrl(Key.Char('g')));
        Assert.Equal(2, counters.Thing);
        _ = second;
    }

    [Fact]
    public void OverridesApplyToFreshInstancesAndFreshShells()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lightspeed-bind-" + Guid.NewGuid().ToString("N"));
        try
        {
            var (definition, _) = Program();
            using (var host = MultiAppHost.Headless())
            {
                var shell = new Shell(host, new[] { definition },
                    new SettingsStore(dir), new FakeOpener());
                shell.Bindings.SetOverride("Do Thing", KeyCombo.WithCtrl(Key.Char('g')));
            }

            var (freshDefinition, freshCounters) = Program();
            using var freshHost = MultiAppHost.Headless();
            var freshShell = new Shell(freshHost, new[] { freshDefinition },
                new SettingsStore(dir), new FakeOpener());
            freshShell.Spawn("Prog");
            freshHost.DispatchEvents();

            freshHost.HandleInput(InputEvent.RawKey(
                KeyCombo.WithCtrl(Key.Char('g')).ToFlat().Key,
                KeyCombo.WithCtrl(Key.Char('g')).ToFlat().Mods));
            Assert.Equal(1, freshCounters.Thing);
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }
}
