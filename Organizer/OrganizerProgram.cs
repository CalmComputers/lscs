using System.Globalization;
using System.Text.Json.Serialization;
using Lightspeed.Core;
using Lightspeed.Files;
using Srui;

// The loader reads this one attribute rather than scanning every type.
[assembly: ProgramAssembly(typeof(Lightspeed.Organizer.OrganizerEntry))]

namespace Lightspeed.Organizer;

/// <summary>Organizer - notes and tasks, ranked by what the user is
/// thinking about. The design is docs/organizer.md.</summary>
public sealed class OrganizerEntry : IProgramEntry
{
    /// <inheritdoc/>
    public IEnumerable<ProgramDefinition> Programs(ProgramServices services) =>
        new[] { OrganizerProgram.Create(services.Index) };
}

/// <summary>The program's settings document: the system last open, so
/// it opens again.</summary>
public sealed class OrganizerSettings
{
    public string? LastSystem { get; set; }

    /// <summary>The folder the open and save dialogs last delivered
    /// from, where they start next.</summary>
    public string LastFolder { get; set; } = "";

    /// <summary>Each system's next reminder, by path, so the tick knows
    /// which systems to open (Reminders.cs).</summary>
    public Dictionary<string, DateTime> Reminders { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(OrganizerSettings))]
public sealed partial class OrganizerJsonContext : JsonSerializerContext
{
}

public static class OrganizerProgram
{
    public const string ProgramName = "Organizer";
    public const string SettingsKey = "organizer";

    /// <summary>The registration. <paramref name="clock"/> is the
    /// wall clock, which tests fix.</summary>
    public static ProgramDefinition Create(FileIndexService index, Func<DateTime>? clock = null)
    {
        // Which instance holds which system, by full path: a system is
        // open in one instance at a time, and opening it again goes to
        // that instance. Entries leave with their instance.
        var open = new Dictionary<string, Instance>(StringComparer.OrdinalIgnoreCase);
        var now = clock ?? (() => DateTime.Now);
        var reminders = new Reminders(now, open);
        return new ProgramDefinition
        {
            Name = ProgramName,
            Tagline = "notes and tasks",
            SettingsKey = OrganizerProgram.SettingsKey,
            Capabilities =
            [
                new Capability.OpensFiles("organizer"),
                new Capability.Ticks(reminders.Tick),
                new Capability.SendsNotifications(),
            ],
            Build = context => _ = new Instance(context, index, now, open),
        };
    }

    internal sealed class Instance
    {
        private const string Help = """
            Type to rank the items by what you are thinking about; a comma ends a concept.
            Concepts fade with time. Backspace on an empty concept deletes the last one; Ctrl+Backspace clears them all.
            A double quote starts and ends raw text, where a comma is part of the concept and dates are not read.
            Words like tomorrow, friday, overdue, high priority, or archived filter instead of ranking.
            Enter opens an item. Ctrl+R reschedules it. Ctrl+D completes it, or restores it in the archive. Delete deletes it.
            Ctrl+V attaches the files copied in Explorer to the item. Ctrl+A switches between the archive and active items.
            Tab reaches the Add box: type an item, with commas between its concepts, then Enter.
            Ctrl+N makes a new system, Ctrl+O opens one, Ctrl+S saves this one under a name, Ctrl+Comma is its settings.
            """;

        private readonly ProgramContext _context;
        private readonly Shell _shell;
        private readonly Func<DateTime> _clock;
        private readonly Dictionary<string, Instance> _open;
        private readonly OrganizerSettings _settings;
        private readonly FileDialogs _dialogs;
        private readonly Dictionary<Item, ItemRow> _rows = new(ReferenceEqualityComparer.Instance);
        private readonly Belt _belt;
        private readonly AddBox _add;
        private Session _session;

