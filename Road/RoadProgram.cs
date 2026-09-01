using System.Text.Json.Serialization;
using Lightspeed.Core;
using Lightspeed.Files;
using Srui;

// The loader reads this one attribute rather than scanning every type.
[assembly: ProgramAssembly(typeof(Lightspeed.Road.RoadEntry))]

namespace Lightspeed.Road;

public sealed class RoadSettings
{
    public string LastFolder { get; set; } = "";
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(RoadSettings))]
public sealed partial class RoadJsonContext : JsonSerializerContext
{
}

/// <summary>
/// Road - a turn-based world of rooms, wires, and expressions. It
/// speaks like interactive fiction: "You can't do x." rather than
/// "Error: can't x." A world is a .road file: Open/Save As ride the
/// shared file dialogs, an activated .road file opens here, and a
/// world with a file autosaves after every turn that spent - only an
/// untitled world wears the dirty star and blocks its close.
/// </summary>
public sealed class RoadEntry : IProgramEntry
{
    /// <inheritdoc/>
    public IEnumerable<ProgramDefinition> Programs(ProgramServices services) =>
        new[] { RoadProgram.Create(services.Index) };
}

public static class RoadProgram
{
    public const string ProgramName = "Road";

    /// <summary>The registration: what the launcher lists and what the
    /// shell builds an instance from. Tests call this directly and hand
    /// the result to <c>ShellTestUi</c>. Each instance is its own
    /// world.</summary>
    public static ProgramDefinition Create(FileIndexService index, string? presetsRoot = null) => new()
    {
        Name = ProgramName,
        Tagline = "Text-based logic simulator and programming playground, modeled on classic IF",
        SettingsKey = "road",
        Capabilities = new Capability[]
        {
            new Capability.OpensFiles("road", "rm"),
        },
        Build = context => _ = new Instance(context, index, presetsRoot),
    };

    /// <summary>A name with no dot at all gets ".road"; dotted names
    /// are left alone.</summary>
    internal static string DefaultRoadExtension(string path) =>
        Path.GetFileName(path).Contains('.') ? path : path + ".road";

    /// <summary>The same rule for machine files.</summary>
    internal static string DefaultRmExtension(string path) =>
        Path.GetFileName(path).Contains('.') ? path : path + ".rm";

    /// <summary>One running instance: a console over one world.
    /// Arriving is an implicit look, spoken; each entered line is
    /// echoed into the transcript silently and answered aloud.</summary>
    private sealed class Instance
    {
        private readonly ProgramContext _context;
        private readonly FileIndexService _index;
        private readonly FileDialogs _dialogs;
        private readonly RoadSettings _settings;
        private readonly ConsolePane _pane;
        private readonly ListBox<PresetItem> _presets;
        private readonly string _presetsRoot;
        private World _world = new();
        private string? _path;
        private ulong _savedTicks;
        private bool _dialogOpen;

        private Shell Shell => _context.Shell;
        private SruiApp App => _context.App;

