using System.Text.Json;
using Lightspeed.Core;
using Lightspeed.Files;
using Srui;

[assembly: ProgramAssembly(typeof(Lightspeed.Intfic.IntficEntry))]

namespace Lightspeed.Intfic;

public sealed class IntficEntry : IProgramEntry
{
    public IEnumerable<ProgramDefinition> Programs(ProgramServices services) => [IntficProgram.Create(services.Index)];
}

public static class IntficProgram
{
    public const string ProgramName = "Intfic";
    public static ProgramDefinition Create(FileIndexService index) =>
        Create(index, (h, p) => new MudSession(h, p), Launch);

    /// <summary>The story's interpreter, from the folder beside the
    /// assembly.</summary>
    private static IStoryProcess Launch(string story) =>
        new StoryProcess(Path.Combine(Interpreters.Folder, Interpreters.For(story)!), story);

    internal static ProgramDefinition Create(FileIndexService index, Func<string, int, IMudSession> connect,
        Func<string, IStoryProcess>? launch = null) => new()
    {
        Name = ProgramName,
        Tagline = "Interactive fiction and MUDs",
        SettingsKey = "intfic",
        Capabilities = [new Capability.OpensFiles(["mud", .. Interpreters.StoryExtensions]), new Capability.DeclaresSettings(DeclareSettings)],
        Build = context => _ = new Instance(context, index, connect, launch ?? Launch),
    };

    private static IReadOnlyList<SettingDescriptor> DeclareSettings(Shell shell)
    {
        var s = shell.Settings.Get("intfic", IntficJson.Default.IntficSettings);
        return
        [
            new SettingDescriptor.Toggle(
                "Intfic speaks in the background",
                "Say a world's lines while another task is in front.",
                Get: () => s.SpeakInBackground,
                Set: on => { s.SpeakInBackground = on; return null; })
            { Keywords = ["intfic", "mud", "telnet", "background", "speech"] },
        ];
    }

    /// <summary>How many lines a buffer keeps; the oldest go first.</summary>
    internal const int BufferLines = 500;

    private sealed class Instance : IWorldHost
    {
        private readonly ProgramContext _context;
        private readonly FileIndexService _index;
        private readonly Func<string, int, IMudSession> _connect;
        private readonly Func<string, IStoryProcess> _launch;
        private readonly ConsolePane _pane;
        private readonly FileDialogs _files;
        private readonly IntficSettings _settings;
        // The MUD's details, from its file or the connect dialog, and
        // the file they were read from or saved to.
        private WorldFile? _mudFile;
        private string? _path;
        private IWorld? _world;
        private bool _dialog, _privateSubmission;
        private InputMode _input = InputMode.Line;
        private IReadOnlyList<string> _status = [];
        // The server's named buffers (ClientMessage.Buffer), in the
        // order each was first written, kept across reconnects.
        private readonly List<(string Name, List<string> Lines)> _buffers = new();
        private int _lastBuffer;
        private TabControl? _bufferTabs;
        private readonly List<ListBox> _bufferLists = new();
        private bool _soundHint;
        private string? _saveFolder;
        private SruiApp App => _context.App;
        private MudWorld? Mud => _world as MudWorld;
        private StoryWorld? Story => _world as StoryWorld;

        public Instance(ProgramContext context, FileIndexService index, Func<string, int, IMudSession> connect,
            Func<string, IStoryProcess> launch)
        {
            _context = context;
            _index = index;
            _connect = connect;
            _launch = launch;
            _pane = new ConsolePane(App) { HostClaims = context.Shell.HostClaims, StripAnsi = false };
            _files = new FileDialogs(App, index, context.Shell.Bindings);
            _settings = context.Settings(IntficJson.Default.IntficSettings);
            _pane.Submitted += Submit;
            _pane.RawInput += RawKey;
            context.Hosted.Closed += () => _world?.Dispose();
            Commands();
            App.StartTicker(10).Tick += Tick;
            if (context.Argument is not { Length: > 0 } path)
            {
                // Opened in Build, so the dialog's focus is the settled
                // one when the spawn's batch drains: "Intfic, Host edit
                // blank", never the console underneath first. The
                // console is focused first so the dialog has a ground
                // to return to: the spawn's own EnsureFocus comes after
                // Build, and would land in the dialog's layer.
                App.EnsureFocus();
                WorldDialog(connect: true);
                return;
            }
            // A file names the task now, so the spawn announces it; the
            // world itself starts one tick later so its transcript lines
            // follow the name and focus rather than precede them.
            var story = Interpreters.IsStory(path);
            var failure = story ? LoadStory(path) : Load(path);
            var start = App.StartTicker(1);
            start.Tick += () =>
            {
                start.Stop();
                if (failure is not null) _pane.Append(failure);
                else if (story) Story!.Start();
                else Connect();
            };
        }

