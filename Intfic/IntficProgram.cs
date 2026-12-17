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
    public static ProgramDefinition Create(FileIndexService index) => Create(index, (h, p) => new MudSession(h, p));

    internal static ProgramDefinition Create(FileIndexService index, Func<string, int, IMudSession> connect) => new()
    {
        Name = ProgramName,
        Tagline = "Interactive fiction and MUDs",
        SettingsKey = "intfic",
        Capabilities = [new Capability.OpensFiles("mud"), new Capability.DeclaresSettings(DeclareSettings)],
        Build = context => _ = new Instance(context, index, connect),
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

    private sealed class Instance
    {
        private readonly ProgramContext _context;
        private readonly FileIndexService _index;
        private readonly Func<string, int, IMudSession> _connect;
        private readonly ConsolePane _pane;
        private readonly FileDialogs _files;
        private readonly IntficSettings _settings;
        private WorldFile? _world;
        private string? _path;
        private IMudSession? _session;
        private Telnet? _telnet;
        private bool _connected, _dialog, _privateSubmission;
        private ulong _lastData;
        // The server's named buffers (ClientMessage.Buffer), in the
        // order each was first written, kept across reconnects.
        private readonly List<(string Name, List<string> Lines)> _buffers = new();
        private int _lastBuffer;
        private TabControl? _bufferTabs;
        private readonly List<ListBox> _bufferLists = new();
        private bool _soundHint;
        // Automatic reconnection: when the next attempt is due, how
        // long the wait before it was, and whether the session in
        // hand is such an attempt, which says nothing until it lands.
        private ulong? _retryAt;
        private ulong _retryDelay;
        private bool _retrying;
        internal const ulong FirstRetryMs = 3000, LongestRetryMs = 60000;
        private SruiApp App => _context.App;

        public Instance(ProgramContext context, FileIndexService index, Func<string, int, IMudSession> connect)
        {
            _context = context;
            _index = index;
            _connect = connect;
            _pane = new ConsolePane(App) { HostClaims = context.Shell.HostClaims, StripAnsi = false };
            _files = new FileDialogs(App, index, context.Shell.Bindings);
            _settings = context.Settings(IntficJson.Default.IntficSettings);
            _pane.Submitted += Submit;
            context.Hosted.Closed += () => _session?.Dispose();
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
            // A world file names the task now, so the spawn announces
            // it; the connect itself waits one tick so its transcript
            // lines follow the name and focus rather than precede them.
            var failure = Load(path);
            var start = App.StartTicker(1);
            start.Tick += () =>
            {
                start.Stop();
                if (failure is not null) _pane.Append(failure);
                else Connect();
            };
        }

        private void Commands()
        {
            void Add(string name, Action execute, Func<bool> enabled, KeyCombo? binding = null, string category = "Connection", string? description = null) =>
                _context.AppCommands.Add(new Command { Name = name, Category = category, Execute = execute,
                    Enabled = () => !_dialog && enabled(), Binding = binding, Description = description });
            Add("Connect", () => WorldDialog(connect: true), () => _session is null);
            Add("Disconnect", () => Disconnect(true), () => _session is not null || _retryAt is not null);
            Add("Reconnect", () => Connect(), () => _world is not null);
            Add("Edit World", () => WorldDialog(connect: false), () => _world is not null,
                description: "The address, name, login commands, and automatic reconnection");
            Add("Send Privately", () =>
            {
                _privateSubmission = true;
                _pane.SubmitWithoutHistory();
            }, () => _connected, KeyCombo.CtrlShift(Key.Enter), description: "Omits the submission from command history and the transcript");
            Add("Save", () => Save(false), () => _world is not null, KeyCombo.WithCtrl(Key.Char('s')), "File");
            Add("Save As", () => Save(true), () => _world is not null, KeyCombo.CtrlShift(Key.Char('s')), "File");
            Add("Open", Open, () => true, KeyCombo.WithCtrl(Key.Char('o')), "File");
            Add("Sound Folder", SoundFolder, () => _world is not null, category: "File",
                description: "The folder this world's sounds are played from");
            Add("Buffers", BuffersDialog, () => true, KeyCombo.WithCtrl(Key.Char('b')), "World",
                "What the world filed under each of its buffers, such as a channel");
        }

        /// <summary>The world's details, for connecting to it or for
        /// changing them under a connection that stays as it is: an
        /// edit applies from the next connect, and is written at once
        /// when the world has a file.</summary>
        private void WorldDialog(bool connect)
        {
            _dialog = true;
            var dialog = App.OpenDialog();
            var host = new EditBox(dialog, "Host", _world?.Host ?? "");
            var port = new EditBox(dialog, "Port", (_world?.Port ?? 4000).ToString());
            var name = new EditBox(dialog, "MUD name", _world?.Name ?? "");
            var login = new EditBox(dialog, "Login commands", _world?.Login ?? "", multiline: true)
            { Description = "Sent when the world connects, one command a line. Saved in the world file as typed." };
            var reconnect = new CheckBox(dialog, "Reconnect automatically", _world?.Reconnect ?? false);
            var accept = new Button(dialog, connect ? "Connect" : "Save");
            var cancel = new Button(dialog, "Cancel");
            accept.Activated += () =>
            {
                if (!int.TryParse(port.Text, out var number))
                { App.Announce("Port must be between 1 and 65535."); return; }
                var world = (_world ?? new WorldFile()) with
                {
                    Host = host.Text.Trim(), Port = number, Name = name.Text.Trim(),
                    Login = login.Text.ReplaceLineEndings("\n").Trim('\n'), Reconnect = reconnect.Checked,
                };
                try { world.Validate(); }
                catch (InvalidDataException e) { App.Announce(e.Message); return; }
                _world = world;
                if (connect) Connect();
                else
                {
                    NameTask();
                    // Turning reconnection off calls off one that is waiting.
                    if (!world.Reconnect) { _retryAt = null; _retrying = false; }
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

        private void NameTask() => _context.Hosted.Name = $"{_world!.Name}, Intfic";

        /// <summary>Connect to the world, dropping any connection in
        /// hand. A retry is an automatic reconnection's attempt: it
        /// keeps the wait it has reached and is not announced.</summary>
        private void Connect(bool retry = false)
        {
            if (_world is null) return;
            Disconnect(false);
            _retrying = retry;
            if (!retry) _retryDelay = 0;
            NameTask();
            _telnet = new Telnet(Send, Line, remoteEcho =>
            {
                // The server taking echo means a password prompt: the
                // input becomes a password field for the duration, and
                // nothing typed under it is kept.
                if (!remoteEcho && !_pane.RecordHistory) _pane.ClearInput();
                _pane.RecordHistory = !remoteEcho;
                _pane.Input.Password = remoteEcho;
            });
            _session = _connect(_world.Host, _world.Port);
            if (!retry) _pane.Append("Connecting...");
        }

        private void Disconnect(bool announce)
        {
            _session?.Dispose();
            _session = null;
            _telnet?.Finish();
            _telnet = null;
            _connected = false;
            _retryAt = null;
            _retrying = false;
            if (!_pane.RecordHistory) _pane.ClearInput();
            _pane.RecordHistory = true;
            _pane.Input.Password = false;
            if (announce) _pane.Append("Disconnected.");
        }

        private void Send(byte[] bytes)
        {
            if (_session is null || !_session.Send(bytes))
                throw new IOException("Couldn't send: connection closed or send queue full.");
        }

        private void Submit(string text)
        {
            var privately = _privateSubmission;
            _privateSubmission = false;
            if (!_connected) { App.Announce("Not connected."); return; }
            try
            {
                Send(Telnet.EncodeLine(text));
                if (!privately && _pane.RecordHistory && text.Length > 0) _pane.Append("> " + text, speak: false);
            }
            catch (IOException e) { Disconnect(false); _pane.Append(e.Message); }
        }

        /// <summary>A line from the world: one of its messages to the
        /// client, acted on and not shown, or a line of the transcript.</summary>
        private void Line(string text)
        {
            switch (ClientMessage.Parse(text))
            {
                case null: _pane.Append(text); break;
                case ClientMessage.Play play: Play(play); break;
                case ClientMessage.Buffer buffer: FileLine(buffer); break;
            }
        }

        private void Play(ClientMessage.Play play)
        {
            if (_world?.Sounds is not { Length: > 0 } folder)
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
            _files.PushPickFolder(FileDialogs.StartFolder(_world!.Sounds, Folder()), path =>
            {
                _dialog = false;
                if (path is null) return;
                _world = _world! with { Sounds = path };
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
            try
            {
                // A busy world must still yield to input and the other apps.
                for (var n = 0; n < 32 && _session is not null && _session.TryRead(out var item); n++)
                {
                    switch (item)
                    {
                        case SessionEvent.Connected:
                            _connected = true;
                            _retrying = false;
                            _retryDelay = 0;
                            _pane.Append("Connected.");
                            // Never echoed or kept: a login line holds a password.
                            foreach (var command in (_world!.Login ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                                Send(Telnet.EncodeLine(command));
                            break;
                        case SessionEvent.Data data:
                            _lastData = App.Now;
                            _telnet!.Feed(data.Bytes);
                            break;
                        case SessionEvent.Ended end:
                            // A connection that was up, or an attempt to get it
                            // back, is tried again. A first connect that fails
                            // is not: a wrong address would be retried for ever.
                            var (lost, retrying) = (_connected, _retrying);
                            Disconnect(false);
                            if (_world!.Reconnect && (lost || retrying))
                            {
                                // Said once, when it drops; the attempts are
                                // silent until one lands with "Connected."
                                if (lost) _pane.Append(end.Error is null ? "Disconnected. Reconnecting." : $"Connection lost: {end.Error}. Reconnecting.");
                                _retryDelay = _retryDelay == 0 ? FirstRetryMs : Math.Min(_retryDelay * 2, LongestRetryMs);
                                _retryAt = App.Now + _retryDelay;
                                _retrying = true;
                            }
                            else _pane.Append(end.Error is null ? "Disconnected." : $"Connection failed: {end.Error}");
                            break;
                    }
                }
                if (App.Now - _lastData >= 60) _telnet?.Flush();
                if (_retryAt is { } due && App.Now >= due) Connect(retry: true);
            }
            catch (IOException e) { Disconnect(false); _pane.Append(e.Message); }
        }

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
                _world = WorldFile.Open(path);
                _path = Path.GetFullPath(path);
                Remember(_path);
                NameTask();
                return null;
            }
            catch (Exception e) when (FileError(e)) { return $"Couldn't open world: {e.Message}"; }
        }

        private static bool FileError(Exception e) => e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException;

        private void Save(bool saveAs)
        {
            if (_world is null) return;
            if (!saveAs && _path is not null) { SaveTo(_path); return; }
            _dialog = true;
            var suggested = string.Concat(_world.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)) + ".mud";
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
                _world!.Save(path);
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