        public Instance(ProgramContext context, FileIndexService index, string? presetsRoot)
        {
            _context = context;
            _index = index;
            _dialogs = new FileDialogs(context.App, index, context.Shell.Bindings);
            _settings = context.Settings(RoadJsonContext.Default.RoadSettings);
            _pane = new ConsolePane(context.App)
            {
                HostClaims = context.Shell.HostClaims,
            };
            _pane.Submitted += OnSubmitted;
            // The preset shelf, tabbed to (or alt+p): the built-ins
            // and the kept machines together. Enter materializes the
            // one under the cursor; Delete removes a kept one.
            _presetsRoot = presetsRoot ?? Presets.DefaultRoot;
            _presets = new ListBox<PresetItem>(context.App, "Presets",
                Array.Empty<PresetItem>(), activateItems: true);
            _presets.AddShortcut(KeyCombo.WithAlt(Key.Char('p')));
            _presets.Activated += MaterializeSelectedPreset;
            _presets.BindKey(KeyCombo.Plain(Key.Delete), KeyPhase.Press, DeleteSelectedPreset);
            RefreshPresets();
            context.Hosted.Activated += RefreshPresets;
            BuildCommands(context.AppCommands);
            context.CloseGuard = OnCloseRequested;
            string? warning = null;
            string? pendingImport = null;
            if (context.Argument is { Length: > 0 } argument && File.Exists(argument))
            {
                // An activated .rm file imports into a fresh untitled
                // world; anything else is a world to open.
                if (argument.EndsWith(".rm", StringComparison.OrdinalIgnoreCase))
                    pendingImport = argument;
                else
                    warning = LoadWorld(argument);
            }
            UpdateTaskName();
            // The arrival look, on a one-shot tick so the spawn speaks
            // the task and the focus first, then the room.
            var arrival = context.App.StartTicker(1);
            arrival.Tick += () =>
            {
                arrival.Stop();
                if (warning is not null)
                    _pane.Append(warning);
                foreach (var line in _world.Look())
                    _pane.Append(line);
                if (pendingImport is not null)
                    ImportFrom(pendingImport);
            };
        }

        // ── Naming and dirt ──

        /// <summary>Turns the file hasn't seen. With autosave that
        /// means an untitled world that has been played, or a save that
        /// failed.</summary>
        private bool Dirty => _world.Ticks != _savedTicks;

        private string WorldName =>
            _path is null ? "Untitled" : Path.GetFileNameWithoutExtension(_path);

        private void UpdateTaskName() =>
            _context.Hosted.Name = $"{(Dirty ? "*" : "")}{WorldName}, {ProgramName}";

        // ── The console ──

        private void OnSubmitted(string line)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
                return;
            _pane.Append("> " + line, speak: false);
            // The shell's own verbs: files and presets are outside the
            // world, so the world never sees these.
            var space = trimmed.IndexOf(' ');
            var verb = (space < 0 ? trimmed : trimmed[..space]).ToLowerInvariant();
            var rest = space < 0 ? "" : trimmed[(space + 1)..].TrimStart();
            switch (verb)
            {
                case "export":
                    Export(rest);
                    return;
                case "import":
                    Import();
                    return;
                case "keep":
                    Keep(rest);
                    return;
            }
            foreach (var said in _world.Run(line))
                _pane.Append(said);
            AfterTurn();
        }

        /// <summary>A world with a file autosaves; the end of a turn
        /// is always a consistent snapshot. Untitled worlds wait for
        /// Save and wear the star meanwhile.</summary>
        private void AfterTurn()
        {
            if (_path is { } path && Dirty)
                TrySave(path, announce: false);
            UpdateTaskName();
        }

        // ── Machines as files and presets ──

