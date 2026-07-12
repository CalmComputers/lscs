using Lightspeed.Core;
using Srui;

namespace Lightspeed.Files;

/// <summary>
/// The Open With chooser. For a file: run-it first when the path is
/// itself executable, then internal programs claiming the extension,
/// then the shell's recommended handlers, then the system dialog as
/// the catch-all — with an "always use this" checkbox that writes the
/// router override. For a folder: only the folder-opening programs.
/// The dialog closes before dispatching, so a spawn's app switch never
/// fights the layer pop.
/// </summary>
public static class OpenWithDialog
{
    private sealed class OpenerItem : IListItem
    {
        public required string Label { get; init; }
        public required OpenRoute Route { get; init; }
        public required SavedOpener? Remember { get; init; }

        public string Text => Label;
    }

    public static void Push(SruiApp app, Shell shell, string path, bool isDirectory)
    {
        var extension = Executables.ExtensionOf(path);
        var items = isDirectory ? FolderItems(shell) : FileItems(shell, path, extension);
        var name = DirectoryPane.DisplayName(path);
        if (items.Count == 0)
        {
            app.Announce($"No programs can open {name}");
            return;
        }

        var dialog = app.OpenDialog();
        _ = new Label(dialog, "Open with");
        // Nameless: the "Open with" label carries the identity.
        var list = new ListBox<OpenerItem>(dialog, "", items,
            numbered: true, activateItems: true);
        CheckBox? remember = null;
        if (!isDirectory && extension.Length > 0)
            remember = new CheckBox(dialog, $"Always use for {extension} files");
        var cancel = new Button(dialog, "Cancel");
        cancel.Activated += dialog.Close;
        app.SetCancel(cancel);

        list.Activated += () =>
        {
            if (list.SelectedItem is not { } item)
                return;
            if (remember is { Checked: true } && item.Remember is { } saved)
                shell.Router.SetOverride(extension, saved);
            dialog.Close();
            Dispatch(shell, item.Route, path);
        };
        dialog.AnnounceOpened();
    }

    private static void Dispatch(Shell shell, OpenRoute route, string path)
    {
        switch (route)
        {
            case OpenRoute.Internal(var program):
                shell.Spawn(program, argument: path, SwitchAnnouncement.FocusOnly);
                break;
            case OpenRoute.External(var exe):
                shell.Opener.OpenWithExe(path, exe);
                break;
            case OpenRoute.RunExecutable:
                shell.Opener.OpenWithSystemDefault(path);
                break;
            case OpenRoute.SystemDialog:
                shell.Opener.OpenWithSystemDialog(path);
                break;
        }
    }

    private static List<OpenerItem> FileItems(Shell shell, string path, string extension)
    {
        var items = new List<OpenerItem>();
        if (Executables.IsExecutablePath(path))
            items.Add(new OpenerItem
            {
                Label = "Run this program",
                Route = new OpenRoute.RunExecutable(),
                Remember = new SavedOpener { Kind = OpenerKind.Executable },
            });
        foreach (var program in shell.Definitions)
            if (extension.Length > 0 && program.CanOpen(extension))
                items.Add(new OpenerItem
                {
                    Label = $"{program.Name}, internal",
                    Route = new OpenRoute.Internal(program.Name),
                    Remember = new SavedOpener
                    {
                        Kind = OpenerKind.Internal,
                        Program = program.Name,
                    },
                });
        if (extension.Length > 0)
            foreach (var handler in shell.Opener.EnumerateHandlers(extension))
                items.Add(new OpenerItem
                {
                    Label = handler.Name,
                    Route = new OpenRoute.External(handler.Exe),
                    Remember = new SavedOpener
                    {
                        Kind = OpenerKind.External,
                        Exe = handler.Exe,
                    },
                });
        items.Add(new OpenerItem
        {
            Label = "Choose another app",
            Route = new OpenRoute.SystemDialog(),
            Remember = null,
        });
        return items;
    }

    private static List<OpenerItem> FolderItems(Shell shell) => shell.Definitions
        .Where(program => program.OpensFolders)
        .Select(program => new OpenerItem
        {
            Label = $"{program.Name}, internal",
            Route = (OpenRoute)new OpenRoute.Internal(program.Name),
            Remember = null,
        })
        .ToList();
}
