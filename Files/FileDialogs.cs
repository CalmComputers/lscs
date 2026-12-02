using System.Globalization;
using Lightspeed.Core;
using Srui;

namespace Lightspeed.Files;

/// <summary>One line of the properties dialog: "Size: 1.2 MB". A
/// line is replaced, never edited, so a size that lands later is
/// heard as a landed item when the cursor is on it and not at all
/// when it is elsewhere.</summary>
public sealed partial class PropertyLine : Element
{
    public PropertyLine(string label, string text)
    {
        Label = label;
        Text = text;
    }

    public string Label { get; }
    public string Text { get; }

    [Field] public string Value => $"{Label}: {Text}";
}

/// <summary>
/// The shared file dialogs, all over a <see cref="DirectoryPane"/>.
/// An instance carries a program's app, index, and bindings so the
/// self-contained Open, Save, and folder-pick dialogs take only
/// per-call arguments; the pane's sub-dialogs (rename, new folder,
/// delete confirm, in-folder search) are static over the pane, which
/// already carries the same services. Results arrive through
/// callbacks; Escape means null. Every prompt is a Label preceding
/// the widgets so the opening announcement reads naturally.
/// </summary>
public sealed class FileDialogs
{
    private readonly SruiApp _app;
    private readonly FileIndexService _index;
    private readonly CommandBindings? _bindings;

    public FileDialogs(SruiApp app, FileIndexService index, CommandBindings? bindings = null)
    {
        _app = app;
        _index = index;
        _bindings = bindings;
    }

    /// <summary>The folder a dialog or pane opens in: the first
    /// candidate naming an existing directory, else the C: root. The
    /// usual ladder is the folder of the file in hand, the program's
    /// remembered last folder, then a known folder such as
    /// <see cref="Documents"/>. Null and empty candidates are skipped,
    /// so <c>Path.GetDirectoryName</c> of a null path is a fine
    /// argument. A remote candidate is taken at its word: asking would
    /// be a network call, <c>Directory.Exists</c> says no to every
    /// remote path - which sent a remote folder opened from anywhere
    /// to Documents - and a pane that cannot list where it starts says
    /// so itself. A dialog that stays local falls back from it
    /// (<see cref="NewPane"/>).</summary>
    public static string StartFolder(params string?[] candidates)
    {
        foreach (var candidate in candidates)
            if (candidate is { Length: > 0 }
                && (!Drives.IsLocal(candidate) || Directory.Exists(candidate)))
                return candidate;
        return @"C:\";
    }

