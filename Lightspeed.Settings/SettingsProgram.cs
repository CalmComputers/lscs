using Lightspeed.Core;
using Lightspeed.Files;
using Srui;

namespace Lightspeed.Settings;

/// <summary>
/// Settings — a sections list whose pages open as dialogs, so Escape
/// always walks back out. Two sections today: the indexed-folder list
/// (the intent behind filesystem search) and the indexing log (what
/// the index did and why). Future settings domains slot in as new
/// sections without changing the navigation.
/// </summary>
public static class SettingsProgram
{
    public static ProgramDefinition Create(IndexSubscriptions subscriptions, IndexLog log) => new()
    {
        Name = "Settings",
        SingleInstance = true,
        Build = context => Build(
            context.App,
            new FileDialogs(context.App, subscriptions.Index, context.Shell.Bindings),
            subscriptions, log),
    };

    private static void Build(
        SruiApp app, FileDialogs dialogs, IndexSubscriptions subscriptions, IndexLog log)
    {
        var sections = new ListBox(
            app, "Sections",
            new[] { "Indexed folders", "Indexing log" },
            activateItems: true);
        sections.Activated += () =>
        {
            switch (sections.SelectedIndex)
            {
                case 0:
                    PushFolders(app, dialogs, subscriptions);
                    break;
                case 1:
                    PushLog(app, log);
                    break;
            }
        };
    }

    /// <summary>The indexed-folder list: what filesystem search covers.
    /// Add queues a walk (its outcome speaks through the index's
    /// announcements); Remove honors coverage — an entry inside a
    /// broader one is list-only either way.</summary>
    private static void PushFolders(
        SruiApp app, FileDialogs dialogs, IndexSubscriptions subscriptions)
    {
        var dialog = app.OpenDialog();
        _ = new Label(dialog, "Indexed folders");
        var list = new ListBox(dialog, "Folders", subscriptions.Folders);
        var add = new Button(dialog, "Add folder");
        var remove = new Button(dialog, "Remove folder");

        void Refresh() => list.SetItems(subscriptions.Folders);
        subscriptions.Changed += Refresh;
        // The pump reaps finished walks (a refused add un-lists
        // itself) while the page is open to see it happen.
        var ticker = app.StartTicker(200);
        ticker.Tick += subscriptions.Pump;
        dialog.Closed += () =>
        {
            subscriptions.Changed -= Refresh;
            ticker.Stop();
        };

        add.Activated += () => PushAddFolder(app, dialogs, subscriptions);
        remove.Activated += () =>
        {
            if (list.SelectedItem is not { } selected)
            {
                app.Announce("Nothing to remove");
                return;
            }
            app.Announce(subscriptions.Remove(selected.Text) switch
            {
                SubscriptionChange.Removed => $"Removed {selected.Text}",
                _ => $"{selected.Text} is not listed",
            });
        };

        list.Focus();
        dialog.AnnounceOpened();
    }

    private static void PushAddFolder(
        SruiApp app, FileDialogs dialogs, IndexSubscriptions subscriptions)
    {
        var dialog = app.OpenDialog();
        _ = new Label(dialog, "Add folder to index");
        var path = new EditBox(dialog, "Folder path");
        var browse = new Button(dialog, "Browse");
        var ok = new Button(dialog, "Add");

        browse.Activated += () => dialogs.PushPickFolder(
            StartDirectory(path.Text),
            chosen =>
            {
                if (chosen is not null)
                    path.Text = chosen;
            });

        ok.Activated += () =>
        {
            switch (subscriptions.Add(path.Text))
            {
                case SubscriptionChange.Added:
                    dialog.Close();
                    app.Announce($"Added {path.Text}");
                    break;
                case SubscriptionChange.AlreadyListed:
                    app.Announce("Already listed");
                    break;
                default:
                    app.Announce("Not a valid folder path");
                    break;
            }
        };

        app.SetPrimary(ok);
        path.Focus();
        dialog.AnnounceOpened();
    }

    private static string StartDirectory(string typed)
    {
        if (typed.Length > 0 && Directory.Exists(typed))
            return typed;
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return documents.Length > 0 && Directory.Exists(documents) ? documents : @"C:\";
    }

    /// <summary>The indexing log, newest first — a read-only snapshot
    /// of the log file at open.</summary>
    private static void PushLog(SruiApp app, IndexLog log)
    {
        var dialog = app.OpenDialog();
        _ = new Label(dialog, "Indexing log");
        var lines = log.Read();
        var list = new ListBox(
            dialog, "Log",
            lines.Count > 0 ? lines : new[] { "The log is empty" });
        list.Focus();
        dialog.AnnounceOpened();
    }
}