        private void Commands()
        {
            void Add(string name, Action execute, Func<bool> enabled, KeyCombo? binding = null, string category = "Connection", string? description = null) =>
                _context.AppCommands.Add(new Command { Name = name, Category = category, Execute = execute,
                    Enabled = () => !_dialog && enabled(), Binding = binding, Description = description });
            Add("Connect", () => WorldDialog(connect: true), () => _world is null);
            Add("Disconnect", () => Mud!.Disconnect(true), () => Mud is { Active: true });
            Add("Reconnect", () => Connect(), () => _mudFile is not null);
            Add("Edit World", () => WorldDialog(connect: false), () => _mudFile is not null,
                description: "The address, name, login commands, and automatic reconnection");
            Add("Send Privately", () =>
            {
                _privateSubmission = true;
                _pane.SubmitWithoutHistory();
            }, () => Mud is { Accepting: true }, KeyCombo.CtrlShift(Key.Enter), description: "Omits the submission from command history and the transcript");
            Add("Save", () => Save(false), () => _mudFile is not null, KeyCombo.WithCtrl(Key.Char('s')), "File");
            Add("Save As", () => Save(true), () => _mudFile is not null, KeyCombo.CtrlShift(Key.Char('s')), "File");
            Add("Open", Open, () => true, KeyCombo.WithCtrl(Key.Char('o')), "File");
            Add("Sound Folder", SoundFolder, () => _mudFile is not null, category: "File",
                description: "The folder this world's sounds are played from");
            Add("Restart Story", () => Story!.Start(), () => Story is { Running: false }, category: "World",
                description: "Starts the story again from the beginning, once it has ended");
            Add("Status Line", ReadStatus, () => true, KeyCombo.WithCtrl(Key.Char('i')), "World",
                "Reads the story's status line: where you are, the score, the turns");
            Add("Buffers", BuffersDialog, () => true, KeyCombo.WithCtrl(Key.Char('b')), "World",
                "What the world filed under each of its buffers, such as a channel");
        }

        /// <summary>The MUD's details, for connecting to it or for
        /// changing them under a connection that stays as it is: an
        /// edit applies from the next connect, and is written at once
        /// when the world has a file.</summary>
        private void WorldDialog(bool connect)
        {
            _dialog = true;
            var dialog = App.OpenDialog();
            var host = new EditBox(dialog, "Host", _mudFile?.Host ?? "");
            var port = new EditBox(dialog, "Port", (_mudFile?.Port ?? 4000).ToString());
            var name = new EditBox(dialog, "MUD name", _mudFile?.Name ?? "");
            var login = new EditBox(dialog, "Login commands", _mudFile?.Login ?? "", multiline: true)
            { Description = "Sent when the world connects, one command a line. Saved in the world file as typed." };
            var reconnect = new CheckBox(dialog, "Reconnect automatically", _mudFile?.Reconnect ?? false);
            var accept = new Button(dialog, connect ? "Connect" : "Save");
            var cancel = new Button(dialog, "Cancel");
            accept.Activated += () =>
            {
                if (!int.TryParse(port.Text, out var number))
                { App.Announce("Port must be between 1 and 65535."); return; }
                var world = (_mudFile ?? new WorldFile()) with
                {
                    Host = host.Text.Trim(), Port = number, Name = name.Text.Trim(),
                    Login = login.Text.ReplaceLineEndings("\n").Trim('\n'), Reconnect = reconnect.Checked,
                };
                try { world.Validate(); }
                catch (InvalidDataException e) { App.Announce(e.Message); return; }
                _mudFile = world;
                if (connect) Connect();
                else
                {
                    NameTask();
                    if (Mud is { } mud)
                    {
                        mud.File = world;
                        if (!world.Reconnect) mud.CancelRetry();
                    }
                    if (_path is not null) SaveTo(_path);
                }
                _dialog = false;
                dialog.Close();
            };
            cancel.Activated += () => { _dialog = false; dialog.Close(); };
            App.SetPrimary(accept);
            App.SetCancel(cancel);
            dialog.AnnounceOpened();
        }