        private void Export(string rest)
        {
            var (doc, refusal) = _world.ExportMachine(rest, "Export");
            if (doc is null)
            {
                _pane.Append(refusal!);
                return;
            }
            _dialogOpen = true;
            _dialogs.PushSaveFile(StartFolder(), doc.Name + ".rm", picked =>
            {
                _dialogOpen = false;
                if (picked is null)
                    return;
                var path = DefaultRmExtension(picked);
                try
                {
                    MachineStore.Save(doc, path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    App.Announce($"Couldn't save {Path.GetFileName(path)}: {e.Message}");
                    return;
                }
                _index.ApplyCreate(path, isDirectory: false);
                Shell.Recency.Touch(path, isDirectory: false);
                RememberFolder(path);
                _pane.Append("Exported.");
            });
        }

        private void Import()
        {
            _dialogOpen = true;
            _dialogs.PushOpenFile(StartFolder(), picked =>
            {
                _dialogOpen = false;
                if (picked is not null)
                    ImportFrom(picked);
            });
        }

        private void ImportFrom(string path)
        {
            var (doc, refusal) = MachineStore.Open(path);
            if (doc is null)
            {
                _pane.Append(refusal!);
                return;
            }
            foreach (var said in _world.ImportMachine(doc))
                _pane.Append(said);
            AfterTurn();
        }

        /// <summary>keep machine [as name] - the machine onto the
        /// shelf, as a .rm file in the presets folder.</summary>
        private void Keep(string rest)
        {
            var words = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var at = Array.FindLastIndex(words, w =>
                string.Equals(w, "as", StringComparison.OrdinalIgnoreCase));
            var source = at > 0 ? string.Join(' ', words[..at]) : rest;
            var name = at > 0 ? string.Join(' ', words[(at + 1)..]) : "";
            if (rest.Length == 0 || at == 0)
            {
                _pane.Append("Keep what?");
                return;
            }
            var (doc, refusal) = _world.ExportMachine(source, "Keep");
            if (doc is null)
            {
                _pane.Append(refusal!);
                return;
            }
            if (name.Length > 0)
                doc.Name = name;
            if (!UsableFileName(doc.Name))
            {
                _pane.Append("You can't call something that.");
                return;
            }
            try
            {
                MachineStore.Save(doc, Path.Combine(_presetsRoot, doc.Name + ".rm"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                App.Announce($"Couldn't keep {doc.Name}: {e.Message}");
                return;
            }
            RefreshPresets();
            _pane.Append("Kept.");
        }

        /// <summary>Letters, digits, and spaces, starting with a
        /// letter: a name that is safe as a file name too.</summary>
        private static bool UsableFileName(string name) =>
            name.Length > 0 && char.IsAsciiLetter(name[0])
            && name.All(c => char.IsAsciiLetterOrDigit(c) || c == ' ');

        private void RefreshPresets() => _presets.Items = Presets.Shelf(_presetsRoot);

        private void MaterializeSelectedPreset()
        {
            if (_presets.SelectedItem is not { } item)
                return;
            foreach (var said in _world.ImportMachine(item.Doc))
                _pane.Append(said);
            AfterTurn();
        }

        private void DeleteSelectedPreset()
        {
            if (_presets.SelectedItem is not { } item)
                return;
            if (item.Path is null)
            {
                App.Announce("That one is built in.");
                return;
            }
            // Hand-rolled rather than App.Confirm for the named
            // buttons: a destructive confirm says "Delete", not "Yes".
            var dialog = App.OpenDialog();
            _ = new Label(dialog, $"Delete {item.Name}?");
            var delete = new Button(dialog, "Delete");
            var cancel = new Button(dialog, "Cancel");
            delete.Activated += () =>
            {
                try
                {
                    File.Delete(item.Path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    App.Announce($"Couldn't delete {item.Name}: {e.Message}");
                    dialog.Close();
                    return;
                }
                RefreshPresets();
                App.Announce("Deleted.");
                dialog.Close();
            };
            cancel.Activated += dialog.Close;
            App.SetPrimary(delete);
            App.SetCancel(cancel);
            dialog.AnnounceOpened();
        }

        // ── Loading and saving ──

        private string? LoadWorld(string path)
        {
            var (world, warning, canSave) = WorldStore.Open(path);
            _world = world;
            // A file from a newer Road stays untouched: the fresh world
            // shown instead is untitled, so nothing saves over it.
            _path = canSave ? path : null;
            _savedTicks = world.Ticks;
            if (canSave)
                RememberFolder(path);
            UpdateTaskName();
            return warning;
        }

        private bool TrySave(string path, bool announce)
        {
            try
            {
                WorldStore.Save(_world, path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                App.Announce($"Couldn't save {Path.GetFileName(path)}: {e.Message}");
                return false;
            }
            var isNew = !string.Equals(_path, path, StringComparison.OrdinalIgnoreCase);
            _path = path;
            _savedTicks = _world.Ticks;
            RememberFolder(path);
            if (isNew)
            {
                _index.ApplyCreate(path, isDirectory: false);
                Shell.Recency.Touch(path, isDirectory: false);
            }
            if (announce)
                App.Announce($"Saved {WorldName}");
            UpdateTaskName();
            return true;
        }

        private void RememberFolder(string path) =>
            _settings.LastFolder = Path.GetDirectoryName(path) ?? "";

        private string StartFolder()
        {
            if (_path is not null && Path.GetDirectoryName(_path) is { Length: > 0 } here)
                return here;
            if (_settings.LastFolder.Length > 0 && Directory.Exists(_settings.LastFolder))
                return _settings.LastFolder;
            var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            return documents.Length > 0 && Directory.Exists(documents) ? documents : @"C:\";
        }

        private void Save(Action? afterSave = null)
        {
            if (_path is { } path)
            {
                if (TrySave(path, announce: true))
                    afterSave?.Invoke();
            }
            else
                SaveAs(afterSave);
        }

        private void SaveAs(Action? afterSave = null)
        {
            _dialogOpen = true;
            _dialogs.PushSaveFile(StartFolder(),
                _path is null ? "" : Path.GetFileName(_path), picked =>
                {
                    _dialogOpen = false;
                    if (picked is null)
                        return;
                    if (TrySave(DefaultRoadExtension(picked), announce: true))
                        afterSave?.Invoke();
                });
        }

        private void Open()
        {
            void PushDialog()
            {
                _dialogOpen = true;
                _dialogs.PushOpenFile(StartFolder(), picked =>
                {
                    _dialogOpen = false;
                    if (picked is null)
                        return;
                    var warning = LoadWorld(picked);
                    // Dialog opens bypass Shell.OpenPath; record the
                    // recency it would have.
                    Shell.Recency.Touch(picked, isDirectory: false);
                    if (warning is not null)
                        _pane.Append(warning);
                    foreach (var line in _world.Look())
                        _pane.Append(line);
                });
            }
            if (Dirty)
                App.Confirm($"Discard unsaved changes to {WorldName}?", PushDialog);
            else
                PushDialog();
        }

        // ── Commands ──

        private void BuildCommands(CommandSet commands)
        {
            commands.Add(new Command
            {
                Name = "Save",
                Category = "File",
                Binding = KeyCombo.WithCtrl(Key.Char('s')),
                Execute = () => Save(),
                Enabled = () => !_dialogOpen && (Dirty || _path is null),
            });
            commands.Add(new Command
            {
                Name = "Save As",
                Category = "File",
                Binding = KeyCombo.CtrlShift(Key.Char('s')),
                Execute = () => SaveAs(),
                Enabled = () => !_dialogOpen,
            });
            commands.Add(new Command
            {
                Name = "Open",
                Category = "File",
                Binding = KeyCombo.WithCtrl(Key.Char('o')),
                Execute = Open,
                Enabled = () => !_dialogOpen,
            });
        }

        // ── Closing ──

        private bool OnCloseRequested()
        {
            if (!Dirty)
                return true;
            var dialog = App.OpenDialog();
            _ = new Label(dialog, $"{WorldName} has unsaved changes.");
            var save = new Button(dialog, "Save");
            var discard = new Button(dialog, "Don't Save");
            var cancel = new Button(dialog, "Cancel");
            save.Activated += () =>
            {
                // A Save As this opens defers the close (the cascade);
                // once the app itself closes, the trailing Close is
                // moot - the dialogs died with the instance.
                Save(afterSave: () => _context.Hosted.Close());
                dialog.Close();
            };
            discard.Activated += () =>
            {
                _context.Hosted.Close();
                dialog.Close();
            };
            cancel.Activated += dialog.Close;
            App.SetPrimary(save);
            App.SetCancel(cancel);
            dialog.AnnounceOpened();
            return false;
        }
    }
}