        public Instance(ProgramContext context, FileIndexService index, Func<DateTime> clock,
            Dictionary<string, Instance> open)
        {
            _context = context;
            _shell = context.Shell;
            _clock = clock;
            _open = open;
            _settings = context.Settings(OrganizerJsonContext.Default.OrganizerSettings);
            _dialogs = new FileDialogs(App, index, _shell.Bindings);

            var reminded = Organizer.Reminders.Parse(context.Notification?.Argument);
            var summarized = Briefing.Parse(context.Notification?.Argument);
            _session = Open(StartingPath(reminded?.System ?? summarized ?? context.Argument), out var problem);
            _belt = new Belt(App, _session, Row) { KeyHelp = Help };
            _add = new AddBox(App, "Add");

            _belt.Activated += OpenItem;
            _belt.DeleteRequested += DeleteItem;
            _belt.PasteRequested += PasteFiles;
            _add.Submitted += line =>
            {
                var added = _session.Add(line);
                if (added.Keep)
                    _add.Restore(line);
                _add.Say(added.Speech);
                if (added.Item is not null)
                    _belt.Refresh();
            };

            AddCommands();
            context.OpenClaim = Claim;
            context.NotificationClaim = ClaimReminder;
            context.Hosted.Closed += () => Close(_session);
            App.StartTicker(250).Tick += () => _session.Pump();
            UpdateName();
            _belt.Focus();
            if (problem is not null)
                App.ShowMessage(problem);
            else if (reminded is { } opened)
                ShowItem(opened.Item);
        }

        private SruiApp App => _context.App;

        private string Systems => Path.Combine(_context.DataDirectory, "systems");

        public HostedApp Hosted => _context.Hosted;

        public SystemStore Store => _session.Store;

        // ── Systems ──

        /// <summary>What to open: a file the program was asked to open,
        /// else the system last open (unless another instance has it),
        /// else a new one.</summary>
        private string StartingPath(string? argument)
        {
            if (argument is { Length: > 0 })
                return Path.GetFullPath(argument);
            if (_settings.LastSystem is { } last && File.Exists(last) && !_open.ContainsKey(last))
                return last;
            return NewPath();
        }

        /// <summary>A new system's file: in the program's own folder,
        /// named for the moment it was made.</summary>
        private string NewPath()
        {
            var stem = Path.Combine(Systems, _clock().ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture));
            var path = stem + SystemStore.Extension;
            for (var n = 2; File.Exists(path) || _open.ContainsKey(path); n++)
                path = $"{stem} {n}{SystemStore.Extension}";
            return path;
        }

