using Lightspeed.Core;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The palette's bind dialog: instant capture, the multibind
/// add and the toggle removal, reserved refusals, the same-app move
/// confirmation, the cross-app coexist confirmation, defaults,
/// persistence, and live re-application across instances.</summary>
public sealed class BindDialogTests
{
    private static readonly CommandIdentity DoThing =
        new(CommandScope.Local, "Prog", "Do Thing");

    private sealed class OwnerList : ListBox, ICommandOwner
    {
        public CommandSet Commands { get; }

        public OwnerList(IWidgetContainer parent, CommandBindings bindings)
            : base(parent, "Things", new[] { "one" })
        {
            Commands = new CommandSet(bindings, "Prog");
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
                    Category = "Edit",
                    Binding = KeyCombo.WithCtrl(Key.Char('d')),
                    Execute = () => counters.Thing++,
                });
                list.Commands.Add(new Command
                {
                    Name = "Other Thing",
                    Category = "Edit",
                    Binding = KeyCombo.WithCtrl(Key.Char('j')),
                    Execute = () => counters.Other++,
                });
            },
        };
        return (definition, counters);
    }

    /// <summary>Open the palette on "Do Thing" and enter bind mode.
    /// The palette opens focused on the All Commands list with the
    /// first entry selected.</summary>
    private static void OpenBind(ShellTestUi ui)
    {
        ui.Combo(KeyCombo.CtrlShift(Key.Char('p')));
        ui.Drain();
        ui.Combo(KeyCombo.WithCtrl(Key.Space));
        ui.Drain(); // the posted bind request opens the dialog
    }

    [Fact]
    public void CapturingAComboAddsItBesideTheDefaultAndPersists()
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

        // Multibind: the new combo fires and the default still does.
        Assert.True(ui.Combo(KeyCombo.WithCtrl(Key.Char('g'))));
        Assert.Equal(1, counters.Thing);
        ui.Combo(KeyCombo.WithCtrl(Key.Char('d')));
        Assert.Equal(2, counters.Thing);

        // And the whole list stuck in the settings document.
        var saved = ui.Shell.Settings.Get("bindings", BindingJsonContext.Default.BindingSettings);
        var entry = Assert.Single(saved.Entries,
            e => e.Owner == "Prog" && e.Command == "Do Thing");
        Assert.Equal(new[] { "ctrl+d", "ctrl+g" }, entry.Combos);
    }

    [Fact]
    public void CapturingAnExistingComboRemovesJustThatCombo()
    {
        var (definition, counters) = Program();
        using var ui = new ShellTestUi(definition);
        ui.Shell.Spawn("Prog");
        ui.Drain();
        ui.Shell.Bindings.SetOverride(DoThing,
            new[] { KeyCombo.WithCtrl(Key.Char('d')), KeyCombo.Plain(Key.F(6)) });

        OpenBind(ui);
        ui.Combo(KeyCombo.WithCtrl(Key.Char('d')));
        Assert.Contains(ui.Spoken(), s => s.Contains("control d unbound from Do Thing"));
        ui.Input(InputKind.Dismiss);
        ui.Drain();

        // The toggled combo is gone; the other survives.
        ui.Combo(KeyCombo.WithCtrl(Key.Char('d')));
        Assert.Equal(0, counters.Thing);
        ui.Combo(KeyCombo.Plain(Key.F(6)));
        Assert.Equal(1, counters.Thing);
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
    public void SameAppConflictsMoveTheComboAfterConfirmation()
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
    public void UnbindAllClearsEveryCombo()
    {
        var (definition, counters) = Program();
        using var ui = new ShellTestUi(definition);
        ui.Shell.Spawn("Prog");
        ui.Drain();
        ui.Shell.Bindings.SetOverride(DoThing,
            new[] { KeyCombo.WithCtrl(Key.Char('d')), KeyCombo.Plain(Key.F(6)) });

        OpenBind(ui);
        ui.Input(InputKind.NavigateNext); // field -> Unbind All
        ui.Input(InputKind.Activate);
        Assert.Contains(ui.Spoken(), s => s.Contains("Unbound Do Thing"));
        ui.Input(InputKind.Dismiss);
        ui.Drain();

        ui.Combo(KeyCombo.WithCtrl(Key.Char('d')));
        ui.Combo(KeyCombo.Plain(Key.F(6)));
        Assert.Equal(0, counters.Thing);
    }

    [Fact]
    public void ResetRestoresTheCodeDefault()
    {
        var (definition, counters) = Program();
        using var ui = new ShellTestUi(definition);
        ui.Shell.Spawn("Prog");
        ui.Drain();
        ui.Shell.Bindings.SetOverride(DoThing, new[] { KeyCombo.WithCtrl(Key.Char('g')) });

        OpenBind(ui);
        ui.Input(InputKind.NavigateNext); // field -> Unbind All
        ui.Input(InputKind.NavigateNext); // Unbind All -> Reset to Default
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
        var first = ui.Shell.Spawn("Prog")!;
        var second = ui.Shell.Spawn("Prog")!;
        ui.Drain();

        ui.Shell.Bindings.SetOverride(DoThing, new[] { KeyCombo.WithCtrl(Key.Char('g')) });

        // Fires in the active (second) instance…
        ui.Combo(KeyCombo.WithCtrl(Key.Char('g')));
        Assert.Equal(1, counters.Thing);
        // …and in the first once it is active again.
        ui.Host.Activate(first);
        ui.Drain();
        ui.Combo(KeyCombo.WithCtrl(Key.Char('g')));
        Assert.Equal(2, counters.Thing);
        // The override replaced the list: the default is gone.
        ui.Combo(KeyCombo.WithCtrl(Key.Char('d')));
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
                    new SettingsService(new SettingsStore(dir)), new FakeOpener());
                shell.Bindings.SetOverride(DoThing, new[] { KeyCombo.WithCtrl(Key.Char('g')) });
                // Overrides persist at the next flush, not at SetOverride.
                shell.SaveState();
            }

            var (freshDefinition, freshCounters) = Program();
            using var freshHost = MultiAppHost.Headless();
            var freshShell = new Shell(freshHost, new[] { freshDefinition },
                new SettingsService(new SettingsStore(dir)), new FakeOpener());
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