    /// <summary>The user's Documents folder, or empty when Windows
    /// has none.</summary>
    public static string Documents =>
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    /// <summary>The user's Music folder, or empty when Windows has
    /// none.</summary>
    public static string Music =>
        Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);

    /// <summary>A dialog's pane. A dialog's answer is a path string,
    /// and most callers hand it to ordinary file APIs, where a remote
    /// path names nothing; so a dialog stays on local drives unless
    /// its caller says it takes drive paths - reads through Transfers,
    /// writes through the drive. A remote start folder in a local
    /// dialog falls back as a missing one does.</summary>
    private DirectoryPane NewPane(IWidgetContainer parent, string startDirectory, bool allowRemote)
    {
        if (!allowRemote && !Drives.IsLocal(startDirectory))
            startDirectory = StartFolder(Documents);
        return new DirectoryPane(parent, _index, startDirectory, _bindings)
        {
            LocalOnly = !allowRemote,
        };
    }

    public static void PushRename(DirectoryPane pane)
    {
        if (pane.SelectedItem is not { } entry)
            return;
        var app = pane.App;
        // No title and no field label: the user asked to rename, and
        // the selected name in the box is the whole prompt.
        var dialog = app.OpenDialog();
        var name = new EditBox(dialog, "") { Text = entry.Name };
        // A file's name is selected up to its extension, which stays
        // unselected to its right, so typing replaces the name and
        // keeps the type; a folder's name, and a file's with nothing
        // before its last dot or no dot at all, is selected whole.
        var stem = entry.IsDirectory ? 0 : entry.Name.LastIndexOf('.');
        if (stem > 0)
        {
            name.SelectAllOnFocus = false;
            name.Selection = (0, stem);
        }
        else
            name.SelectAll();
        var ok = new Button(dialog, "Rename");
        ok.Activated += () =>
        {
            if (pane.TryRename(name.Text, out var error))
                dialog.Close();
            else
                app.Announce(error);
        };
        app.SetPrimary(ok);
        name.Focus();
        dialog.AnnounceOpened();
    }

    public static void PushNewFolder(DirectoryPane pane)
    {
        var app = pane.App;
        var dialog = app.OpenDialog();
        var name = new EditBox(dialog, "");
        var ok = new Button(dialog, "Create");
        ok.Activated += () =>
        {
            if (pane.TryCreateFolder(name.Text, out var error))
                dialog.Close();
            else
                app.Announce(error);
        };
        app.SetPrimary(ok);
        name.Focus();
        dialog.AnnounceOpened();
    }

    /// <summary>Count-aware confirmation. Focus lands on No - a
    /// destructive default must never be the accept.</summary>
    public static void PushDeleteConfirm(DirectoryPane pane, bool permanent)
    {
        var paths = pane.MarkedPaths();
        if (paths.Count == 0)
        {
            pane.App.Announce("Nothing to delete");
            return;
        }
        var what = paths.Count == 1
            ? Path.GetFileName(Path.TrimEndingDirectorySeparator(paths[0]))
            : $"{paths.Count} items";
        var question = permanent
            ? $"Permanently delete {what}? This cannot be undone."
            : $"Delete {what}?";
        var app = pane.App;
        var dialog = app.OpenDialog();
        _ = new Label(dialog, question);
        var no = new Button(dialog, "No");
        var yes = new Button(dialog, "Yes");
        no.Activated += dialog.Close;
        yes.Activated += () =>
        {
            // Delete before closing: the close's focus restore then
            // speaks where the selection landed in the refreshed
            // listing, not the item that is gone.
            pane.DeleteMarked(permanent);
            dialog.Close();
        };
        app.SetCancel(no);
        dialog.AnnounceOpened();
    }

    /// <summary>The properties of the selected entry: name, size, last
    /// modified, created, type, one line each. The list has no name -
    /// the first line is the name - and the one button, OK, is both
    /// primary and cancel, so Enter and Escape both close. A folder's
    /// size comes from the index when it knows the folder to the
    /// leaves; otherwise it is walked on a worker, its line reads
    /// "calculating" and is replaced when the walk lands, and closing
    /// the dialog cancels it.</summary>
    public static void PushProperties(DirectoryPane pane)
    {
        if (pane.SelectedItem is not { } entry)
            return;
        var app = pane.App;
        var path = pane.FullPathOf(entry);
        DriveEntry? stat;
        try
        {
            stat = pane.Drives.Stat(path);
        }
        catch (DriveException e)
        {
            app.Announce(e.Message);
            return;
        }
        if (stat is null)
        {
            app.Announce($"{entry.Name} is no longer there");
            return;
        }

        // A folder the index knows to the leaves (under a full root,
        // its figures kept true by the watcher) is summed in memory;
        // any other is walked.
        var totals = stat.IsDirectory ? pane.Index.SubtreeTotals(path) : null;
        var dialog = app.OpenDialog();
        var list = new ListBox<PropertyLine>(dialog, "", new[]
        {
            new PropertyLine("Name", entry.Name),
            new PropertyLine("Size", stat.IsDirectory
                ? totals is { } known ? FormatContents(known) : "calculating"
                : stat.Size is { } size ? FormatSize(size) : "unknown"),
            new PropertyLine("Last modified", FormatTime(stat.Modified)),
            new PropertyLine("Created", FormatTime(stat.Created)),
            new PropertyLine("Type", stat.IsDirectory ? "Folder" : TypeName(entry.Name)),
        });
        var ok = new Button(dialog, "OK");
        ok.Activated += dialog.Close;
        app.SetPrimary(ok);
        app.SetCancel(ok);

        if (stat.IsDirectory && totals is null)
        {
            var cancel = new CancellationTokenSource();
            var drive = pane.Drives.Of(path);
            // A dedicated thread, as transfers get: a big tree is a
            // long walk, and the pool is everyone's.
            var walk = Task.Factory.StartNew(() => FolderContents(drive, path, cancel.Token),
                cancel.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            var ticker = app.StartTicker(100);
            ticker.Tick += () =>
            {
                if (!walk.IsCompleted)
                    return;
                ticker.Stop();
                list.SetItem(1, new PropertyLine("Size", walk.IsCompletedSuccessfully
                    ? FormatContents(walk.Result)
                    : "unknown"));
            };
            dialog.Closed += () =>
            {
                ticker.Stop();
                cancel.Cancel();
            };
        }

        list.Focus();
        dialog.AnnounceOpened();
    }

    private static string TypeName(string name)
    {
        var extension = Executables.ExtensionOf(name);
        if (extension.Length == 0)
            return "File";
        // The shell names an unclaimed extension "ZZQ File" itself;
        // the fallback is for a query that fails outright.
        return ShellFileOps.FriendlyTypeName(extension) ?? $"{extension.ToUpperInvariant()} File";
    }

    /// <summary>"1.2 MB (1,258,291 bytes)": the round figure to hear,
    /// the exact one when it matters.</summary>
    internal static string FormatSize(long bytes)
    {
        if (bytes < 1024)
            return bytes == 1 ? "1 byte" : $"{bytes} bytes";
        string[] units = { "KB", "MB", "GB", "TB" };
        double value = bytes;
        var unit = -1;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return $"{value.ToString("0.#", CultureInfo.InvariantCulture)} {units[unit]} "
            + $"({bytes.ToString("N0", CultureInfo.InvariantCulture)} bytes)";
    }

    private static string FormatTime(DateTime? utc) => utc is { } time
        ? time.ToLocalTime().ToString("d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture)
        : "unknown";

    private static string FormatContents((long Bytes, int Files, int Folders) contents)
    {
        var (bytes, files, folders) = contents;
        return $"{FormatSize(bytes)}, {files} {(files == 1 ? "file" : "files")}, "
            + $"{folders} {(folders == 1 ? "folder" : "folders")}";
    }

    /// <summary>The bytes, files and folders under a folder. Local
    /// walks skip junctions and links, so a loop cannot run forever,
    /// and count what they cannot read as absent; a remote walk lists
    /// folder by folder through the drive.</summary>
    private static (long Bytes, int Files, int Folders) FolderContents(
        IDrive drive, string path, CancellationToken token)
    {
        long bytes = 0;
        int files = 0, folders = 0;
        if (drive.IsLocal)
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            };
            foreach (var info in new DirectoryInfo(path).EnumerateFileSystemInfos("*", options))
            {
                token.ThrowIfCancellationRequested();
                if ((info.Attributes & FileAttributes.Directory) != 0)
                    folders++;
                else
                {
                    files++;
                    bytes += ((FileInfo)info).Length;
                }
            }
            return (bytes, files, folders);
        }
        var pending = new Stack<string>();
        pending.Push(path);
        while (pending.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var directory = pending.Pop();
            IReadOnlyList<DriveEntry> listed;
            try
            {
                listed = drive.List(directory, token);
            }
            catch (Exception e) when (e is DriveException or IOException)
            {
                continue;
            }
            foreach (var child in listed)
            {
                if (child.IsDirectory)
                {
                    folders++;
                    pending.Push(Drives.Combine(directory, child.Name));
                }
                else
                {
                    files++;
                    bytes += child.Size ?? 0;
                }
            }
        }
        return (bytes, files, folders);
    }

    /// <summary>The drive picker: the registry's drives - ready local
    /// drives with their volume labels, then the remotes - with the
    /// pane's current drive preselected. Enter jumps to the chosen
    /// root - the closing focus restore then reads the pane's new
    /// listing. An unreadable drive speaks its refusal and keeps the
    /// picker open for another choice.</summary>
    public static void PushGoToDrive(DirectoryPane pane)
    {
        var app = pane.App;
        var registry = pane.Drives;
        IReadOnlyList<IDrive> Listed() => pane.LocalOnly
            ? registry.All.Where(d => d.IsLocal).ToList()
            : registry.All;
        var drives = Listed();
        var dialog = app.OpenDialog();
        var list = new ListBox(dialog, "", drives.Select(d => d.Label).ToArray());
        var current = drives.ToList().FindIndex(d => pane.CurrentDirectory.StartsWith(
            Path.TrimEndingDirectorySeparator(d.Root), StringComparison.OrdinalIgnoreCase));
        if (current > 0)
            list.SelectedIndex = current;
        var go = new Button(dialog, "Go");
        // Add, Edit, Remove sit after Go, so the common path is
        // unchanged: Enter goes. Edit and Remove are for remotes only
        // and hide on a local drive.
        var add = new Button(dialog, "Add a drive");
        var edit = new Button(dialog, "Edit");
        var remove = new Button(dialog, "Remove");
        add.AddShortcut(KeyCombo.WithAlt(Key.Char('a')), ShortcutAction.Activate);
        edit.AddShortcut(KeyCombo.WithAlt(Key.Char('e')), ShortcutAction.Activate);
        remove.AddShortcut(KeyCombo.WithAlt(Key.Char('r')), ShortcutAction.Activate);

        IDrive? Selected() => list.SelectedIndex >= 0 && list.SelectedIndex < drives.Count
            ? drives[list.SelectedIndex]
            : null;

        void Refresh(string? select)
        {
            drives = Listed();
            list.SetItems(drives.Select(d => d.Label).ToList());
            var index = select is null ? -1 : drives.ToList().FindIndex(d => d.Name == select);
            if (index >= 0)
                list.SelectedIndex = index;
            var remote = Selected() is { IsLocal: false };
            edit.Hidden = !remote;
            remove.Hidden = !remote;
        }

        go.Activated += () =>
        {
            if (Selected() is { } drive && pane.NavigateTo(drive.Root))
                dialog.Close();
        };
        add.Activated += () => DriveDialogs.PushAdd(app, registry, added => Refresh(added.Name));
        edit.Activated += () =>
        {
            if (Selected() is { IsLocal: false } drive)
                DriveDialogs.PushEdit(app, registry, drive);
        };
        remove.Activated += () =>
        {
            if (Selected() is { IsLocal: false } drive)
                DriveDialogs.PushRemove(app, registry, drive, () => Refresh(null));
        };
        list.Changed += () =>
        {
            var remote = Selected() is { IsLocal: false };
            edit.Hidden = !remote;
            remove.Hidden = !remote;
        };
        edit.Hidden = Selected() is not { IsLocal: false };
        remove.Hidden = edit.Hidden;
        // Adding a drive the picker would then not list is no use.
        add.Hidden = pane.LocalOnly;

        app.SetPrimary(go);
        list.Focus();
        dialog.AnnounceOpened();
    }

    /// <summary>The in-folder search overlay: a live results list over
    /// the pane's current subtree. A subtree outside full coverage is
    /// indexed first - a transient root for the session, announced and
    /// cancelled with the overlay - and the pending query re-runs when
    /// it lands. Picking a result reveals it in the pane - the closing
    /// focus restore then reads the revealed selection, so the reveal
    /// itself needs no words.</summary>
    public static void PushFindInFolder(DirectoryPane pane)
    {
        var app = pane.App;
        var index = pane.Index;
        var directory = pane.CurrentDirectory;
        var session = new SearchSession(
            Array.Empty<ISearchProvider>(),
            new IStreamingSearchProvider[]
            {
                new FilesystemSearchProvider(index, underDirectory: directory),
            });
        session.Warning += app.Announce;

        var dialog = app.OpenDialog();
        var list = new FindList(dialog, session, pane.FindCommands);
        // The pane's owner hears what is under the cursor here, as it
        // changes: on the move, and on the ticker for a result that
        // lands under a cursor that did not move.
        string? under = null;
        pane.FindMoved(open: true, null);
        void Follow()
        {
            var now = list.SelectedResult?.Action is SearchAction.OpenPath(var path) ? path : null;
            if (now == under)
                return;
            under = now;
            pane.FindMoved(open: true, now);
        }
        list.Changed += Follow;

        CancellationTokenSource? cancelIndexing = null;
        Task<IndexOutcome>? indexing = null;
        if (!index.IsCovered(directory))
        {
            cancelIndexing = new CancellationTokenSource();
            indexing = index.EnsureIndexed(directory, announce: false, cancelIndexing.Token);
            app.Announce($"Indexing {DirectoryPane.DisplayName(directory)}");
        }

        var ticker = app.StartTicker(100);
        ticker.Tick += () =>
        {
            // The walk completes on the builder thread; the ticker
            // moves its outcome - and the re-run of whatever the user
            // has typed meanwhile - onto the app thread.
            if (indexing is { IsCompleted: true } done)
            {
                indexing = null;
                switch (done.Result)
                {
                    case IndexOutcome.Indexed or IndexOutcome.AlreadyCovered:
                        app.Announce("Indexed");
                        list.Requery();
                        break;
                    case IndexOutcome.Refused:
                        app.Announce(
                            "This folder could not be indexed. See the indexing log.");
                        break;
                }
            }
            if (list.Searching)
                list.PollAndRefresh();
            Follow();
        };
        dialog.Closed += () =>
        {
            pane.FindMoved(open: false, null);
            cancelIndexing?.Cancel();
            cancelIndexing?.Dispose();
            ticker.Stop();
            session.Dispose();
        };

        list.Activated += () =>
        {
            if (list.SelectedResult is not { } result
                || result.Action is not SearchAction.OpenPath(var path))
                return;
            // Reveal first, close second: the close's focus-restore
            // announcement reads the freshly revealed selection.
            if (pane.RevealPath(path))
                dialog.Close();
            else
                app.Announce($"Could not reveal {Path.GetFileName(path)}");
        };
        dialog.AnnounceOpened();
    }

    /// <summary>Find's list, which takes the pane's
    /// <see cref="DirectoryPane.FindCommands"/> before its own keys.</summary>
    private sealed class FindList(IWidgetContainer parent, SearchSession session, CommandSet commands)
        : SearchList(parent, "", session)
    {
        protected override bool OnInput(in InputEvent input) =>
            commands.TryHandle(input) || base.OnInput(input);

        public override bool ReservesKey(KeyCombo combo) =>
            commands.Reserves(combo) || base.ReservesKey(combo);
    }

    /// <summary>A folder-pick dialog: a directory pane, a button named
    /// for the pane's current folder ("Choose Music", Alt+O for outer)
    /// delivering that one, and a second button named for the folder
    /// under the cursor ("Choose Jazz", Alt+I for inner) delivering
    /// that one - present only while the cursor is on a folder, and
    /// last in the ring so its coming and going moves nothing else.
    /// Both names follow the pane. Enter on a folder delivers it too;
    /// Right enters it. Escape delivers null. Local drives only
    /// unless <paramref name="allowRemote"/>: see <see cref="NewPane"/>.</summary>
    public Dialog PushPickFolder(
        string startDirectory, Action<string?> onResult, bool allowRemote = false)
    {
        var app = _app;
        var dialog = app.OpenDialog();
        var pane = NewPane(dialog, startDirectory, allowRemote);
        var chooseHere = new Button(dialog, "");
        var chooseSelected = new Button(dialog, "");
        // Fixed letters rather than the dialog-mnemonic first letter
        // of the name: the names change with every move, and both
        // start with "Choose". Outer and inner. A hidden widget's
        // shortcut is inert, so Alt+I on a file does nothing.
        chooseHere.AddShortcut(KeyCombo.WithAlt(Key.Char('o')), ShortcutAction.Activate);
        chooseSelected.AddShortcut(KeyCombo.WithAlt(Key.Char('i')), ShortcutAction.Activate);
        var done = false;
        void Deliver(string folder)
        {
            done = true;
            // Deliver, then close: the restore reads what the pick
            // changed, and a dialog the delivery opens defers the
            // close (the cascade).
            onResult(folder);
            dialog.Close();
        }
        chooseHere.Activated += () => Deliver(pane.CurrentDirectory);
        chooseSelected.Activated += () =>
        {
            if (pane.SelectedItem is { IsDirectory: true } entry)
                Deliver(pane.FullPathOf(entry));
        };
        pane.FolderActivated += Deliver;

        void Refresh()
        {
            chooseHere.Name = $"Choose {DirectoryPane.DisplayName(pane.CurrentDirectory)}";
            if (pane.SelectedItem is { IsDirectory: true } entry)
            {
                chooseSelected.Name = $"Choose {entry.Name}";
                chooseSelected.Hidden = false;
            }
            else
                chooseSelected.Hidden = true;
        }
        pane.Changed += Refresh;
        pane.DirectoryChanged += _ => Refresh();
        Refresh();

        app.SetPrimary(chooseHere);
        pane.Focus();
        dialog.Dismissed += () =>
        {
            if (!done)
                onResult(null);
        };
        dialog.AnnounceOpened();
        return dialog;
    }

    /// <summary>A file-open dialog: a directory pane; Enter on a file
    /// delivers its path. Escape delivers null. Local drives only
    /// unless <paramref name="allowRemote"/>: see <see cref="NewPane"/>.
    /// <paramref name="configure"/> is handed the pane before the dialog
    /// is announced, for a caller that follows the cursor
    /// (<see cref="Widget.Changed"/>, <see cref="DirectoryPane.DirectoryChanged"/>)
    /// or adds commands of its own to the pane's - a synth previewing
    /// the preset under the cursor, with keys for how loud.</summary>
    public Dialog PushOpenFile(
        string startDirectory, Action<string?> onResult, bool allowRemote = false,
        Action<DirectoryPane>? configure = null)
    {
        var dialog = _app.OpenDialog();
        var pane = NewPane(dialog, startDirectory, allowRemote);
        pane.EnterOnFolder = FolderActivation.Descend;
        configure?.Invoke(pane);
        var done = false;
        pane.FileActivated += path =>
        {
            done = true;
            onResult(path);
            dialog.Close();
        };
        dialog.Dismissed += () =>
        {
            if (!done)
                onResult(null);
        };
        dialog.AnnounceOpened();
        return dialog;
    }

    /// <summary>A file-save dialog: a directory pane, a name field, and
    /// Save. Activating an existing file prefills the name; saving over
    /// an existing file asks first. Escape delivers null. Local drives
    /// only unless <paramref name="allowRemote"/>: see
    /// <see cref="NewPane"/>.</summary>
    public Dialog PushSaveFile(
        string startDirectory, string suggestedName, Action<string?> onResult,
        bool allowRemote = false)
    {
        var app = _app;
        var dialog = app.OpenDialog();
        var pane = NewPane(dialog, startDirectory, allowRemote);
        pane.EnterOnFolder = FolderActivation.Descend;
        var name = new EditBox(dialog, "File name") { Text = suggestedName };
        var save = new Button(dialog, "Save");
        var done = false;

        pane.FileActivated += path => name.Text = Path.GetFileName(path);

        void Commit()
        {
            var trimmed = name.Text.Trim();
            if (trimmed.Length == 0)
            {
                app.Announce("The file name is empty");
                return;
            }
            var path = Drives.Combine(pane.CurrentDirectory, trimmed);
            void Deliver()
            {
                done = true;
                onResult(path);
                dialog.Close();
            }
            bool exists;
            try
            {
                exists = pane.Drives.Stat(path) is { IsDirectory: false };
            }
            catch (DriveException e)
            {
                app.Announce(e.Message);
                return;
            }
            if (exists)
                app.Confirm($"{trimmed} already exists. Overwrite?", Deliver);
            else
                Deliver();
        }

        save.Activated += Commit;
        app.SetPrimary(save);
        dialog.Dismissed += () =>
        {
            if (!done)
                onResult(null);
        };
        dialog.AnnounceOpened();
        return dialog;
    }
}
