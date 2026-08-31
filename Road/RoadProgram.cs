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
    public static ProgramDefinition Create(FileIndexService index) => new()
    {
        Name = ProgramName,
        Tagline = "Text-based logic simulator and programming playground, modeled on classic IF",
        SettingsKey = "road",
        Capabilities = new Capability[]
        {
            new Capability.OpensFiles("road"),
        },
        Build = context => _ = new Instance(context, index),
    };

    /// <summary>A name with no dot at all gets ".road"; dotted names
    /// are left alone.</summary>
    internal static string DefaultRoadExtension(string path) =>
        Path.GetFileName(path).Contains('.') ? path : path + ".road";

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
        private World _world = new();
        private string? _path;
        private ulong _savedTicks;
        private bool _dialogOpen;

        private Shell Shell => _context.Shell;
        private SruiApp App => _context.App;

        public Instance(ProgramContext context, FileIndexService index)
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
            BuildCommands(context.AppCommands);
            context.CloseGuard = OnCloseRequested;
            string? warning = null;
            if (context.Argument is { Length: > 0 } argument && File.Exists(argument))
                warning = LoadWorld(argument);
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
            if (line.Trim().Length == 0)
                return;
            _pane.Append("> " + line, speak: false);
            foreach (var said in _world.Run(line))
                _pane.Append(said);
            // A world with a file autosaves; the end of a turn is
            // always a consistent snapshot. Untitled worlds wait for
            // Save and wear the star meanwhile.
            if (_path is { } path && Dirty)
                TrySave(path, announce: false);
            UpdateTaskName();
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
                dialog.Close();
                Save(afterSave: () => _context.Hosted.Close());
            };
            discard.Activated += () =>
            {
                dialog.Close();
                _context.Hosted.Close();
            };
            cancel.Activated += dialog.Close;
            App.SetPrimary(save);
            App.SetCancel(cancel);
            dialog.AnnounceOpened();
            return false;
        }
    }
}