        private void NameTask() => _context.Hosted.Name = $"{_mudFile!.Name}, Intfic";

        /// <summary>Connect to the MUD, as a new world: the one in hand
        /// is dropped.</summary>
        private void Connect()
        {
            if (_mudFile is null) return;
            NameTask();
            if (Mud is not { } mud)
            {
                _world?.Dispose();
                _world = mud = new MudWorld(this, _mudFile, _connect);
            }
            mud.File = _mudFile;
            mud.Connect();
        }

        private void Submit(string text)
        {
            var privately = _privateSubmission;
            _privateSubmission = false;
            if (_world is not { Accepting: true } world)
            {
                App.Announce(Story is { } s ? s.Running ? "Not waiting for a command." : "The story has ended." : "Not connected.");
                return;
            }
            world.Submit(text);
            if (!world.EchoesInput && !privately && _input == InputMode.Line && text.Length > 0)
                _pane.Append("> " + text, speak: false);
        }

        // ── IWorldHost ──

        public ulong Now => App.Now;

        /// <summary>A line from the world: one of its messages to the
        /// client, acted on and not shown, or a line of the transcript.</summary>
        public void Line(string text)
        {
            switch (ClientMessage.Parse(text))
            {
                case null: _pane.Append(text); break;
                case ClientMessage.Play play: Play(play); break;
                case ClientMessage.Buffer buffer: FileLine(buffer); break;
            }
        }

        public void Notice(string text) => _pane.Append(text);

        public void Echo(string text) => _pane.Append(text, speak: false);

        public void Status(IReadOnlyList<string> lines) => _status = lines;

        public void Input(InputMode mode)
        {
            // Nothing typed under a password prompt is kept: leaving
            // one discards a draft that was never sent.
            if (_input == InputMode.Password && mode != InputMode.Password) _pane.ClearInput();
            _input = mode;
            _pane.RecordHistory = mode != InputMode.Password;
            _pane.Input.Password = mode == InputMode.Password;
            // A key alone: every key goes to the story as it is pressed.
            _pane.RawMode = mode == InputMode.Key;
        }

        private void ReadStatus()
        {
            if (_status.Count == 0) { App.Announce("No status line."); return; }
            foreach (var line in _status) App.Announce(line);
        }

        /// <summary>A key pressed while the story wants one, as RemGlk
        /// names it. Tab still moves to the output, so the transcript
        /// can be read while the story waits.</summary>
        private void RawKey(InputEvent input)
        {
            if (_world is null) return;
            if (input.Kind == InputKind.TypeChar)
            {
                _world.Key(char.ConvertFromUtf32((int)input.Ch));
                return;
            }
            if (input.Kind == InputKind.Activate) { _world.Key("return"); return; }
            if (input.Kind == InputKind.DeleteBackward) { _world.Key("delete"); return; }
            if (input.Kind is InputKind.NavigateNext or InputKind.NavigatePrev) { _pane.Output.Focus(); return; }
            if (input.Kind is InputKind.Dismiss) { _world.Key("escape"); return; }
            var name = input.Kind switch
            {
                InputKind.MoveUp or InputKind.MoveLineUp => "up",
                InputKind.MoveDown or InputKind.MoveLineDown => "down",
                InputKind.MoveLeft => "left",
                InputKind.MoveRight => "right",
                InputKind.MoveToLineStart => "home",
                InputKind.MoveToLineEnd => "end",
                InputKind.DeleteForward => "delete",
                _ => null,
            };
            if (name is null && KeyCombo.FromInput(input) is { Ctrl: false, Alt: false, Win: false } combo)
            {
                var key = combo.Key;
                name = key == Key.Escape ? "escape" : key == Key.Tab ? null : key == Key.Enter ? "return"
                    : key == Key.PageUp ? "pageup" : key == Key.PageDown ? "pagedown"
                    : key == Key.Home ? "home" : key == Key.End ? "end"
                    : key == Key.Up ? "up" : key == Key.Down ? "down" : key == Key.Left ? "left" : key == Key.Right ? "right"
                    : key == Key.Backspace || key == Key.Delete ? "delete"
                    : key == Key.Space ? " "
                    : key.IsF(out var f) && f is >= 1 and <= 12 ? $"func{f}" : null;
                if (key == Key.Tab) { _pane.Output.Focus(); return; }
            }
            if (name is not null) _world.Key(name);
        }

