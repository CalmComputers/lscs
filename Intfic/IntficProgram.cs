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
        Create(index, (h, p) => new MudSession(h, p));

    /// <summary>What starts a story's interpreter, from where the
    /// settings say it is at the time.</summary>
    private static Func<string, IStoryProcess> Launcher(IntficSettings settings) =>
        story => Interpreters.Start(story, settings);

    internal static ProgramDefinition Create(FileIndexService index, Func<string, int, IMudSession> connect,
        Func<string, IStoryProcess>? launch = null, Func<ProgramContext, IGameCompiler>? compiler = null) => new()
    {
        Name = ProgramName,
        Tagline = "Text adventure creation and interpreter kit with MUD support",
        SettingsKey = "intfic",
        Capabilities = [new Capability.OpensFiles(["mud", "ni", "i7", "i7x", "inf", "t3m", "t", "dg", "cas", .. CalmDialogLanguage.IsHere ? ["cd"] : Array.Empty<string>(), ..Interpreters.StoryExtensions]),
            new Capability.OpensFolderTypes(["inform"]), new Capability.DeclaresSettings(DeclareSettings)],
        Build = context => _ = new Instance(context, index, connect,
            launch ?? Launcher(context.Settings(IntficJson.Default.IntficSettings)),
            compiler ?? (c => new GameCompiler(c.DataDirectory, c.Settings(IntficJson.Default.IntficSettings)))),
    };

    /// <summary>Where an interpreter is, when it is not to be ours. A
    /// path with nothing at it is kept, and said: it may be a build that
    /// has not been made yet.</summary>
    private static SettingDescriptor InterpreterPath(string title, string name, string plays, Func<string> get, Action<string> set) =>
        new SettingDescriptor.Path(
            $"{title} path",
            $"The folder to run {name} from, or the full path of a program to run in its place. It {plays}. Leave this blank to use the one that comes with Intfic.",
            Get: get,
            Set: value =>
            {
                var path = value.Trim().Trim('"');
                set(path);
                return path.Length == 0 || Interpreters.Find(name, path) is not null ? null : $"Saved, but {name} is not there.";
            })
        { Keywords = ["intfic", "interpreter", "folder", "custom", name] };

    internal static IReadOnlyList<SettingDescriptor> DeclareSettings(Shell shell)
    {
        var s = shell.Settings.Get("intfic", IntficJson.Default.IntficSettings);
        return
        [
            new SettingDescriptor.Toggle(
                "Output window still speaks new text when in other tabs",
                "Keep reading new text from your stories and MUDs while you are using another program in Lightspeed.",
                Get: () => s.SpeakInBackground,
                Set: on => { s.SpeakInBackground = on; return null; })
            { Keywords = ["intfic", "mud", "telnet", "background", "speech"] },
            new SettingDescriptor.Toggle(
                "Autoindent",
                "When you write a game, Enter and Shift+Enter keep the indentation of the line you were on, and change it where your language expects it. When off, Enter only starts a new line, Shift+Enter keeps the same indentation, new games start with no indentation, and Control with the right and left brackets still adds or removes a tab.",
                Get: () => s.AutoIndent,
                Set: on => { s.AutoIndent = on; return null; })
            { Keywords = ["intfic", "autoindent", "automatic", "indentation", "tabs", "inform", "tads", "dialog", "editor"] },
            new SettingDescriptor.Toggle(
                "Autocomplete in lock mode",
                "When you write a game, Intfic suggests names from your game and its library once you have typed three letters of one. You hear the rest of the name. Tab puts it in and says what to type next, Up and Down Arrow go through the others, and Escape stops the suggestions for that word. Inside the parentheses of a call, you also hear what goes there, and Tab before the closing one goes past it. F1 reads more about a name, with or without this setting. This works while the source's keys are locked, which Control+Shift+Space does when you are in it.",
                Get: () => s.Autocomplete,
                Set: on => { s.Autocomplete = on; return null; })
            { Keywords = ["intfic", "autocomplete", "completion", "suggestions", "lock", "names", "tab", "editor"] },
            new SettingDescriptor.Toggle(
                "Start games quietly",
                "When you run a game you are writing, the first thing you hear is the game itself. You still move to the console, but Intfic doesn't say that it is compiling or that you have moved. Errors and warnings are always read.",
                Get: () => s.QuietRun,
                Set: on => { s.QuietRun = on; return null; })
            { Keywords = ["intfic", "compiling", "run", "f5", "console", "quiet", "silent", "speech", "editor"] },
            new SettingDescriptor.PathList(
                "Extra Inform 7 extension folders",
                "More places to look for the extensions your Inform 7 games include. Each folder needs an Extensions folder in it, with a folder for each author. A game's own extensions are used first, then the ones in the Inform folder in your documents, and then these.",
                Get: () => s.ExtensionFolders,
                Add: path => AddExtensionFolder(s, path),
                Remove: path =>
                {
                    s.ExtensionFolders = [.. s.ExtensionFolders.Where(f => !f.Equals(path, StringComparison.OrdinalIgnoreCase))];
                    return $"Removed {path}";
                })
            { Keywords = ["intfic", "inform", "extensions", "i7x", "folders", "nest", "include"] },
            new SettingDescriptor.Toggle(
                "Remember locked keys",
                "Keep the keys of the source and of the console locked or released as you last left them, each on its own, when you open Intfic again. Control+Shift+Space locks and releases them. When off, both start released.",
                Get: () => s.RememberLocks,
                Set: on => { s.RememberLocks = on; return null; })
            { Keywords = ["intfic", "lock", "keys", "tab", "remember", "restart", "console", "source", "editor"] },
            InterpreterPath("CalmAdventure",Interpreters.CalmAdventure, "compiles and plays CalmAdventure games", () => s.CalmAdventure, p => s.CalmAdventure = p),
            InterpreterPath("Bocfel", "bocfel.exe", "plays Z-code stories", () => s.Bocfel, p => s.Bocfel = p),
            InterpreterPath("Git", Interpreters.Git, "plays Glulx stories", () => s.Git, p => s.Git = p),
            InterpreterPath("Tadsr", "tadsr.exe", "plays TADS stories", () => s.Tadsr, p => s.Tadsr = p),
            InterpreterPath("Aavm", "aavm.exe", "plays Dialog stories made for the Å-machine", () => s.Aavm, p => s.Aavm = p),
        ];
    }

    /// <summary>List another folder for Inform 7's extensions: one with
    /// an Extensions folder in it, or that folder itself.</summary>
    private static (bool Accepted, string Message) AddExtensionFolder(IntficSettings settings, string typed)
    {
        if (GameFiles.Placed("", typed.Trim().Trim('"')) is not { } path || !Path.IsPathRooted(typed.Trim().Trim('"')) || !Directory.Exists(path)) return (false, "Not a folder");
        path = Path.TrimEndingDirectorySeparator(path);
        if (Path.GetFileName(path).Equals("Extensions", StringComparison.OrdinalIgnoreCase)) path = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(Path.Combine(path, "Extensions"))) return (false, "There is no Extensions folder in it");
        if (settings.ExtensionFolders.Contains(path, StringComparer.OrdinalIgnoreCase)) return (false, "Already listed");
        settings.ExtensionFolders = [.. settings.ExtensionFolders, path];
        return (true, $"Added {path}");
    }

    /// <summary>How many lines a buffer keeps; the oldest go first.</summary>
    internal const int BufferLines = 500;

    /// <summary>How many commands triggers may send in a second; past
    /// it they are dropped, which is what stops a trigger that sets
    /// itself off.</summary>
    internal const int TriggerSendsPerSecond = 20;

    /// <summary>What opens a launch argument that is a MUD's details,
    /// as a world file holds them, rather than a path: Connect, from an
    /// instance with something in it already.</summary>
    internal const string ConnectTo = "connect:";

    /// <summary>How far a key moves a volume, in percent.</summary>
    internal const int VolumeStep = 10;

    private enum Volume { Master, Music, Effects }

    private sealed class Instance : IWorldHost
    {
        private readonly ProgramContext _context;
        private readonly FileIndexService _index;
        private readonly Func<string, int, IMudSession> _connect;
        private readonly Func<string, IStoryProcess> _launch;
        private readonly Func<ProgramContext, IGameCompiler> _compiler;
        private readonly ConsolePane _pane;
        private readonly DebugTools _tools;
        private readonly IndexTree _indexTree;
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
        public SoundPlayer Sounds { get; }
        // A MUD's music (ClientMessage.Music): one track looping, and the
        // name the world last asked for, blank for silence.
        private SoundPlayer.Voice? _music;
        private string _musicName = "";
        private string? _saveFolder;
        // Aliases and triggers: the story's own (a MUD's are in its
        // file), where they are kept, and what they have queued to send.
        private readonly RuleEngine _rules = new();
        private RuleSet _storyRules = new();
        private string? _storyRulesPath;
        private readonly Queue<string> _sends = new();
        private readonly Queue<ulong> _triggerSends = new();
        private bool _tooFastSaid;
        // The game creator, once it is open, and what was sent to the
        // game it last played: kept until the next one is sent
        // something, so a run can be replayed whatever came of it.
        private GameEditor? _editor;
        // The console's; the sources' is the editor's.
        private readonly KeyLock _lock = new();
        private readonly List<(bool Key, string Text)> _session = new();
        private bool _newSession;
        private readonly Queue<(bool Key, string Text)> _replay = new();
        private bool _replaying;
        private readonly CancellationTokenSource _closing = new();
        private SruiApp App => _context.App;
        private MudWorld? Mud => _world as MudWorld;
        private StoryWorld? Story => _world as StoryWorld;

        public Instance(ProgramContext context, FileIndexService index, Func<string, int, IMudSession> connect,
            Func<string, IStoryProcess> launch, Func<ProgramContext, IGameCompiler> compiler)
        {
            _compiler = compiler;
            _context = context;
            _index = index;
            _connect = connect;
            _launch = launch;
            _pane = new ConsolePane(App) { HostClaims = context.Shell.HostClaims, StripAnsi = false };
            // Made now, so that they come after the console whatever else
            // is opened later.
            _settings = context.Settings(IntficJson.Default.IntficSettings);
            Sounds = new SoundPlayer(context.OpenAudioChannel, () => App.Now,
                () => (_settings.MasterVolume, VolumeOf(Volume.Music), VolumeOf(Volume.Effects)));
            _indexTree = new IndexTree(App, place => _editor?.GoTo(place));
            _tools = new DebugTools(App, () => CanDebug ? Story : null, () => _dialog || _editor is { InDialog: true }, () => _settings.AutoRetype)
            {
                IsDialog = () => _editor is null ? Story is { } story && Interpreters.For(story.Story) == Interpreters.CalmDialog : _editor.Language is CalmDialogLanguage,
                ChangerOnly = () => CanDebug && Interpreters.ChangerOnly(Story!.Story),
            };
            _files = new FileDialogs(App, index, context.Shell.Bindings);
            _pane.Submitted += Submit;
            _pane.RawInput += RawKey;
            context.Hosted.Closed += () => { _closing.Cancel(); _world?.Dispose(); Sounds.Dispose(); };
            Commands();
            App.StartTicker(10).Tick += Tick;
            // By name, an empty console: the palette says what to put in it.
            if (context.Argument is { Length: > 0 } argument) Begin(argument);
        }

        /// <summary>Put something in this instance, which has nothing in
        /// it: a file, a blank game, or a MUD's details.</summary>
        private void Begin(string path)
        {
            if (GameLanguage.All.FirstOrDefault(l => l.Argument == path) is { } blank) { OpenEditor(blank, null); return; }
            if (GameLanguage.Of(path) is { } language) { OpenEditor(language, path); return; }
            // A file names the task now, so a spawn announces it; the
            // world itself starts one tick later so its transcript lines
            // follow the name and focus rather than precede them.
            var details = path.StartsWith(ConnectTo + "{", StringComparison.Ordinal);
            var story = !details && Interpreters.IsStory(path);
            var failure = details ? Adopt(path[ConnectTo.Length..]) : story ? LoadStory(path) : Load(path);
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
                    Enabled = () => !_dialog && !_tools.InDialog && _editor is not { InDialog: true } && enabled(),Binding = binding, Description = description });
            Add("Connect", () => WorldDialog(connect: true), () => true,
                description: "Enter a MUD's address, port, and name, and any commands to send when you log in, then connect to it. If you already have something open here, it keeps running, and the MUD opens in a new Intfic window.");
            Add("Disconnect", () => Mud!.Disconnect(true), () => Mud is { Active: true },
                description: "Close the connection to this MUD and stop any automatic reconnection. The output stays open so you can still read it.");
            Add("Reconnect", () => Connect(), () => _mudFile is not null,
                description: "Connect to this MUD again with the same details. If you are still connected, that connection is closed first.");
            Add("Edit World", () => WorldDialog(connect: false), () => _mudFile is not null,
                description: "Change this MUD's address, port, name, login commands, or automatic reconnection. You stay connected while you edit, and the changes take effect the next time you connect.");
            Add("Send Privately", () =>
            {
                _privateSubmission = true;
                _pane.SubmitWithoutHistory();
            }, () => Mud is { Accepting: true }, KeyCombo.CtrlShift(Key.Enter), description: "Send what you have typed without keeping it in the output or the command history. Use this for commands that contain a password.");
            Add("Save", () => Save(false), () => _mudFile is not null, KeyCombo.WithCtrl(Key.Char('s')), "File",
                "Save this MUD's connection details, login commands, sound folder, aliases, and triggers to a world file. Opening that file connects you again.");
            Add("Save As", () => Save(true), () => _mudFile is not null, KeyCombo.CtrlShift(Key.Char('s')), "File",
                "Save this MUD's details to a new world file, and use that file from now on");
            Add("Open", Open, () => true, KeyCombo.WithCtrl(Key.Char('o')), "File",
                "Open a story, a saved MUD, or the source of a game you are writing. If you already have something open here, it keeps running, and the file opens in a new Intfic window.");
            Add("Sound Folder", SoundFolder, () => _mudFile is not null, category: "File",
                description: "Choose the folder that holds this MUD's sound pack. Sounds and music the MUD asks for are played from there.");
            Add("Restart Story", () => { _sends.Clear(); Story!.Start(); }, () => Story is { Running: false }, category: "World",
                description: "Play the story again from the beginning. This is available once the story has ended; to start over before then, type restart.");
            Add("Status Line", ReadStatus, () => true, KeyCombo.WithCtrl(Key.Char('i')), "World",
                "Read the line a story keeps at the top of its screen. It usually gives your location, and often your score and the number of turns you have taken.");
            foreach (var language in GameLanguage.All.DistinctBy(l => l.Argument))
                Add(language.CommandName, () => ShowEditor(language), () => true, category: "Game Creator", description: language.CommandDescription);
            Add("Debug Tools", ToggleTools, () => true, KeyCombo.WithCtrl(Key.Char('d')), "Game Creator",
                $"Show or hide the debug tools for a {DebugTools.Games} game, after the console. The Information Changer lists everything in the game and lets you change it, the Opcode Log{(CalmDialogLanguage.IsHere ? ", or Query Log in CalmDialog," : "")} says what your last turn did, the Mock Command Parser says how the game would read a command, and the Executor runs a line of code. A Z-machine or Glulx game has only the Information Changer. For an Inform 7 game, this shows or hides the index as well.");
            Add("Go to Index", () => { if (!_indexTree.Hidden || PopUpIndex()) _indexTree.Focus(); }, () => _editor?.Language is Inform7Language, KeyCombo.WithAlt(Key.Char('d')), "Navigation",
                "Go to the index of the Inform 7 game you are writing: a tree of its rooms, actions, rules, kinds, and scenes, where Enter goes to the source of each. This opens the index if it is packed away.");
            Add("Go to Input", () => _pane.Input.Focus(), () => true, KeyCombo.WithAlt(Key.Char('i')), "Navigation",
                "Go to the box where you type commands");
            Add("Go to Output", () => _pane.Output.Focus(), () => true, KeyCombo.WithAlt(Key.Char('o')), "Navigation",
                "Go to the text of your story or MUD");
            Add("Go to Source", () => _editor!.Source.Focus(), () => _editor is not null, KeyCombo.WithAlt(Key.Char('s')), "Navigation",
                "Go to the source of the game you are writing");
            Add("Go to Files", () => _editor!.FocusFiles(), () => _editor is not null, KeyCombo.WithAlt(Key.Char('f')), "Navigation",
                "Go to the list of files in the game you are writing");
            Add("Go to Information Changer", () => GoToTool(_tools.Changer), () => true, KeyCombo.WithAlt(Key.Char('c')), "Navigation",
                $"Go to the list of everything in a {DebugTools.ChangerGames} game, where you can change it. This opens the debug tools if they are packed away.");
            Add("Go to Mock Command Parser", () => GoToTool(_tools.Parser), () => true, KeyCombo.WithAlt(Key.Char('m')), "Navigation",
                $"Go to the box that says how a {DebugTools.Games} game would read a command, without playing it. This opens the debug tools if they are packed away.");
            Add("Go to Executor", () => GoToTool(_tools.Executor), () => true, KeyCombo.WithAlt(Key.Char('e')), "Navigation",
                $"Go to the box that runs a line of code in a {DebugTools.Games} game. This opens the debug tools if they are packed away.");
            // Posted, so that from the palette it is once that has closed
            // and the focus is back where the user was.
            Add("Lock Keys", () => App.Post(() =>
            {
                var here = _editor?.LockHere ?? _lock;
                here.On = !here.On;
                if (here == _lock) _settings.ConsoleLocked = here.On;
                else _settings.SourceLocked = here.On;
                App.Announce(here.On ? "Lock" : "Release");
            }), () => true, KeyCombo.CtrlShift(Key.Space), "Navigation",
                "Keep Tab and Shift+Tab from leaving the box you are in, or let them again. The source of a game you are writing and the console each have a lock of their own. While the source is locked, they indent instead, and autocomplete works if you turn it on in Settings. While the console is locked, Tab goes to a story that is waiting for a key.");
            // The rest of a key is the story's in Key mode, Tab with it.
            _lock.On = _settings.RememberLocks && _settings.ConsoleLocked;
            App.InputFilter = input => _lock.On && !_pane.RawMode && App.FocusedWidget == _pane.Input
                && input.Kind is InputKind.NavigateNext or InputKind.NavigatePrev;
            Add("Auto Retype", () =>
            {
                _settings.AutoRetype = !_settings.AutoRetype;
                App.Announce(_settings.AutoRetype ? "Auto retype on" : "Auto retype off");
            }, () => true, KeyCombo.WithCtrl(Key.Enter), "World",
                "Turn auto retype on or off. While it is on, pressing Enter without typing anything sends your last command again, and the Executor keeps the line you ran so that you can run it again.");
            Add("Compile Image", CompileImage, () => true, category: "Game Creator",
                description: "Compile a CalmAdventure library of your own to an image, which is kept beside it. Games that begin by using the library then compile faster. If you change the library later, the image is brought up to date the next time you compile a game with it.");
            Add("Local Aliases", () => AliasesDialog(everywhere: false), HasWorld, category: "World",
                description: "Create short commands that send longer ones, for this story or MUD only. For example, k could send kill, or one word could send several commands in a row. If a global alias matches the same command, the local one is used.");
            Add("Global Aliases", () => AliasesDialog(everywhere: true), () => true, category: "World",
                description: "Create short commands that send longer ones, for every story and MUD you play. For example, i could send inventory wherever you are.");
            Add("Triggers", () => TriggersDialog(), HasWorld, category: "World",
                description: "Choose what happens when a certain line of text arrives. A trigger can hide the line, stop it from being spoken, or replace it with your own text. It can also play a sound, copy the line to a buffer, or send commands for you.");
            Add("Quieter", () => Turn(Volume.Master, -VolumeStep), () => true, KeyCombo.WithCtrl(Key.F(9)), "World",
                "Turn all sound and music in Intfic down by 10%, for every story and MUD");
            Add("Louder", () => Turn(Volume.Master, VolumeStep), () => true, KeyCombo.WithCtrl(Key.F(10)), "World",
                "Turn all sound and music in Intfic up by 10%, for every story and MUD");
            Add("Music Quieter", () => Turn(Volume.Music, -VolumeStep), () => true, KeyCombo.Plain(Key.F(9)), "World",
                "Turn music down by 10%. Other sounds stay at the same volume. A MUD has a music volume of its own, saved with the world, and all your stories share one.");
            Add("Music Louder", () => Turn(Volume.Music, VolumeStep), () => true, KeyCombo.Plain(Key.F(10)), "World",
                "Turn music up by 10%. Other sounds stay at the same volume. A MUD has a music volume of its own, saved with the world, and all your stories share one.");
            Add("Effects Quieter", () => Turn(Volume.Effects, -VolumeStep), () => true, KeyCombo.WithShift(Key.F(9)), "World",
                "Turn sound effects down by 10%. Music stays at the same volume. A MUD has an effects volume of its own, saved with the world, and all your stories share one.");
            Add("Effects Louder", () => Turn(Volume.Effects, VolumeStep), () => true, KeyCombo.WithShift(Key.F(10)), "World",
                "Turn sound effects up by 10%. Music stays at the same volume. A MUD has an effects volume of its own, saved with the world, and all your stories share one.");
            Add("Buffers", BuffersDialog, () => true, KeyCombo.WithCtrl(Key.Char('b')), "World",
                "Read back messages sorted by where they came from, with a tab for each chat channel or other group. The MUD sorts some of these itself, and your triggers can add more.");
        }

        /// <summary>The MUD's details, for connecting to it or for
        /// changing them under a connection that stays as it is: an
        /// edit applies from the next connect, and is written at once
        /// when the world has a file.</summary>
        private void WorldDialog(bool connect)
        {
            _dialog = true;
            // Connect is for another MUD when there is something here.
            var elsewhere = connect && !IsEmpty;
            var now = elsewhere ? null : _mudFile;
            var dialog = App.OpenDialog();
            var host = new EditBox(dialog, "Host", now?.Host ?? "");
            var port = new EditBox(dialog, "Port", (now?.Port ?? 4000).ToString());
            var name = new EditBox(dialog, "MUD name", now?.Name ?? "");
            var login = new EditBox(dialog, "Login commands", now?.Login ?? "", multiline: true)
            { Description = "These are sent each time you connect. Put each command on its own line. They are saved in the world file as plain text, including any password." };
            var reconnect = new CheckBox(dialog, "Reconnect automatically", now?.Reconnect ?? false);
            var accept = new Button(dialog, connect ? "Connect" : "Save");
            var cancel = new Button(dialog, "Cancel");
            accept.Activated += () =>
            {
                if (!int.TryParse(port.Text, out var number))
                { App.Announce("Port must be between 1 and 65535."); return; }
                var world = (now ?? new WorldFile()) with
                {
                    Host = host.Text.Trim(), Port = number, Name = name.Text.Trim(),
                    Login = login.Text.ReplaceLineEndings("\n").Trim('\n'), Reconnect = reconnect.Checked,
                };
                try { world.Validate(); }
                catch (InvalidDataException e) { App.Announce(e.Message); return; }
                if (elsewhere)
                {
                    _dialog = false;
                    _context.Shell.Spawn(ProgramName, ConnectTo + JsonSerializer.Serialize(world, IntficJson.Default.WorldFile));
                    dialog.Close();
                    return;
                }
                _mudFile = world;
                ApplyRules();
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

        /// <summary>Whether this instance has nothing in it yet.</summary>
        private bool IsEmpty => _world is null && _mudFile is null && _editor is null && _path is null;

        /// <summary>Adopt a MUD's details, sent from another instance.
        /// Null on success, else the line to append.</summary>
        private string? Adopt(string details)
        {
            try { _mudFile = JsonSerializer.Deserialize(details, IntficJson.Default.WorldFile)!; }
            catch (JsonException e) { return $"Couldn't open world: {e.Message}"; }
            NameTask();
            ApplyRules();
            return null;
        }

        // ── The game creator ──

        /// <summary>To the game creator: here when this instance has
        /// nothing in it, else in one of its own.</summary>
        private void ShowEditor(GameLanguage language)
        {
            if (_editor?.Language.Argument == language.Argument) _editor.Source.Focus();
            else if (IsEmpty)
                // Once the palette that asked has closed: a widget made
                // under a dialog is its, and goes with it.
                App.Post(() => { if (_editor is null) OpenEditor(language, null); });
            else _context.Shell.Spawn(ProgramName, language.Argument);
        }

        private void OpenEditor(GameLanguage language, string? path)
        {
            _editor = new GameEditor(_context, _index, _files, _settings, _compiler(_context), language, _pane, PlayBuild)
            { Debugging = () => _tools.Shown };
            _editor.Indexed += () => { if (!_indexTree.Hidden) _indexTree.Show(_editor.Index!); };
            var failure = path is null ? null : _editor.Open(path);
            _editor.Source.Focus();
            if (failure is not null) App.Announce(failure);
            // A new game: what it starts from, then its settings.
            if (path is null) _editor.ChooseTemplate();
        }

        /// <summary>Play what the game creator just built, in place of
        /// the build before it. Moved to its own name first, and only
        /// once the old interpreter has let go of it.</summary>
        private void PlayBuild(string built, string story, bool replay)
        {
            _world?.Dispose();
            _world = null;
            _sends.Clear();
            _replay.Clear();
            _replaying = false;
            try
            {
                File.Move(built, story, overwrite: true);
                File.Delete(GameNames.Beside(story));
                if (File.Exists(GameNames.Beside(built))) File.Move(GameNames.Beside(built), GameNames.Beside(story));
            }
            catch (Exception e) when (FileError(e)) { App.Announce($"Couldn't start the game: {e.Message}"); return; }
            _path = story;
            // Saved games go beside the project, not among its builds.
            _saveFolder ??= _editor!.Folder;
            _status = [];
            _pane.Output.Text = "";
            _pane.Output.Suppress(Fields.Value, Fields.SelectedText);
            AdoptStory();
            _newSession = true;
            if (replay) foreach (var sent in _session) _replay.Enqueue(sent);
            _replaying = _replay.Count > 0;
            Story!.Start();
        }

        /// <summary>Show the index, or say why not.</summary>
        private bool PopUpIndex()
        {
            if (_editor?.Index is not { } index)
            {
                App.Announce("There is no index until your game has compiled. F5 compiles it.");
                return false;
            }
            _indexTree.Show(index);
            _indexTree.Hidden = false;
            return true;
        }

        private void ToggleTools()
        {
            if (_editor?.Language is Inform7Language)
            {
                // The index, and for a Z-machine game that is being played,
                // the Information Changer too.
                static string Both(bool index, bool tools) => index && tools ? "index and debug tools" : index ? "index" : "debug tools";
                if (!_indexTree.Hidden || _tools.Shown)
                {
                    App.Announce("Packed away " + Both(!_indexTree.Hidden, _tools.Shown));
                    _indexTree.Hidden = true;
                    _tools.PackAway();
                    return;
                }
                var tools = CanDebug;
                if ((_editor.Index is not null || !tools) && !PopUpIndex()) return;
                if (tools) _tools.PopUp();
                App.Announce("Popped up " + Both(!_indexTree.Hidden, tools));
                return;
            }
            if (_tools.Shown)
            {
                _tools.PackAway();
                App.Announce("Packed away debug tools");
                return;
            }
            if (!PopUpTools()) return;
            // CalmDialog's Glulx has nothing to ask about: its evaluator does.
            App.Announce(Story is not null && !CanDebug
                ? "Popped up debug tools. Press F5 to start your game again with them." : "Popped up debug tools");
        }

        /// <summary>Whether the debug tools can ask about the game being
        /// played. What they show of a CalmDialog one is its evaluator's, and not
        /// what is in the Glulx that it is compiled to without them.</summary>
        private bool CanDebug => Story is { CanDebug: true } story
            && !(_editor?.Language is CalmDialogLanguage && Interpreters.ChangerOnly(story.Story));

        /// <summary>Show the debug tools, or say why not.</summary>
        private bool PopUpTools()
        {
            if (_editor?.Language is not CalmDialogLanguage
                && (Story is { } story ? !story.CanDebug : _editor?.Language is not CalmAdventureLanguage))
            {
                App.Announce(Story is null && _editor?.Language is Inform6Language or Inform7Language or DialogLanguage
                    ? "Press F5 to start your game first."
                    : Story is { Running: true } other && Interpreters.CanDebug(other.Story)
                    ? "The interpreter that is playing this game has nothing to tell the debug tools."
                    : "The debug tools need a game, and don't work with TADS or the \u00c5-machine.");
                return false;
            }
            _tools.PopUp();
            return true;
        }

        /// <summary>To one of the debug tools, popping them up first if
        /// need be: landing on it says that they are there.</summary>
        private void GoToTool(Widget tool)
        {
            if (tool != _tools.Changer && CanDebug && Interpreters.ChangerOnly(Story!.Story))
            {
                App.Announce("Z-machine and Glulx games only have the Information Changer.");
                return;
            }
            if (_tools.Shown || PopUpTools()) tool.Focus();
        }

        /// <summary>Ask for a library and compile it on a worker. What came
        /// of it goes in the console, where a list of mistakes can be read.</summary>
        private void CompileImage()
        {
            _dialog = true;
            _files.PushOpenFile(Folder(), path =>
            {
                _dialog = false;
                if (path is null) return;
                if (!path.EndsWith(".cai", StringComparison.OrdinalIgnoreCase)) { App.Announce("Choose a library, which ends in .cai."); return; }
                App.Announce("Compiling");
                var work = Task.Run(() => GameCompiler.CompileImage(path, _settings, _closing.Token), CancellationToken.None);
                var ticker = App.StartTicker(50);
                ticker.Tick += () =>
                {
                    if (!work.IsCompleted) return;
                    ticker.Stop();
                    if (work.IsCompletedSuccessfully) _pane.Append(work.Result);
                };
            });
        }

        /// <summary>Everything the reader, an alias, or a trigger sends,
        /// kept for a replay while a game is being made.</summary>
        private void SendLine(IWorld world, string text)
        {
            Record(key: false, text);
            world.Submit(text);
        }

        private void SendKey(string key)
        {
            if (Story is { WantsKey: true }) Record(key: true, key);
            _world!.Key(key);
        }

        private void Record(bool key, string text)
        {
            if (_editor is null) return;
            if (_newSession) _session.Clear();
            _newSession = false;
            _session.Add((key, text));
        }

        /// <summary>The next of a replay, when the story wants it. Its
        /// lines go unspoken until the answer to the last. A story that
        /// wants a key where it had a command, or the other way about,
        /// has gone another way, and the replay ends there.</summary>
        private void Replay()
        {
            if (_replay.Count == 0 || Story is not { } story) return;
            if (!story.Running) { _replay.Clear(); _replaying = false; return; }
            if (!story.Accepting && !story.WantsKey) return;
            var (key, text) = _replay.Peek();
            if (key != story.WantsKey)
            {
                _replay.Clear();
                _replaying = false;
                App.Announce("Replay stopped.");
                return;
            }
            _replay.Dequeue();
            _replaying = _replay.Count > 0;
            if (key) SendKey(text); else SendLine(story, text);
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
            _sends.Clear();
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
            // Auto retype: nothing typed is the last command again. Not at
            // a password, where nothing is a password too.
            if (text.Length == 0 && !privately && _settings.AutoRetype && _input == InputMode.Line && _pane.History.Count > 0)
                text = _pane.History[^1];
            if (_rules.Expand(text) is { } commands)
            {
                // An alias: what it sends waits its turn, one command a
                // line the world takes. A story echoes each itself.
                foreach (var command in commands) _sends.Enqueue(command);
                Pump();
            }
            else SendLine(world, text);
            if (!world.EchoesInput && !privately && _input == InputMode.Line && text.Length > 0)
                _pane.Append("> " + text, speak: false);
        }

        /// <summary>Send what aliases and triggers queued, as the world
        /// takes it: a MUD all at once, a story a command a turn.</summary>
        private void Pump()
        {
            while (_sends.Count > 0 && _world is { Accepting: true } world)
                SendLine(world, _sends.Dequeue());
        }

        // ── IWorldHost ──

        public ulong Now => App.Now;

        /// <summary>A line from the world: one of its messages to the
        /// client, acted on and not shown, or a line of the transcript.</summary>
        public void Line(string text)
        {
            switch (ClientMessage.Parse(text))
            {
                case null: Triggered(text); break;
                case ClientMessage.Play play: Play(play); break;
                case ClientMessage.Buffer buffer: FileLine(buffer); break;
                case ClientMessage.Music music: PlayMusic(music.Name); break;
            }
        }

        /// <summary>A line of the world's through the first trigger it
        /// matches, the world's own before those for every world.</summary>
        private void Triggered(string text)
        {
            if (_rules.Match(text) is not var (trigger, match))
            {
                _pane.Append(text, speak: !_replaying);
                return;
            }
            var shown = trigger.Show == Showing.Replaced ? Patterns.Expand(trigger.Replacement, match) : text;
            switch (trigger.Show)
            {
                case Showing.Spoken or Showing.Replaced: _pane.Append(shown, speak: !_replaying); break;
                case Showing.Silent: _pane.Append(shown, speak: false); break;
            }
            if (trigger.Buffer.Length > 0)
                FileLine(new ClientMessage.Buffer(Patterns.Expand(trigger.Buffer, match), shown));
            // What it sent last time is in the replay already.
            if (_replaying) return;
            if (trigger.Sound.Length > 0) PlayFile(Patterns.Expand(trigger.Sound, match));
            foreach (var command in Patterns.Commands(Patterns.Expand(trigger.Send, match)))
            {
                while (_triggerSends.Count > 0 && Now - _triggerSends.Peek() >= 1000) _triggerSends.Dequeue();
                if (_triggerSends.Count >= TriggerSendsPerSecond)
                {
                    if (!_tooFastSaid) _pane.Append("Triggers sending too fast.");
                    _tooFastSaid = true;
                    continue;
                }
                if (_triggerSends.Count == 0) _tooFastSaid = false;
                _triggerSends.Enqueue(Now);
                _sends.Enqueue(command);
            }
        }

        /// <summary>A trigger's sound: a file named whole, or one inside
        /// the world's sound folder, or the story's own folder.</summary>
        private void PlayFile(string name)
        {
            var folder = _mudFile?.Sounds is { Length: > 0 } sounds ? sounds : Path.GetDirectoryName(_path) ?? "";
            var path = Path.IsPathFullyQualified(name) ? (File.Exists(name) ? name : null) : ClientMessage.Resolve(folder, name);
            if (path is null) return;
            try { _context.PlayOneShot(path, 1f, Sounds.Share(music: false)); }
            catch (Exception) { /* No device, or a file it will not open. */ }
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
        /// can be read while the story waits, unless the keys are
        /// locked: then the story has it.</summary>
        private void RawKey(InputEvent input)
        {
            if (_world is null) return;
            if (input.Kind == InputKind.TypeChar)
            {
                SendKey(char.ConvertFromUtf32((int)input.Ch));
                return;
            }
            if (input.Kind == InputKind.Activate) { SendKey("return"); return; }
            if (input.Kind == InputKind.DeleteBackward) { SendKey("delete"); return; }
            if (input.Kind is InputKind.NavigateNext or InputKind.NavigatePrev)
            {
                if (!_lock.On) _pane.Output.Focus();
                // A story knows no Shift+Tab.
                else if (input.Kind == InputKind.NavigateNext) SendKey("tab");
                return;
            }
            if (input.Kind is InputKind.Dismiss) { SendKey("escape"); return; }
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
            if (name is not null) SendKey(name);
        }

        /// <summary>A story's save, restore, or transcript: the file
        /// dialogs, in the story's own folder until a save has been
        /// made somewhere else.</summary>
        public void AskForFile(FileAsk ask, Action<string?> answer)
        {
            _dialog = true;
            var folder = FileDialogs.StartFolder(_saveFolder, StoryFolder, _settings.LastFolder, FileDialogs.Documents);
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
                if (!_soundHint) _pane.Append("No sound folder set.");
                _soundHint = true;
                return;
            }
            // A sound the pack lacks is skipped: packs are often partial.
            if (ClientMessage.Resolve(folder, play.Name) is not { } path) return;
            try { _context.PlayOneShot(path, 1f, play.Volume / 100f * Sounds.Share(music: false), play.Pan / 100f); }
            catch (Exception) { /* No device, or a file it will not open. */ }
        }

        /// <summary>Loops a track from the sound folder as the world's
        /// music, in place of the one before. The track already playing
        /// is left to play on, so a world may send it again freely, as
        /// it does on each connect; a blank name is silence.</summary>
        private void PlayMusic(string name)
        {
            if (name == _musicName) return;
            _musicName = name;
            _music?.Stop();
            _music = null;
            if (name.Length == 0) return;
            if (_mudFile?.Sounds is not { Length: > 0 } folder)
            {
                if (!_soundHint) _pane.Append("No sound folder set.");
                _soundHint = true;
                return;
            }
            // A track the pack lacks is silence, not the last one carrying on.
            if (ClientMessage.Resolve(folder, name) is { } path) _music = Sounds.Play(path, music: true, times: -1);
        }

        /// <summary>A volume as it is now. The master is one for
        /// everything; a MUD's others are in its file, as its sound folder
        /// is, and those of every story are in the settings.</summary>
        private int VolumeOf(Volume which) => which switch
        {
            Volume.Master => _settings.MasterVolume,
            Volume.Music => _mudFile?.MusicVolume ?? _settings.MusicVolume,
            _ => _mudFile?.EffectsVolume ?? _settings.EffectsVolume,
        };

        private void Turn(Volume which, int by)
        {
            var volume = Math.Clamp(VolumeOf(which) + by, 0, 100);
            if (which == Volume.Master) _settings.MasterVolume = volume;
            else if (_mudFile is not null)
            {
                _mudFile = which == Volume.Music ? _mudFile with { MusicVolume = volume } : _mudFile with { EffectsVolume = volume };
                if (Mud is { } mud) mud.File = _mudFile;
            }
            else if (which == Volume.Music) _settings.MusicVolume = volume;
            else _settings.EffectsVolume = volume;
            Sounds.Apply();
            App.Announce($"{which} {volume}%");
            if (which != Volume.Master && _mudFile is not null && _path is not null) SaveTo(_path, announce: false);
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
            Sounds.Quiet = _replaying;
            // First, so that what follows a sound does so in this tick.
            Sounds.Tick();
            _world?.Tick();
            // The music outlives a drop that is being reconnected, and
            // stops with the world: a disconnect, or a story.
            if (_musicName.Length > 0 && Mud is not { Active: true }) PlayMusic("");
            Replay();
            Pump();
        }

        // ── Aliases and triggers ──

        private bool HasWorld() => _mudFile is not null || Story is not null;

        /// <summary>This world's own set: a MUD's from its file, a
        /// story's from the data folder.</summary>
        private RuleSet WorldRules => _mudFile?.Rules ?? _storyRules;

        private RuleSet Everywhere => RuleSet.Normal(_settings.Everywhere);

        private void ApplyRules() => _rules.Use(WorldRules, Everywhere);

        /// <summary>Keep a changed set where it lives: the settings for
        /// every world; a MUD's file, written now when it has one and
        /// with the first save otherwise; a story's file in the data
        /// folder.</summary>
        private void Store(bool everywhere, RuleSet set)
        {
            if (everywhere) _settings.Everywhere = set;
            else if (_mudFile is not null)
            {
                _mudFile = _mudFile with { Rules = set };
                if (Mud is { } mud) mud.File = _mudFile;
                if (_path is not null) SaveTo(_path, announce: false);
            }
            else
            {
                _storyRules = set;
                if (_storyRulesPath is not null)
                {
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(_storyRulesPath)!);
                        File.WriteAllText(_storyRulesPath, JsonSerializer.Serialize(set, IntficJson.Default.RuleSet));
                    }
                    catch (Exception e) when (FileError(e)) { App.Announce($"Couldn't save aliases and triggers: {e.Message}"); }
                }
            }
            ApplyRules();
        }

        private string Here => _mudFile is null ? "this story" : "this world";

        private void AliasesDialog(bool everywhere) => RulesDialog(triggers: false, [everywhere]);

        private void TriggersDialog() => RulesDialog(triggers: true, [false, true]);

        /// <summary>The aliases of one scope, or the triggers of both,
        /// this world's first: Enter edits one, Delete removes it, Add
        /// makes one.</summary>
        private void RulesDialog(bool triggers, bool[] scopes)
        {
            _dialog = true;
            var dialog = App.OpenDialog();
            List<(bool Everywhere, int Index)> entries = [];
            List<string> Lines()
            {
                entries.Clear();
                var lines = new List<string>();
                foreach (var everywhere in scopes)
                {
                    var set = everywhere ? Everywhere : WorldRules;
                    var count = triggers ? set.Triggers.Count : set.Aliases.Count;
                    for (var i = 0; i < count; i++)
                    {
                        entries.Add((everywhere, i));
                        var line = triggers ? Describe(set.Triggers[i]) : Describe(set.Aliases[i]);
                        lines.Add(triggers && everywhere ? line + ", every world" : line);
                    }
                }
                return lines;
            }
            // Nameless: the user activated the command to get here.
            var list = new ListBox(dialog, "", Lines(), activateItems: true);
            var add = new Button(dialog, "Add");
            var delete = new Button(dialog, "Delete");
            delete.AddShortcut(KeyCombo.Plain(Key.Delete), ShortcutAction.Activate);
            void Refresh(int select)
            {
                list.SetItems(Lines());
                if (entries.Count == 0) { add.Focus(); return; }
                list.SelectedIndex = Math.Clamp(select, 0, entries.Count - 1);
                // The rule just saved is what the closing edit returns to.
                list.Focus();
            }
            void Edit(int at)
            {
                var (everywhere, index) = at >= 0 && at < entries.Count ? entries[at] : (scopes[0], -1);
                if (triggers) EditTrigger(everywhere, index, Refresh);
                else EditAlias(everywhere, index, Refresh);
            }
            list.Activated += () => Edit(list.SelectedIndex);
            add.Activated += () => Edit(-1);
            delete.Activated += () =>
            {
                if (list.SelectedIndex is var at && (at < 0 || at >= entries.Count))
                { App.Announce("Nothing to delete"); return; }
                var (everywhere, index) = entries[at];
                var set = everywhere ? Everywhere : WorldRules;
                Store(everywhere, triggers
                    ? set with { Triggers = [.. set.Triggers.Where((_, i) => i != index)] }
                    : set with { Aliases = [.. set.Aliases.Where((_, i) => i != index)] });
                Refresh(at);
                App.Announce("Deleted");
            };
            dialog.Closed += () => _dialog = false;
            if (entries.Count == 0) add.Focus(); else list.Focus();
            dialog.AnnounceOpened();
        }

        private static string Describe(Alias alias) =>
            $"{alias.Pattern}: {string.Join("; ", Patterns.Commands(alias.Send))}";

        private static string Describe(Trigger trigger)
        {
            List<string> what = [];
            switch (trigger.Show)
            {
                case Showing.Silent: what.Add("not spoken"); break;
                case Showing.Hidden: what.Add("hidden"); break;
                case Showing.Replaced: what.Add($"replaced with {trigger.Replacement}"); break;
            }
            if (trigger.Buffer.Length > 0) what.Add($"to buffer {trigger.Buffer}");
            if (trigger.Sound.Length > 0) what.Add($"plays {trigger.Sound}");
            var commands = Patterns.Commands(trigger.Send).ToList();
            if (commands.Count > 0) what.Add($"sends {string.Join("; ", commands)}");
            return $"{trigger.Pattern}: {(what.Count == 0 ? "spoken" : string.Join(", ", what))}";
        }

        /// <summary>Put an edited rule back: in place within the set it
        /// was in, or at the end of the one it moved to.</summary>
        private void Replace<T>(bool wasEverywhere, int index, bool everywhere, T rule,
            Func<RuleSet, List<T>> rules, Func<RuleSet, List<T>, RuleSet> with)
        {
            if (index >= 0 && wasEverywhere != everywhere)
            {
                var old = wasEverywhere ? Everywhere : WorldRules;
                Store(wasEverywhere, with(old, [.. rules(old).Where((_, i) => i != index)]));
                index = -1;
            }
            var set = everywhere ? Everywhere : WorldRules;
            List<T> list = [.. rules(set)];
            if (index >= 0) list[index] = rule; else list.Add(rule);
            Store(everywhere, with(set, list));
        }

        /// <summary>A rule's dialog: the pattern first, then its own
        /// fields, then the scope and the buttons.</summary>
        private (Dialog Dialog, EditBox Pattern, CheckBox Regex) RuleFields(string pattern, bool regex)
        {
            var dialog = App.OpenDialog();
            var patternBox = new EditBox(dialog, "Pattern", pattern)
            { Description = "The text to match, which must be the whole line. Use a star to stand for any text. In the other fields, %1 is whatever the first star matched, %2 the second, and so on up to %9." };
            var regexBox = new CheckBox(dialog, "Regular expression", regex)
            { Description = "Treat the pattern as a .NET regular expression, which can match any part of the line. %1 to %9 are its groups." };
            return (dialog, patternBox, regexBox);
        }

        private void RuleButtons(Dialog dialog, EditBox pattern, CheckBox regex, Action save)
        {
            var accept = new Button(dialog, "Save");
            var cancel = new Button(dialog, "Cancel");
            accept.Activated += () =>
            {
                if (Patterns.Compile(pattern.Text.Trim(), regex.Checked, out var error) is null)
                { App.Announce(error!); return; }
                save();
                dialog.Close();
            };
            cancel.Activated += () => dialog.Close();
            App.SetPrimary(accept);
            App.SetCancel(cancel);
            pattern.Focus();
            dialog.AnnounceOpened();
        }

        private void EditAlias(bool everywhere, int index, Action<int> refresh)
        {
            var alias = index >= 0 ? (everywhere ? Everywhere : WorldRules).Aliases[index] : new Alias();
            var (dialog, pattern, regex) = RuleFields(alias.Pattern, alias.Regex);
            var send = new EditBox(dialog, "Sends", alias.Send, multiline: true)
            { Description = "The commands to send instead of what you typed. Put each one on its own line." };
            RuleButtons(dialog, pattern, regex, () =>
            {
                Replace(everywhere, index, everywhere,
                    new Alias { Pattern = pattern.Text.Trim(), Regex = regex.Checked, Send = send.Text.ReplaceLineEndings("\n").Trim('\n') },
                    set => set.Aliases, (set, list) => set with { Aliases = list });
                refresh(index >= 0 ? index : (everywhere ? Everywhere : WorldRules).Aliases.Count - 1);
            });
        }

        private void EditTrigger(bool wasEverywhere, int index, Action<int> refresh)
        {
            var trigger = index >= 0 ? (wasEverywhere ? Everywhere : WorldRules).Triggers[index] : new Trigger();
            var (dialog, pattern, regex) = RuleFields(trigger.Pattern, trigger.Regex);
            var show = new ListBox(dialog, "The line", ["Spoken", "Not spoken", "Hidden", "Replaced"]);
            show.SelectedIndex = (int)trigger.Show;
            var replacement = new EditBox(dialog, "Replacement", trigger.Replacement)
            { Description = "The text to show and speak instead of the line. Only used when the line is set to Replaced." };
            var send = new EditBox(dialog, "Sends", trigger.Send, multiline: true)
            { Description = "Commands to send when the line arrives. Put each one on its own line." };
            var sound = new EditBox(dialog, "Sound", trigger.Sound)
            { Description = "A sound to play when the line arrives. Type the name of a file in the sound folder, or a full path." };
            var buffer = new EditBox(dialog, "Buffer", trigger.Buffer)
            { Description = "The name of a buffer to copy the line to. Control+B opens your buffers." };
            var everywhere = new CheckBox(dialog, "Every world", wasEverywhere)
            { Description = $"Use this in every story and MUD, instead of only in {Here}." };
            RuleButtons(dialog, pattern, regex, () =>
            {
                Replace(wasEverywhere, index, everywhere.Checked,
                    new Trigger
                    {
                        Pattern = pattern.Text.Trim(), Regex = regex.Checked,
                        Show = (Showing)Math.Clamp(show.SelectedIndex, 0, 3), Replacement = replacement.Text,
                        Send = send.Text.ReplaceLineEndings("\n").Trim('\n'), Sound = sound.Text.Trim(), Buffer = buffer.Text.Trim(),
                    },
                    set => set.Triggers, (set, list) => set with { Triggers = list });
                refresh(Position(everywhere.Checked, index, wasEverywhere));
            });
        }

        /// <summary>Where a saved trigger is in the dialog's list, this
        /// world's first: in place, or last in the set it moved to.</summary>
        private int Position(bool everywhere, int index, bool wasEverywhere)
        {
            static int Count(RuleSet set) => set.Triggers.Count;
            var at = index >= 0 && everywhere == wasEverywhere ? index : Count(everywhere ? Everywhere : WorldRules) - 1;
            return everywhere ? Count(WorldRules) + at : at;
        }

        // ── Files ──

        /// <summary>The folder of what is open: for a game being made,
        /// its project's, never the one its builds are in. Null while it
        /// has not been saved.</summary>
        public string? StoryFolder => _editor is null ? Path.GetDirectoryName(_path) : _editor.Folder;

        private string Folder() => FileDialogs.StartFolder(StoryFolder, _settings.LastFolder, FileDialogs.Documents);

        private void Open()
        {
            _dialog = true;
            GameEditor.PickProject(_files, Folder(), path =>
            {
                _dialog = false;
                // Here when there is nothing here, once the file dialog
                // has closed: a widget made under a dialog goes with it.
                if (IsEmpty) App.Post(() => Begin(path));
                else _context.Shell.Spawn(ProgramName, path);
            }, () => _dialog = false);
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
                ApplyRules();
                return null;
            }
            catch (Exception e) when (FileError(e)) { return $"Couldn't open world: {e.Message}"; }
        }

        /// <summary>Adopt a story file: its path, its world, and the
        /// task name. Null on success, else the line to append.</summary>
        private string? LoadStory(string path)
        {
            _context.Hosted.Name = $"{Path.GetFileNameWithoutExtension(path)}, Intfic";
            if (!File.Exists(path)) return "Couldn't open story: file not found.";
            if (Interpreters.For(path) is null) return "Couldn't open story: unknown format.";
            _path = Path.GetFullPath(path);
            Remember(_path);
            AdoptStory();
            return null;
        }

        /// <summary>The story at the path as this instance's world, with
        /// the aliases and triggers kept for it.</summary>
        private void AdoptStory()
        {
            var world = new StoryWorld(this, _path!, _launch);
            world.Updated += _tools.Renew;
            _world = world;
            // Exported in another format, say: what they show is of a game that
            // has gone. CalmDialog's Glulx keeps them, for the next F5.
            if (!Interpreters.CanDebug(_path!) && _editor?.Language is not CalmDialogLanguage) _tools.PackAway();
            _storyRules = new();
            _storyRulesPath = null;
            if (StoryId.Of(_path!) is { } id)
            {
                _storyRulesPath = Path.Combine(_context.DataDirectory, "stories", id + ".json");
                try
                {
                    if (File.Exists(_storyRulesPath))
                        _storyRules = RuleSet.Normal(JsonSerializer.Deserialize(File.ReadAllText(_storyRulesPath), IntficJson.Default.RuleSet));
                }
                catch (Exception e) when (FileError(e)) { _pane.Append($"Couldn't read aliases and triggers: {e.Message}"); }
            }
            ApplyRules();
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

        private void SaveTo(string path, bool announce = true)
        {
            try
            {
                _mudFile!.Save(path);
                _path = Path.GetFullPath(path);
                Remember(_path);
                _index.ApplyCreate(_path, isDirectory: false);
                if (announce) App.Announce("Saved.");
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
