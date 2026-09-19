using System.Text.Json;
using Lightspeed.Core;
using Lightspeed.Files;
using Srui;

[assembly: ProgramAssembly(typeof(Lightspeed.Mud.MudEntry))]

namespace Lightspeed.Mud;

public sealed class MudEntry : IProgramEntry
{
    public IEnumerable<ProgramDefinition> Programs(ProgramServices services) => [MudProgram.Create(services.Index)];
}

public static class MudProgram
{
    public const string ProgramName = "MUD";
    public static ProgramDefinition Create(FileIndexService index) => Create(index, (h, p) => new MudSession(h, p));

    internal static ProgramDefinition Create(FileIndexService index, Func<string, int, IMudSession> connect) => new()
    {
        Name = ProgramName,
        Tagline = "Telnet client for text games",
        SettingsKey = "mud",
        Capabilities = [new Capability.OpensFiles("mud")],
        Build = context => _ = new Instance(context, index, connect),
    };

    private sealed class Instance
    {
        private readonly ProgramContext _context;
        private readonly FileIndexService _index;
        private readonly Func<string, int, IMudSession> _connect;
        private readonly ConsolePane _pane;
        private readonly FileDialogs _files;
        private readonly MudSettings _settings;
        private WorldFile? _world;
        private string? _path;
        private IMudSession? _session;
        private Telnet? _telnet;
        private bool _connected, _dialog, _privateSubmission;
        private ulong _lastData;
        private SruiApp App => _context.App;

        public Instance(ProgramContext context, FileIndexService index, Func<string, int, IMudSession> connect)
        {
            _context = context;
            _index = index;
            _connect = connect;
            _pane = new ConsolePane(App) { HostClaims = context.Shell.HostClaims, StripAnsi = false };
            _files = new FileDialogs(App, index, context.Shell.Bindings);
            _settings = context.Settings(MudJson.Default.MudSettings);
            _pane.Submitted += Submit;
            context.Hosted.Closed += () => _session?.Dispose();
            Commands();
            App.StartTicker(10).Tick += Tick;
            if (context.Argument is not { Length: > 0 } path)
            {
                // Opened in Build, so the dialog's focus is the settled
                // one when the spawn's batch drains: "MUD, Host edit
                // blank", never the console underneath first. The
                // console is focused first so the dialog has a ground
                // to return to: the spawn's own EnsureFocus comes after
                // Build, and would land in the dialog's layer.
                App.EnsureFocus();
                ConnectDialog();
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
            Add("Connect", ConnectDialog, () => _session is null);
            Add("Disconnect", () => Disconnect(true), () => _session is not null);
            Add("Reconnect", Connect, () => _world is not null);
            Add("Send Privately", () =>
            {
                _privateSubmission = true;
                _pane.SubmitWithoutHistory();
            }, () => _connected, KeyCombo.CtrlShift(Key.Enter), description: "Omits the submission from command history and the transcript");
            Add("Save", () => Save(false), () => _world is not null, KeyCombo.WithCtrl(Key.Char('s')), "File");
            Add("Save As", () => Save(true), () => _world is not null, KeyCombo.CtrlShift(Key.Char('s')), "File");
            Add("Open", Open, () => true, KeyCombo.WithCtrl(Key.Char('o')), "File");
        }

        private void ConnectDialog()
        {
            _dialog = true;
            var dialog = App.OpenDialog();
            var host = new EditBox(dialog, "Host", _world?.Host ?? "");
            var port = new EditBox(dialog, "Port", (_world?.Port ?? 4000).ToString());
            var name = new EditBox(dialog, "MUD name", _world?.Name ?? "");
            var connect = new Button(dialog, "Connect");
            var cancel = new Button(dialog, "Cancel");
            connect.Activated += () =>
            {
                if (!int.TryParse(port.Text, out var number))
                { App.Announce("Port must be between 1 and 65535."); return; }
                var world = new WorldFile { Host = host.Text.Trim(), Port = number, Name = name.Text.Trim() };
                try { world.Validate(); }
                catch (InvalidDataException e) { App.Announce(e.Message); return; }
                _world = world;
                Connect();
                _dialog = false;
                dialog.Close();
            };
            cancel.Activated += () => { _dialog = false; dialog.Close(); };
            App.SetPrimary(connect);
            App.SetCancel(cancel);
            dialog.AnnounceOpened();
        }

        private void NameTask() => _context.Hosted.Name = $"{_world!.Name}, MUD";

        private void Connect()
        {
            if (_world is null) return;
            Disconnect(false);
            NameTask();
            _telnet = new Telnet(Send, text => _pane.Append(text), remoteEcho =>
            {
                // The server taking echo means a password prompt: the
                // input becomes a password field for the duration, and
                // nothing typed under it is kept.
                if (!remoteEcho && !_pane.RecordHistory) _pane.ClearInput();
                _pane.RecordHistory = !remoteEcho;
                _pane.Input.Password = remoteEcho;
            });
            _session = _connect(_world.Host, _world.Port);
            _pane.Append("Connecting...");
        }

        private void Disconnect(bool announce)
        {
            _session?.Dispose();
            _session = null;
            _telnet?.Finish();
            _telnet = null;
            _connected = false;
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

        private void Tick()
        {
            try
            {
                // A busy world must still yield to input and the other apps.
                for (var n = 0; n < 32 && _session is not null && _session.TryRead(out var item); n++)
                {
                    switch (item)
                    {
                        case SessionEvent.Connected:
                            _connected = true;
                            _pane.Append("Connected.");
                            break;
                        case SessionEvent.Data data:
                            _lastData = App.Now;
                            _telnet!.Feed(data.Bytes);
                            break;
                        case SessionEvent.Ended end:
                            Disconnect(false);
                            _pane.Append(end.Error is null ? "Disconnected." : $"Connection failed: {end.Error}");
                            break;
                    }
                }
                if (App.Now - _lastData >= 60) _telnet?.Flush();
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
