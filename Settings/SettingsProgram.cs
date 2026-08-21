using Lightspeed.Core;
using Lightspeed.Files;
using Srui;

[assembly: ProgramAssembly(typeof(Lightspeed.Settings.SettingsEntry))]

namespace Lightspeed.Settings;

/// <summary>
/// Settings — a sections list whose pages open as dialogs, so Escape
/// always walks back out. Three sections today: the indexed-folder
/// list (the intent behind filesystem search), the indexing log (what
/// the index did and why), and audio (the shared device's buffer
/// size). Future settings domains slot in as new sections without
/// changing the navigation.
/// </summary>
public sealed class SettingsEntry : IProgramEntry
{
    /// <inheritdoc/>
    public IEnumerable<ProgramDefinition> Programs(ProgramServices services) =>
        new[] { SettingsProgram.Create(services.Subscriptions, services.IndexLog) };
}

public static class SettingsProgram
{
    /// <summary>Settings declares no document of its own: every page
    /// edits someone else's — the index's folder list, the shell's
    /// audio settings — which is the whole job.</summary>
    public static ProgramDefinition Create(IndexSubscriptions subscriptions, IndexLog log) => new()
    {
        Name = "Settings",
        SingleInstance = true,
        Build = context => Build(
            context,
            new FileDialogs(context.App, subscriptions.Index, context.Shell.Bindings),
            subscriptions, log),
    };

    private static void Build(
        ProgramContext context, FileDialogs dialogs, IndexSubscriptions subscriptions,
        IndexLog log)
    {
        var app = context.App;
        var sections = new ListBox(
            app, "Sections",
            new[] { "Indexed folders", "Indexing log", "Audio" },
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
                case 2:
                    PushAudio(context);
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

    /// <summary>The buffer sizes offered, matching what devices
    /// typically grant.</summary>
    private static readonly uint[] Periods = { 8, 16, 32, 64, 128, 256, 512, 1024 };

    /// <summary>A buffer-size choice; the millisecond figure follows
    /// the device sample rate captured at page open.</summary>
    private sealed class PeriodItem(uint frames, uint sampleRate) : IListItem
    {
        public uint Frames { get; } = frames;

        public string Text =>
            $"{Frames} frames, {Frames * 1000.0 / sampleRate:0.#} milliseconds";
    }

    /// <summary>The audio page: the shared device's buffer size.
    /// Changes apply live — the device rebuilds in place with every
    /// open sound surviving — and persist. The device may align or
    /// clamp the request, so a mismatched grant is spoken.</summary>
    private static void PushAudio(ProgramContext context)
    {
        var app = context.App;
        var host = context.Shell.Host;
        var settings = context.Shell.Settings.Get(
            AudioSettings.Key, AudioJsonContext.Default.AudioSettings);

        var dialog = app.OpenDialog();
        _ = new Label(dialog, "Audio");
        var rate = host.Audio.SampleRate;
        var buffer = new ListBox<PeriodItem>(
            dialog, "Buffer size",
            Periods.Select(p => new PeriodItem(p, rate)).ToList());
        var index = Array.IndexOf(Periods, settings.PeriodFrames);
        buffer.SelectedIndex = index >= 0
            ? index
            : Array.IndexOf(Periods, AudioSettings.DefaultPeriodFrames);

        buffer.Changed += () =>
        {
            var requested = Periods[buffer.SelectedIndex];
            host.AudioPeriodFrames = requested;
            settings.PeriodFrames = requested;
            var granted = host.AudioPeriodFrames;
            if (granted != requested)
                app.Announce($"Device granted {granted} frames.");
        };

        buffer.Focus();
        dialog.AnnounceOpened();
    }
}
