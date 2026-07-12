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
    /// Enter runs the selection.</summary>
    private sealed class PaletteList : FilterListBox<CommandItem>
    {
        public PaletteList(IWidgetContainer parent, IReadOnlyList<CommandItem> items)
            : base(parent, "", items)
        {
        }

        protected override bool OnInput(in InputEvent input)
        {
            if (input.Kind == InputKind.Activate && SelectedItem is not null)
            {
                PostActivated();
                return true;
            }
            return base.OnInput(input);
        }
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
        dialog.AnnounceOpened();
    }
}