        /// <summary>A story's save, restore, or transcript: the file
        /// dialogs, in the story's own folder until a save has been
        /// made somewhere else.</summary>
        public void AskForFile(FileAsk ask, Action<string?> answer)
        {
            _dialog = true;
            var folder = FileDialogs.StartFolder(_saveFolder, Path.GetDirectoryName(_path), FileDialogs.Documents);
            void Answer(string? path)
            {
                _dialog = false;
                if (path is not null) _saveFolder = Path.GetDirectoryName(path);
                answer(path);
            }
            if (ask.Write)
            {
                var suffix = ask.Kind switch { "save" => ".glksave", "transcript" or "command" => ".txt", _ => ".glkdata" };
                _files.PushSaveFile(folder, Path.GetFileNameWithoutExtension(_path ?? "story") + suffix, Answer);
            }
            else _files.PushOpenFile(folder, Answer);
        }

        // ── Sounds and buffers ──

        private void Play(ClientMessage.Play play)
        {
            if (_mudFile?.Sounds is not { Length: > 0 } folder)
            {
                // Once: the world is asking for sounds and has nowhere
                // to play them from, which silence would not explain.
                if (!_soundHint) _pane.Append("No sound folder is set. Sound Folder in the palette chooses one.");
                _soundHint = true;
                return;
            }
            // A sound the pack lacks is skipped: packs are often partial.
            if (ClientMessage.Resolve(folder, play.Name) is not { } path) return;
            try { _context.PlayOneShot(path, 1f, play.Volume / 100f, play.Pan / 100f); }
            catch (Exception) { /* No device, or a file it will not open. */ }
        }

        private void FileLine(ClientMessage.Buffer buffer)
        {
            var at = _buffers.FindIndex(b => string.Equals(b.Name, buffer.Name, StringComparison.OrdinalIgnoreCase));
            if (at < 0)
            {
                at = _buffers.Count;
                _buffers.Add((buffer.Name, new List<string>()));
                if (_bufferTabs is not null) ShowBuffer(at);
            }
            _lastBuffer = at;
            var lines = _buffers[at].Lines;
            lines.Add(buffer.Text);
            var trim = lines.Count > BufferLines;
            if (trim) lines.RemoveAt(0);
            if (_bufferTabs is null) return;
            // An open dialog follows; the cursor stays on its line.
            _bufferLists[at].Add(buffer.Text);
            if (trim) _bufferLists[at].RemoveAt(0);
        }

        private void BuffersDialog()
        {
            if (_buffers.Count == 0) { App.Announce("No buffers."); return; }
            _dialog = true;
            var dialog = App.OpenDialog();
            _bufferTabs = new TabControl(dialog, "Buffers");
            for (var i = 0; i < _buffers.Count; i++) ShowBuffer(i);
            // Opens on the buffer written last, which is the likeliest
            // reason to have asked.
            _bufferTabs.ActiveIndex = _lastBuffer;
            dialog.Closed += () => { _dialog = false; _bufferTabs = null; _bufferLists.Clear(); };
            _bufferTabs.Focus();
            dialog.AnnounceOpened();
        }

