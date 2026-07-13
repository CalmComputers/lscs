using Lightspeed.Core;
using Srui;

namespace Lightspeed.Files;

/// <summary>
/// The shared file dialogs, all over a <see cref="DirectoryPane"/>:
/// the pane's sub-dialogs (rename, new folder, delete confirm) and the
/// self-contained Open and Save dialogs any program uses. Results
/// arrive through callbacks; Escape means null. Every prompt is a
/// Label preceding the widgets so the opening announcement reads
/// naturally.
/// </summary>
public static class FileDialogs
{
    public static void PushRename(DirectoryPane pane)
    {
        if (pane.SelectedItem is not { } entry)
            return;
        var app = pane.App;
        var dialog = app.OpenDialog();
        _ = new Label(dialog, $"Rename {entry.Name}");
        var name = new EditBox(dialog, "New name") { Text = entry.Name };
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
        _ = new Label(dialog, "New folder");
        var name = new EditBox(dialog, "Name");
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

    /// <summary>Count-aware confirmation. Focus lands on No — a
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
            dialog.Close();
            pane.DeleteMarked(permanent);
        };
        app.SetCancel(no);
        dialog.AnnounceOpened();
    }

    /// <summary>The in-folder search overlay: a live results list over
    /// the pane's current subtree. A subtree outside full coverage is
    /// indexed first — a transient root for the session, announced and
    /// cancelled with the overlay — and the pending query re-runs when
    /// it lands. Picking a result reveals it in the pane — the closing
    /// focus restore then reads the revealed selection, so the reveal
    /// itself needs no words.</summary>
    public static void PushFindInFolder(DirectoryPane pane, CommandBindings? bindings = null)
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
        _ = new Label(dialog, $"Search in {DirectoryPane.DisplayName(directory)}");
        var list = new SearchList(dialog, "", session);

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
            // moves its outcome — and the re-run of whatever the user
            // has typed meanwhile — onto the app thread.
            if (indexing is { IsCompleted: true } done)
            {
                indexing = null;
                switch (done.Result)
                {
                    case IndexOutcome.Indexed or IndexOutcome.AlreadyCovered:
                        app.Announce("Indexed");
                        session.SetQuery(list.Filter);
                        break;
                    case IndexOutcome.Refused:
                        app.Announce(
                            "This folder could not be indexed. See the indexing log.");
                        break;
                }
            }
            if (list.Searching)
                list.PollAndRefresh();
        };
        dialog.Closed += () =>
        {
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

    /// <summary>A folder-pick dialog: a directory pane and a Choose
    /// button delivering the pane's current folder. Escape delivers
    /// null.</summary>
    public static Dialog PushPickFolder(
        SruiApp app, FileIndexService index, string startDirectory, Action<string?> onResult,
        CommandBindings? bindings = null)
    {
        var dialog = app.OpenDialog();
        _ = new Label(dialog, "Choose folder");
        var pane = new DirectoryPane(dialog, index, startDirectory, bindings);
        var choose = new Button(dialog, "Choose this folder");
        var done = false;
        choose.Activated += () =>
        {
            done = true;
            var chosen = pane.CurrentDirectory;
            dialog.Close();
            onResult(chosen);
        };
        app.SetPrimary(choose);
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
    /// delivers its path. Escape delivers null.</summary>
    public static Dialog PushOpenFile(
        SruiApp app, FileIndexService index, string startDirectory, Action<string?> onResult,
        CommandBindings? bindings = null)
    {
        var dialog = app.OpenDialog();
        _ = new Label(dialog, "Open file");
        var pane = new DirectoryPane(dialog, index, startDirectory, bindings);
        var done = false;
        pane.FileActivated += path =>
        {
            done = true;
            dialog.Close();
            onResult(path);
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
    /// an existing file asks first. Escape delivers null.</summary>
    public static Dialog PushSaveFile(
        SruiApp app, FileIndexService index, string startDirectory,
        string suggestedName, Action<string?> onResult,
        CommandBindings? bindings = null)
    {
        var dialog = app.OpenDialog();
        _ = new Label(dialog, "Save file");
        var pane = new DirectoryPane(dialog, index, startDirectory, bindings);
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
            var path = Path.Combine(pane.CurrentDirectory, trimmed);
            void Deliver()
            {
                done = true;
                dialog.Close();
                onResult(path);
            }
            if (File.Exists(path))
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
