using Lightspeed.Core;
using Srui;
using Srui.Testing;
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
    /// first entry selected; the posted bind request opens the dialog
    /// within the step.</summary>
    private static void OpenBind(ShellTestUi ui)
    {
        ui.Press("ctrl+shift+p");
        ui.Press("ctrl+space");
    }

    [Fact]
    public void CapturingAComboAddsItBesideTheDefaultAndPersists()
    {
        var (definition, counters) = Program();
        using var ui = new ShellTestUi(definition);
        ui.Spawn("Prog");

        OpenBind(ui);
        ui.Press("ctrl+g");
        // The closing restore re-announces the palette list, its line
        // carrying the combo the bind just added.
        ui.Expect("Bound Do Thing to control g",
            "All list Do Thing, control d, control g 1 of 2 no filter alt a");
        ui.Press("escape"); // leave the palette

        // Multibind: the new combo fires and the default still does.
        Assert.True(ui.Press("ctrl+g"));
        Assert.Equal(1, counters.Thing);
        ui.Press("ctrl+d");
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
        ui.Spawn("Prog");
        ui.Shell.Bindings.SetOverride(DoThing,
            new[] { KeyCombo.WithCtrl(Key.Char('d')), KeyCombo.Plain(Key.F(6)) });

        OpenBind(ui);
        ui.Press("ctrl+d");
        ui.Expect("control d unbound from Do Thing", "All list Do Thing, f6 1 of 2 no filter alt a");
        ui.Press("escape");

        // The toggled combo is gone; the other survives.
        ui.Press("ctrl+d");
        Assert.Equal(0, counters.Thing);
        ui.Press("f6");
        Assert.Equal(1, counters.Thing);
    }

    [Fact]
    public void ReservedCombosAreRefusedAndTheDialogStays()
    {
        var (definition, _) = Program();
        using var ui = new ShellTestUi(definition);
        ui.Spawn("Prog");

        OpenBind(ui);
        ui.Press("ctrl+shift+p");
        // SPEECH: the refused capture re-speaks the dialog's empty field, "blank", after the refusal.
        ui.Expect("control shift p is reserved for the command palette", "blank");

        // Still in the dialog: another capture works.
        ui.Press("ctrl+g");
        ui.Expect("Bound Do Thing to control g",
            "All list Do Thing, control d, control g 1 of 2 no filter alt a");
    }

    [Fact]
    public void AltLetterBindsWithItsCautionSaid()
    {
        var (definition, counters) = Program();
        using var ui = new ShellTestUi(definition);
        ui.Spawn("Prog");

        OpenBind(ui);
        ui.Press("alt+e");
        ui.Expect("Bound Do Thing to alt e; where a widget has alt plus this letter as its shortcut, that comes first",
            "All list Do Thing, control d, alt e 1 of 2 no filter alt a");
        ui.Press("escape");

        // Outside the palette, where no widget claims the letter, it fires.
        Assert.True(ui.Press("alt+e"));
        Assert.Equal(1, counters.Thing);
    }

    [Fact]
    public void TheContextMenuKeysAreThePalettes()
    {
        var (definition, _) = Program();
        using var ui = new ShellTestUi(definition);
        ui.Spawn("Prog");

        OpenBind(ui);
        ui.Press("applications");
        ui.Expect("applications is reserved for the command palette", "blank");
        ui.Press("shift+f10");
        ui.Expect("shift f10 is reserved for the command palette", "blank");
    }

    [Fact]
    public void SameAppConflictsMoveTheComboAfterConfirmation()
    {
        var (definition, counters) = Program();
        using var ui = new ShellTestUi(definition);
        ui.Spawn("Prog");

        OpenBind(ui);
        ui.Press("ctrl+j"); // Other Thing's combo
        ui.Expect("control j is bound to Other Thing. Move it to Do Thing? Yes button alt y");

        ui.Press("enter"); // Yes is the primary
        ui.Expect("Bound Do Thing to control j",
            "All list Do Thing, control d, control j 1 of 2 no filter alt a");
        ui.Press("escape");

        ui.Press("ctrl+j");
        Assert.Equal(1, counters.Thing);
        Assert.Equal(0, counters.Other); // its combo moved away
    }

    [Fact]
    public void DecliningTheConflictKeepsEverything()
    {
        var (definition, counters) = Program();
        using var ui = new ShellTestUi(definition);
        ui.Spawn("Prog");

        OpenBind(ui);
        ui.Press("ctrl+j");
        ui.Press("tab"); // Yes -> No
        ui.Press("enter");

        // Escape all the way out, then check nothing changed.
        ui.Press("escape");
        ui.Press("escape");
        ui.Press("ctrl+j");
        Assert.Equal(1, counters.Other);
        Assert.Equal(0, counters.Thing);
    }

    [Fact]
    public void UnbindAllClearsEveryCombo()
    {
        var (definition, counters) = Program();
        using var ui = new ShellTestUi(definition);
        ui.Spawn("Prog");
        ui.Shell.Bindings.SetOverride(DoThing,
            new[] { KeyCombo.WithCtrl(Key.Char('d')), KeyCombo.Plain(Key.F(6)) });

        OpenBind(ui);
        ui.Press("tab"); // field -> Unbind All
        ui.Press("enter");
        ui.Expect("Unbound Do Thing", "All list Do Thing 1 of 2 no filter alt a");
        ui.Press("escape");

        ui.Press("ctrl+d");
        ui.Press("f6");
        Assert.Equal(0, counters.Thing);
    }

    [Fact]
    public void ResetRestoresTheCodeDefault()
    {
        var (definition, counters) = Program();
        using var ui = new ShellTestUi(definition);
        ui.Spawn("Prog");
        ui.Shell.Bindings.SetOverride(DoThing, new[] { KeyCombo.WithCtrl(Key.Char('g')) });

        OpenBind(ui);
        ui.Press("tab"); // field -> Unbind All
        ui.Press("tab"); // Unbind All -> Reset to Default
        ui.Press("enter");
        ui.Expect("Reset Do Thing to control d", "All list Do Thing, control d 1 of 2 no filter alt a");
        ui.Press("escape");

        ui.Press("ctrl+d");
        Assert.Equal(1, counters.Thing);
    }

    [Fact]
    public void RebindsLandInEveryLiveInstance()
    {
        var (definition, counters) = Program();
        using var ui = new ShellTestUi(definition);
        var first = ui.Spawn("Prog")!;
        var second = ui.Spawn("Prog")!;

        ui.Shell.Bindings.SetOverride(DoThing, new[] { KeyCombo.WithCtrl(Key.Char('g')) });

        // Fires in the active (second) instance…
        ui.Press("ctrl+g");
        Assert.Equal(1, counters.Thing);
        // …and in the first once it is active again.
        ui.Host.Activate(first);
        ui.Press("ctrl+g");
        Assert.Equal(2, counters.Thing);
        // The override replaced the list: the default is gone.
        ui.Press("ctrl+d");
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
            using var fresh = new TestHost();
            var freshShell = new Shell(fresh.Host, new[] { freshDefinition },
                new SettingsService(new SettingsStore(dir)), new FakeOpener());
            freshShell.Spawn("Prog");

            fresh.Press("ctrl+g");
            Assert.Equal(1, freshCounters.Thing);
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }
}