        /// <summary>A tab for the buffer at the index, the newest at the
        /// end of the dialog's tabs: its lines oldest first, as the
        /// transcript is, with the cursor on the newest.</summary>
        private void ShowBuffer(int index)
        {
            var (name, lines) = _buffers[index];
            var list = new ListBox(_bufferTabs!.AddTab(name).Panel!, "Messages", lines);
            list.SelectedIndex = lines.Count - 1;
            _bufferLists.Add(list);
        }

        private void SoundFolder()
        {
            _dialog = true;
            _files.PushPickFolder(FileDialogs.StartFolder(_mudFile!.Sounds, Folder()), path =>
            {
                _dialog = false;
                if (path is null) return;
                _mudFile = _mudFile! with { Sounds = path };
                if (Mud is { } mud) mud.File = _mudFile;
                // Part of the world file: written now when there is
                // one, and with the first save otherwise.
                if (_path is not null) SaveTo(_path);
            });
        }

        private void Tick()
        {
            // Read live, so the Settings screen's toggle applies to a
            // world already running. Announcements only: the lines.
            _context.Hosted.AnnouncesInBackground = _settings.SpeakInBackground;
            _world?.Tick();
        }

        // ── Files ──

        private string Folder() => FileDialogs.StartFolder(
            Path.GetDirectoryName(_path), _settings.LastFolder, FileDialogs.Documents);

        private void Open()
        {
            _dialog = true;
            _files.PushOpenFile(Folder(), path =>
            {
                _dialog = false;
                if (path is null) return;
                // A file opens its own world; an active connection stays intact.
                _context.Shell.Spawn(ProgramName, path);
            });
        }

        /// <summary>Adopt a world file: the world, its path, and the
        /// task name. Null on success, else the line to append.</summary>
        private string? Load(string path)
        {
            try
            {
                _mudFile = WorldFile.Open(path);
                _path = Path.GetFullPath(path);
                Remember(_path);
                NameTask();
                return null;
            }
            catch (Exception e) when (FileError(e)) { return $"Couldn't open world: {e.Message}"; }
        }

        /// <summary>Adopt a story file: its path, its world, and the
        /// task name. Null on success, else the line to append.</summary>
        private string? LoadStory(string path)
        {
            _path = Path.GetFullPath(path);
            _context.Hosted.Name = $"{Path.GetFileNameWithoutExtension(path)}, Intfic";
            if (!File.Exists(_path)) return "Couldn't open story: the file is not there.";
            if (Interpreters.For(_path) is null) return "Couldn't open story: it is in no format Intfic plays.";
            Remember(_path);
            _world = new StoryWorld(this, _path, _launch);
            return null;
        }

        private static bool FileError(Exception e) => e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException;

        private void Save(bool saveAs)
        {
            if (_mudFile is null) return;
            if (!saveAs && _path is not null) { SaveTo(_path); return; }
            _dialog = true;
            var suggested = string.Concat(_mudFile.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)) + ".mud";
            _files.PushSaveFile(Folder(), _path is null ? suggested : Path.GetFileName(_path), path =>
            {
                _dialog = false;
                if (path is null) return;
                var final = Path.GetFileName(path).Contains('.') ? path : path + ".mud";
                // The picker checked the name as typed. Adding the extension
                // must not bypass confirmation for the actual destination.
                if (final != path && File.Exists(final))
                {
                    _dialog = true;
                    App.Confirm($"{Path.GetFileName(final)} already exists. Overwrite?",
                        () => { _dialog = false; SaveTo(final); }, () => _dialog = false);
                }
                else SaveTo(final);
            });
        }

        private void SaveTo(string path)
        {
            try
            {
                _mudFile!.Save(path);
                _path = Path.GetFullPath(path);
                Remember(_path);
                _index.ApplyCreate(_path, isDirectory: false);
                App.Announce("Saved.");
            }
            catch (Exception e) when (FileError(e)) { App.Announce($"Couldn't save world: {e.Message}"); }
        }

        private void Remember(string path)
        {
            _settings.LastFolder = Path.GetDirectoryName(path) ?? "";
            _context.Shell.Recency.Touch(path, isDirectory: false);
        }
    }
}
