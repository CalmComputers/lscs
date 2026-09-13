using Lightspeed.Core;
using Srui;

namespace Lightspeed.Files;

/// <summary>
/// The Open With chooser. For a file: run-it first when the path is
/// itself executable, then internal programs claiming the extension,
/// then the shell's recommended handlers, then the system dialog as
/// the catch-all - with two "always use" checkboxes, for this file
/// and for its extension, that write the router overrides. For a
/// folder: only the folder-opening programs.
/// The dialog closes before dispatching, so a spawn's app switch never
/// fights the layer pop.
/// </summary>
public static partial class OpenWithDialog
{
    private sealed partial class OpenerItem : Element
    {
        public required string Label { get; init; }
        public required OpenRoute Route { get; init; }
        public required SavedOpener? Remember { get; init; }

        [Field] public string Value => Label;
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
        // No title and a nameless list: the user asked for the chooser,
        // and the first opener is the whole prompt.
        var list = new ListBox<OpenerItem>(dialog, "", items,
            numbered: true, activateItems: true);
        CheckBox? rememberFile = null;
        CheckBox? remember = null;
        if (!isDirectory)
        {
            rememberFile = new CheckBox(dialog, "Always use for this file");
            if (extension.Length > 0)
                remember = new CheckBox(dialog, $"Always use for {extension} files");
        }
        var cancel = new Button(dialog, "Cancel");
        cancel.Activated += dialog.Close;
        app.SetCancel(cancel);

        list.Activated += () =>
        {
            if (list.SelectedItem is not { } item)
                return;
            if (item.Remember is { } saved)
            {
                if (rememberFile is { Checked: true })
                    shell.Router.SetFileOverride(path, saved);
                if (remember is { Checked: true })
                    shell.Router.SetOverride(extension, saved);
            }
            // A pick here is an open like any other; Shell.OpenPath is
            // bypassed, so record the recency it would have.
            shell.Recency.Touch(path, isDirectory);
            Dispatch(shell, item.Route, path);
            dialog.Close();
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
                if (!shell.Opener.OpenWithExe(path, exe))
                    shell.Active?.App.Announce(
                        $"Could not start {Path.GetFileNameWithoutExtension(exe)}");
                break;
            case OpenRoute.Handler(var id):
                if (!shell.Opener.OpenWithHandler(path, id))
                    shell.Active?.App.Announce(
                        $"Could not open {Path.GetFileName(path)}");
                break;
            case OpenRoute.RunExecutable:
                if (!shell.Opener.OpenWithSystemDefault(path))
                    shell.Active?.App.Announce($"Could not run {Path.GetFileName(path)}");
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
                    Route = handler.IsApplication
                        ? new OpenRoute.Handler(handler.Exe)
                        : new OpenRoute.External(handler.Exe),
                    Remember = new SavedOpener
                    {
                        Kind = handler.IsApplication
                            ? OpenerKind.Handler
                            : OpenerKind.External,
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
