using Srui;

namespace Lightspeed.Core;

/// <summary>
/// The command palette: one filter-list dialog over what the user can
/// do right now — the focused widget's commands (if it carries any)
/// and the active app's commands. Ownership is the visibility rule: a
/// dialog covering a widget hides that widget's commands with it,
/// while app commands show through any layer. Lines read "name,
/// binding, description"; disabled commands stay listed as
/// unavailable and refuse activation. Opens on a clean Alt tap or the
/// shell's palette combo.
/// </summary>
public static class CommandPalette
{
    private sealed class CommandItem : IListItem
    {
        public required Command Command { get; init; }

        public string Text
        {
            get
            {
                var text = Command.Name;
                if (Command.Binding is { } binding)
                    text += $", {binding.DisplayName()}";
                if (Command.Description is { } description)
                    text += $", {description}";
                if (!Command.IsEnabled)
                    text += ", unavailable";
                return text;
            }
        }
    }

    /// <summary>Typing filters (the default fuzzy match over the line);
    /// Enter runs the selection; Ctrl+Space rebinds it.</summary>
    private sealed class PaletteList : FilterListBox<CommandItem>
    {
        public event Action? BindRequested;

        public PaletteList(IWidgetContainer parent, IReadOnlyList<CommandItem> items)
            : base(parent, "", items)
        {
            Description = "control space rebinds";
        }

        protected override bool OnInput(in InputEvent input)
        {
            if (input.Kind == InputKind.Activate && SelectedItem is not null)
            {
                PostActivated();
                return true;
            }
            if (input.Is(KeyCombo.WithCtrl(Key.Space)) && SelectedItem is not null)
            {
                Post(() => BindRequested?.Invoke());
                return true;
            }
            return base.OnInput(input);
        }

        public override bool ReservesKey(KeyCombo combo) =>
            combo == KeyCombo.WithCtrl(Key.Space) || base.ReservesKey(combo);
    }

    public static void Push(Shell shell)
    {
        if (shell.Active is not { } active)
            return;
        var app = active.App;

        var items = new List<CommandItem>();
        if (app.FocusedWidget is ICommandOwner owner)
            items.AddRange(owner.Commands.Commands
                .Select(command => new CommandItem { Command = command }));
        if (shell.AppCommandsOf(active) is { } appCommands)
            items.AddRange(appCommands.Commands
                .Select(command => new CommandItem { Command = command }));
        if (items.Count == 0)
        {
            app.Announce("No commands here");
            return;
        }

        var dialog = app.OpenDialog();
        _ = new Label(dialog, "Commands");
        var list = new PaletteList(dialog, items);
        list.Activated += () =>
        {
            if (list.SelectedItem is not { } item)
                return;
            if (!item.Command.IsEnabled)
            {
                app.Announce($"{item.Command.Name} is unavailable");
                return;
            }
            // Close first: the command may push its own dialog or
            // switch apps, and the palette must not be under it.
            dialog.Close();
            item.Command.Execute();
        };
        list.BindRequested += () =>
        {
            if (list.SelectedItem is { } item)
                PushBindDialog(shell, app, item.Command,
                    items.Select(i => i.Command).ToList());
        };
        dialog.AnnounceOpened();
    }

    /// <summary>
    /// The bind dialog: press a combo to bind it, press the current
    /// binding to unbind (the Rust toggle), with reserved combos
    /// refused aloud and a conflicting command's combo moved after a
    /// spoken confirmation. Buttons cover the rest: explicit unbind,
    /// and reset to the code default. Changes land everywhere at once
    /// and persist immediately.
    /// </summary>
    private static void PushBindDialog(
        Shell shell, SruiApp app, Command command, IReadOnlyList<Command> pool)
    {
        var dialog = app.OpenDialog();
        var current = command.Binding is { } bound
            ? $"Currently {bound.DisplayName()}."
            : "Currently unbound.";
        _ = new Label(dialog, $"Bind {command.Name}. {current}");
        var field = new ShortcutField(dialog, "New shortcut") { Echo = false };

        void Finish(string announcement)
        {
            dialog.Close();
            app.Announce(announcement);
        }

        field.Changed += () =>
        {
            if (field.Combo is not { } captured)
                return;
            if (captured == command.Binding)
            {
                shell.Bindings.SetOverride(command.Name, null);
                Finish($"Unbound {command.Name}");
                return;
            }
            if (shell.ReservedReasonFor(app, captured) is { } reason)
            {
                app.Announce($"{captured.DisplayName()} is {reason}");
                field.Combo = null;
                return;
            }
            void Bind()
            {
                shell.Bindings.SetOverride(command.Name, captured);
                Finish($"Bound {command.Name} to {captured.DisplayName()}");
            }
            var conflict = pool.FirstOrDefault(other =>
                !ReferenceEquals(other, command) && other.BindsCombo(captured));
            if (conflict is null)
            {
                Bind();
                return;
            }
            app.Confirm(
                $"{captured.DisplayName()} is bound to {conflict.Name}. Move it to {command.Name}?",
                onYes: () =>
                {
                    shell.Bindings.SetOverride(conflict.Name, null);
                    Bind();
                },
                onNo: () => field.Combo = null);
        };

        var unbind = new Button(dialog, "Unbind") { Disabled = command.Binding is null };
        unbind.Activated += () =>
        {
            shell.Bindings.SetOverride(command.Name, null);
            Finish($"Unbound {command.Name}");
        };
        var reset = new Button(dialog, "Reset to Default")
        {
            Disabled = !shell.Bindings.HasOverride(command.Name),
        };
        reset.Activated += () =>
        {
            shell.Bindings.RemoveOverride(command.Name);
            Finish(command.DefaultBinding is { } fallback
                ? $"Reset {command.Name} to {fallback.DisplayName()}"
                : $"Reset {command.Name}, unbound by default");
        };
        dialog.AnnounceOpened();
    }
}