        private bool IsUnnamed(string path) =>
            string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFullPath(Systems),
                StringComparison.OrdinalIgnoreCase);

        /// <summary>Open a system into a session, registered as this
        /// instance's. One that will not open is replaced by a new one,
        /// and why is returned to be shown.</summary>
        private Session Open(string path, out string? problem)
        {
            problem = null;
            SystemStore store;
            try
            {
                store = SystemStore.Open(path);
            }
            catch (Exception e) when (e is SystemStoreException or IOException or UnauthorizedAccessException)
            {
                problem = $"{Path.GetFileNameWithoutExtension(path)} did not open: {e.Message}";
                path = NewPath();
                store = SystemStore.Open(path);
            }
            if (store.Settings.Name is null)
            {
                // A system the user never named goes by when it was made.
                store.Settings.Name = IsUnnamed(path)
                    ? _clock().ToString("MMM d HH:mm", CultureInfo.InvariantCulture)
                    : Path.GetFileNameWithoutExtension(path);
                store.SaveSettings();
            }
            _open[store.Path] = this;
            _settings.LastSystem = store.Path;
            store.Changed += () =>
            {
                Organizer.Reminders.Record(_settings.Reminders, store);
                Organizer.Reminders.Sync(_shell, store, _clock());
            };
            if (store.Settings.Summary)
                Briefing.Start(store, _clock());
            Organizer.Reminders.Record(_settings.Reminders, store);
            return new Session(store, _shell.Embeddings, _clock);
        }

        /// <summary>Let a session go. Everything was written as it
        /// happened; an unnamed system with nothing in it is not kept.</summary>
        private void Close(Session session)
        {
            var path = session.Store.Path;
            _open.Remove(path);
            var empty = session.Store.Items.Count == 0 && IsUnnamed(path);
            session.Dispose();
            if (!empty)
                return;
            try
            {
                File.Delete(path);
            }
            catch (IOException)
            {
            }
            if (string.Equals(_settings.LastSystem, path, StringComparison.OrdinalIgnoreCase))
                _settings.LastSystem = null;
            _settings.Reminders.Remove(path);
        }

        /// <summary>Show another system here, or go to the instance
        /// that already has it.</summary>
        private void SwitchTo(string path)
        {
            path = Path.GetFullPath(path);
            if (_open.TryGetValue(path, out var holder))
            {
                if (holder != this)
                    _shell.Activate(holder.Hosted);
                return;
            }
            var old = _session;
            Close(old);
            _session = Open(path, out var problem);
            _rows.Clear();
            _belt.Use(_session);
            UpdateName();
            _belt.Focus();
            if (problem is not null)
                App.ShowMessage(problem);
        }

        /// <summary>Opening a system this instance holds comes here,
        /// rather than to a second instance.</summary>
        private bool Claim(string argument)
        {
            string path;
            try
            {
                path = Path.GetFullPath(argument);
            }
            catch (ArgumentException)
            {
                return false;
            }
            if (!_open.TryGetValue(path, out var holder) || holder != this)
                return false;
            _shell.Activate(Hosted);
            return true;
        }

        /// <summary>A reminder opened from the notifications, for an
        /// item in the system this instance holds: show the item; or the
        /// daily summary, for this system: show its agenda. The shell
        /// brings the instance forward.</summary>
        private bool ClaimReminder(Notification notification)
        {
            if (Briefing.Parse(notification.Argument) is { } summarized)
            {
                if (!string.Equals(Path.GetFullPath(summarized), _session.Store.Path, StringComparison.OrdinalIgnoreCase))
                    return false;
                _belt.Use(_session);
                _belt.Focus();
                return true;
            }
            if (Organizer.Reminders.Parse(notification.Argument) is not var (item, system)
                || !string.Equals(Path.GetFullPath(system), _session.Store.Path, StringComparison.OrdinalIgnoreCase))
                return false;
            ShowItem(item);
            return true;
        }

        /// <summary>Open an item by its id, or say it is gone.</summary>
        private void ShowItem(long id)
        {
            if (_session.Store.Items.FirstOrDefault(i => i.Id == id) is not { } item)
            {
                App.Announce("That item is gone");
                return;
            }
            ItemDialog.Push(App, _shell, _session, item, _dialogs, () => _belt.Refresh(keepCursor: true));
        }

        /// <summary>Fire this instance's due reminders, for the
        /// program's tick: its system is held here, so the tick cannot
        /// open it itself.</summary>
        public List<Notification> FireReminders(DateTime now) => Organizer.Reminders.Fire(_session.Store, now);

        private void UpdateName() => _context.Hosted.Name = $"{_session.Name}, {ProgramName}";

        private ItemRow Row(Item item)
        {
            if (!_rows.TryGetValue(item, out var row))
                _rows[item] = row = new ItemRow(item, _session.Line);
            return row;
        }

        // ── Items ──

        private void OpenItem()
        {
            if (_belt.SelectedItem is not { } item)
                return;
            ItemDialog.Push(App, _shell, _session, item, _dialogs, () => _belt.Refresh(keepCursor: true));
        }

        private void DeleteItem()
        {
            if (_belt.SelectedItem is not { } item)
                return;
            App.Confirm($"Delete {Concepts.Collapse(string.Join(", ", item.ContentTexts))}?", () =>
            {
                _session.Delete(item);
                _rows.Remove(item);
                _belt.Refresh(keepCursor: true);
            });
        }

        /// <summary>Attach the files on the file clipboard to the item
        /// under the cursor (Ctrl+V). The files stay where they are; the
        /// item links to them.</summary>
        private void PasteFiles()
        {
            if (_belt.SelectedItem is not { } item)
                return;
            if (FileClipboard.Shared.IsEmpty)
            {
                App.Announce("No files to paste");
                return;
            }
            var added = FileClipboard.Shared.Paths
                .Where(p => !item.Files.Contains(p, StringComparer.OrdinalIgnoreCase))
                .ToList();
            if (added.Count == 0)
            {
                App.Announce("Already here");
                return;
            }
            item.Files.AddRange(added);
            item.Touched = _clock();
            _session.Store.Update(item);
        }

        private void CompleteItem()
        {
            if (_belt.SelectedItem is not { } item)
                return;
            var speech = item.Archived is null ? _session.Complete(item) : _session.Restore(item);
            _belt.Refresh(keepCursor: true);
            // A recurring item stays under the cursor with a new date,
            // which the speech has just said.
            if (ReferenceEquals(_belt.SelectedItem, item))
                _belt.Hush();
            App.Announce(speech);
        }

        // ── Commands ──

        private void AddCommands()
        {
            const string category = ProgramName;
            Add("New system", KeyCombo.WithCtrl(Key.Char('n')), () => SwitchTo(NewPath()));
            Add("Open system", KeyCombo.WithCtrl(Key.Char('o')), () =>
                _dialogs.PushOpenFile(StartFolder(), picked =>
                {
                    if (picked is null)
                        return;
                    Remember(picked);
                    SwitchTo(picked);
                }));
            Add("Save system as", KeyCombo.WithCtrl(Key.Char('s')), SaveAs);
            Add("System settings", KeyCombo.WithCtrl(Key.Char(',')), () =>
                SettingsDialog.Push(App, _shell.Embeddings, _session, () =>
                {
                    // The summary's time is in the index the tick reads.
                    Organizer.Reminders.Record(_settings.Reminders, _session.Store);
                    _belt.Refresh(keepCursor: true);
                }));
            Add("Reschedule item", KeyCombo.WithCtrl(Key.Char('r')), () =>
            {
                if (_belt.SelectedItem is { } item)
                    ItemDialog.Push(App, _shell, _session, item, _dialogs, () => _belt.Refresh(keepCursor: true),
                        reschedule: true);
            });
            Add("Complete item", KeyCombo.WithCtrl(Key.Char('d')), CompleteItem);
            Add("Switch between the archive and active items", KeyCombo.WithCtrl(Key.Char('a')), () =>
            {
                _belt.Focus();
                _belt.ToggleArchive();
            });

            void Add(string name, KeyCombo? binding, Action execute) =>
                _context.AppCommands.Add(new Command { Name = name, Category = category, Binding = binding, Execute = execute });
        }

        /// <summary>Where the open and save dialogs start: the folder
        /// they last delivered from, else the folder of the system in
        /// use when the user saved it somewhere, else the program's own
        /// data folder, beside the unnamed systems' folder.</summary>
        private string StartFolder()
        {
            Directory.CreateDirectory(_context.DataDirectory);
            return FileDialogs.StartFolder(
                _settings.LastFolder,
                IsUnnamed(_session.Store.Path) ? null : Path.GetDirectoryName(_session.Store.Path),
                _context.DataDirectory);
        }

        private void Remember(string picked) => _settings.LastFolder = Path.GetDirectoryName(picked) ?? "";

        /// <summary>Save under a name: the file is already everything,
        /// so this moves it to where the user says.</summary>
        private void SaveAs() => _dialogs.PushSaveFile(StartFolder(), _session.Name + SystemStore.Extension, picked =>
        {
            if (picked is null)
                return;
            if (!picked.EndsWith(SystemStore.Extension, StringComparison.OrdinalIgnoreCase))
                picked += SystemStore.Extension;
            picked = Path.GetFullPath(picked);
            Remember(picked);
            if (_open.TryGetValue(picked, out var holder) && holder != this)
            {
                App.Announce("That system is open in another Organizer");
                return;
            }
            var old = _session.Store.Path;
            try
            {
                _session.Store.MoveTo(picked);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                App.Announce($"Could not save: {e.Message}");
                return;
            }
            _open.Remove(old);
            _open[picked] = this;
            _settings.Reminders.Remove(old);
            Organizer.Reminders.Record(_settings.Reminders, _session.Store);
            _session.Store.Settings.Name = Path.GetFileNameWithoutExtension(picked);
            _session.Store.SaveSettings();
            _settings.LastSystem = picked;
            UpdateName();
            App.Announce($"Saved as {_session.Name}");
        });
    }
}
