using Srui;

namespace Lightspeed.Core;

/// <summary>
/// The application shell: the program registry, the running instances,
/// and the shared services (settings, recency, routing, the OS opener)
/// over one <see cref="MultiAppHost"/>. Programs reach everything
/// through it via their <see cref="ProgramContext"/>. Single-threaded,
/// like everything on the app thread.
/// </summary>
public sealed class Shell
{
    public MultiAppHost Host { get; }

    /// <summary>The registry: what <see cref="Spawn"/> can start and
    /// the router can route to. The one list, shared with the router,
    /// so <see cref="Unregister"/> is one removal.</summary>
    private readonly List<ProgramDefinition> _definitions;

    public IReadOnlyList<ProgramDefinition> Definitions => _definitions;

    /// <summary>Advances when the registry changes - a program
    /// unregistered, and later, loaded at run time. Home's programs
    /// list polls it (section 4.7).</summary>
    public long DefinitionsVersion { get; private set; }

    /// <summary>Why a definition's settings key cannot be accepted
    /// beside the keys already declared, or null when it can - in
    /// which case the key is added to the set. Shared by the
    /// constructor (which throws) and the loader (which refuses).</summary>
    public static string? SettingsKeyConflict(ProgramDefinition definition, ISet<string> declared)
    {
        if (definition.SettingsKey is not { } key)
            return null;
        if (ReservedSettingsKeys.Contains(key, StringComparer.OrdinalIgnoreCase))
            return $"settings key \"{key}\" is reserved for the shell";
        if (!declared.Add(key))
            return $"settings key \"{key}\" is already declared by another program";
        return null;
    }

    /// <summary>The shared settings layer: one cached document per
    /// name, mutated in place by everyone, saved whole. The one
    /// service for the whole process - the entry point constructs it
    /// and every consumer, shell-owned or program-owned, goes through
    /// it, so no document is ever cached twice.</summary>
    public SettingsService Settings { get; }

    /// <summary>The shared device, the per-program buses, and the live
    /// channels. Programs open sound through here rather than through
    /// Srui.Audio, so every native object belongs to the shell.</summary>
    public IAudioService Audio { get; }

    /// <summary>Sentence embeddings for any program that ranks by
    /// meaning (Core/Embeddings.cs). None until the entry point gives
    /// the shell the real service; a headless test sets a fake.</summary>
    public IEmbeddingService Embeddings { get; set; } = NoEmbeddings.Instance;

    public RecencyService Recency { get; }
    public LearnedChoices Learned { get; }

    /// <summary>What programs send to tell the user, Home's list
    /// (Core/Notifications.cs).</summary>
    public NotificationCenter Notifications { get; }

    /// <summary>The wall clock the shell's own timekeeping reads - the
    /// notifications' "2 minutes ago" and their repeats. Tests fix it.</summary>
    public Func<DateTime> Clock { get; set; } = () => DateTime.Now;
    public FileRouter Router { get; }
    public IFileOpener Opener { get; }

    /// <summary>What the Windows Start menu lists, for Home's search.
    /// Empty until someone asks for a listing: the entry point does, a
    /// headless shell does not.</summary>
    public StartMenuCatalogue StartMenu { get; }

    /// <summary>The drive registry every user path goes through (the
    /// repository CLAUDE.md, section 5). The same instance the index
    /// carries, so a remote added here is listed everywhere.</summary>
    public Drives Drives { get; }

    /// <summary>User key bindings over the commands' code defaults -
    /// the palette's bind dialog writes here.</summary>
    public CommandBindings Bindings { get; }

    /// <summary>Closes the active app when it declines the input.
    /// Null disables it. A non-closable program refuses aloud.</summary>
    public KeyCombo? CloseAppCombo { get; set; } = KeyCombo.WithCtrl(Key.Char('w'));

    /// <summary>Jumps to <see cref="HomeProgram"/>. Null disables it.</summary>
    public KeyCombo? HomeCombo { get; set; } = KeyCombo.CtrlShift(Key.Char('h'));

    /// <summary>The program <see cref="HomeCombo"/> spawns or
    /// activates; unset, the combo does nothing.</summary>
    public string? HomeProgram { get; set; }

    /// <summary>Takes over when <see cref="OpenPath"/> resolves
    /// nothing - the Open With chooser, wired by the host. Without
    /// one, the failure is announced on the active app.</summary>
    public Action<string, bool>? OpenWithChooser { get; set; }

    /// <summary>The app the user is in, if any.</summary>
    public HostedApp? Active => Host.Apps.FirstOrDefault(hosted => hosted.IsActive);

    /// <summary>Where system-wide bindings are registered: the host's
    /// window by default, null when headless, a fake in tests. Swapping
    /// it forgets what was registered with the old one.</summary>
    public ISystemHotkeys? Hotkeys
    {
        get => _hotkeys;
        set
        {
            _hotkeys = value;
            _registeredHotkeys.Clear();
            _refusedHotkeys.Clear();
            _refusedReasons.Clear();
            _hotkeySetVersions = -1;
        }
    }

    private ISystemHotkeys? _hotkeys;
    private readonly Dictionary<KeyCombo, int> _registeredHotkeys = new();
    private readonly HashSet<KeyCombo> _refusedHotkeys = new();
    private readonly Dictionary<KeyCombo, string> _refusedReasons = new();
    private int _nextHotkeyId = 1;
    private long _hotkeySetVersions = -1;

    /// <summary>The combos the OS refused, with why - announced once
    /// each when first refused, readable here afterwards.</summary>
    public IReadOnlyDictionary<KeyCombo, string> RefusedHotkeys => _refusedReasons;

    /// <summary>Advances every time the shell brings the window
    /// forward (<see cref="ShowWindow"/>): after a hotkey whose
    /// dispatch tried to switch tasks, from the system tray, for a
    /// second launch. A headless host raises nothing, so this is what
    /// a test reads.</summary>
    public long WindowRaised { get; private set; }

    /// <summary>Set by <see cref="Activate"/>, which every shell path
    /// that switches tasks goes through, whether or not the switch
    /// changed anything - the mark a hotkey dispatch reads to decide
    /// whether the window should come forward. Set before any equality
    /// guard, so a jump to the task the user is already in counts.</summary>
    private bool _switchAttempted;

    /// <summary>The instance whose first activation is under way, so
    /// its <see cref="ProgramContext.Arrived"/> can tell a spawn from a
    /// task-list pick: both are <see cref="SwitchAnnouncement.FocusOnly"/>.</summary>
    private HostedApp? _spawning;

    /// <summary>Opens the command palette. Null disables the combo;
    /// a clean Alt tap, the Applications key, and Shift+F10 open it
    /// too (<see cref="ContextCombos"/>).</summary>
    public KeyCombo? PaletteCombo { get; set; } = KeyCombo.CtrlShift(Key.Char('p'));

    /// <summary>The Windows context-menu keys, the Applications key and
    /// its twin Shift+F10, which open the palette: weighted by where
    /// the user is (<see cref="Command.Here"/>), it is the context
    /// menu.</summary>
    public static readonly IReadOnlyList<KeyCombo> ContextCombos =
        [KeyCombo.Plain(Key.Applications), KeyCombo.WithShift(Key.F(10))];

    private bool OpensPalette(KeyCombo combo) =>
        combo == PaletteCombo || ContextCombos.Contains(combo);

    private sealed record Instance(
        ProgramDefinition Definition, CommandSet AppCommands, ProgramContext Context);

    private readonly Dictionary<HostedApp, Instance> _instances = new();

    /// <summary>Shell-spawned apps, most recently active first - the
    /// order cross-app dispatch and the palette walk other apps in.</summary>
    private readonly List<HostedApp> _recentApps = new();

    /// <summary>The reserved task-jump command name. One shell-owned
    /// "Go Here" per registered program - identity (Global, program,
    /// "Go Here") - so a bound combo jumps to that program's most
    /// recent instance, spawning one when none runs, from anywhere.
    /// The palette lists one entry per running task instead and
    /// switches to that exact instance.</summary>
    public const string GoHereName = "Go Here";

    private readonly Dictionary<string, (CommandSet Set, Command Command)> _goHere =
        new(StringComparer.Ordinal);

    /// <summary>Settings-store documents the shell and its services
    /// own; a program declaring one of these is a bug caught at
    /// startup. "index" belongs to IndexSubscriptions, "audio" to the
    /// shared device, and "speech" to the shared reader - none is
    /// declared by any program, so without listing them here a program
    /// could quietly share one instead of being refused.</summary>
    private static readonly string[] ReservedSettingsKeys =
    {
        "recency", "learned", "routing", "bindings", AudioSettings.Key, SpeechSettings.Key,
        ServerSettings.Key, "index", DriveSettings.Key, TrustApprovals.Key, EmbeddingSettings.Key,
        NotificationSettings.Key, NotificationList.Key, WindowSettings.Key,
    };

    /// <summary>The shared speech reader's verbosity switches, applied
    /// to the host's reader at construction and edited from Settings.
    /// Mutate the document and re-apply it to <c>Host.Verbosity</c>;
    /// the shell flushes it like any other.</summary>
    public SpeechSettings Speech { get; }

    public Shell(
        MultiAppHost host,
        IReadOnlyList<ProgramDefinition> definitions,
        SettingsService settings,
        IFileOpener opener,
        IAudioService? audio = null,
        Drives? drives = null)
    {
        Drives = drives ?? new Drives(
            settings.Get(DriveSettings.Key, DriveJsonContext.Default.DriveSettings),
            Path.Combine(settings.DirectoryPath, "drive-cache"));
        // The backstop for programmer error: loaded programs are
        // checked by the loader, which refuses the one program rather
        // than throwing, so what reaches here is compiled in.
        var declaredKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var definition in definitions)
            if (SettingsKeyConflict(definition, declaredKeys) is { } conflict)
                throw new ArgumentException($"{definition.Name}: {conflict}");

        Host = host;
        _definitions = definitions.ToList();
        Settings = settings;
        // Settings trouble (a corrupt file, a failed write) should be
        // heard, not swallowed - data loss here is unrecoverable. The
        // service replays whatever it raised before this subscription,
        // and Announce needs somewhere to land, so anything arriving
        // before the first app waits for it.
        Settings.Warning += Announce;
        // Constructed here rather than by the entry point so the saved
        // device period is requested before anything can open a device.
        Audio = audio ?? new AudioService(host, settings);
        Speech = settings.Get(SpeechSettings.Key, SpeechJsonContext.Default.SpeechSettings);
        Speech.Apply(host.Verbosity);
        Bindings = new CommandBindings(Settings);
        Opener = opener;
        StartMenu = new StartMenuCatalogue(opener.EnumerateStartMenu);
        Recency = RecencyService.FromSettings(
            settings.Get("recency", RecencyJsonContext.Default.RecencySettings));
        Learned = LearnedChoices.FromSettings(
            settings.Get("learned", LearnedJsonContext.Default.LearnedSettings));
        Router = new FileRouter(_definitions);
        Router.LoadSettings(settings.Get("routing", RoutingJsonContext.Default.RoutingSettings));
        Notifications = new NotificationCenter(this);
        Window = settings.Get(WindowSettings.Key, WindowJsonContext.Default.WindowSettings);
        Tray = host.SystemTray;
        Host.TrayActivated = ShowWindow;
        Host.TrayCommand = TrayCommand;
        Host.SessionEnding = OnSessionEnding;
        Host.UnhandledInput = HandleHostInput;
        Host.AltTap = OpenPalette;
        Host.QuitRequested = OnQuitRequested;
        Host.FocusLost = SaveState;
        Host.Ticked = TickPrograms;
        Host.AppFailed = OnAppFailed;
        Host.HotkeyPressed = HotkeyPressed;
        _hotkeys = host.SystemHotkeys;
        foreach (var definition in definitions)
            Wire(definition);
    }

    /// <summary>Switch to a running task. Every shell path that means
    /// "go there" - Go Here, a spawn's activation, a task-list pick -
    /// comes through here rather than calling the host directly, so
    /// the attempt is marked (see <see cref="_switchAttempted"/>) even
    /// when the destination is the task the user is already in.</summary>
    public void Activate(
        HostedApp hosted, SwitchAnnouncement announcement = SwitchAnnouncement.NameAndFocus)
    {
        _switchAttempted = true;
        Host.Activate(hosted, announcement);
    }

    /// <summary>Ask for the window to come forward without going
    /// anywhere in it: what a system-wide hotkey's command calls when
    /// the window is all it wants. From inside the window it does
    /// nothing, since the window is already where the user is.</summary>
    public void ComeForward() => _switchAttempted = true;

    /// <summary>A system-wide hotkey fired, from wherever keyboard focus
    /// was. It is dispatched exactly as the combo would have been had
    /// the window received it - the OS consumed the keystroke, so this
    /// is the only way it arrives - and when the dispatch tried to
    /// switch tasks, the window comes forward: Quick Search from a
    /// browser lands in Lightspeed, Play/Pause leaves the user where
    /// they are.</summary>
    public void HotkeyPressed(int id)
    {
        KeyCombo? fired = null;
        foreach (var (combo, registered) in _registeredHotkeys)
            if (registered == id)
                fired = combo;
        if (fired is not { } pressed)
            return;
        var (key, mods) = pressed.ToFlat();
        _switchAttempted = false;
        Host.HandleInput(InputEvent.RawKey(key, mods));
        if (_switchAttempted)
            ShowWindow();
    }

    // ── The window: closing, hiding in the system tray, quitting ──

    /// <summary>What closing the window does (the "window" document).</summary>
    public WindowSettings Window { get; }

    /// <summary>The window's icon in the system tray and the hiding
    /// that goes with it: the host's by default, null when headless, a
    /// fake in tests.</summary>
    public ISystemTray? Tray { get; set; }

    /// <summary>Whether the window is hidden in the system tray.</summary>
    public bool WindowHidden => Tray?.IsWindowHidden == true;

    private const int TrayOpen = 1;
    private const int TrayQuit = 2;

    private static readonly TrayMenuItem[] TrayMenu =
    {
        new(TrayOpen, "Open Lightspeed"),
        new(TrayQuit, "Quit Lightspeed"),
    };

    /// <summary>How long after hiding the shell says where it went.
    /// The window going takes the focus with it, and the screen reader
    /// reads where the focus landed; said at once, ours is cut off by
    /// that.</summary>
    private const ulong HiddenNoticeDelayMs = 400;

    private ulong? _hiddenNoticeAt;
    private bool _quitAsked;
    private bool _quitting;
    private bool _iconRefused;

    /// <summary>Called once per host iteration for whatever another
    /// launch of Lightspeed handed over (its command line), or null
    /// when nothing has: the entry point wires it to the single
    /// instance's pipe. Pulled, like everything the shell watches.</summary>
    public Func<IReadOnlyList<string>?>? Launches { get; set; }

    /// <summary>Bring the window forward, out of the system tray if it
    /// was hidden there, in whatever task the user left.</summary>
    public void ShowWindow()
    {
        WindowRaised++;
        _hiddenNoticeAt = null;
        if (Tray is { } tray)
            tray.ShowWindow();
        else
            Host.RaiseWindow();
    }

    /// <summary>Hide the window in the system tray and keep running:
    /// notifications are still told, system-wide combos still answer,
    /// and whatever was playing plays on. No instance is closed and no
    /// close guard is asked, because nothing is closing. False, with
    /// the reason spoken, when there is no tray to hide in - a hidden
    /// window with no icon is one the user cannot find.</summary>
    public bool HideToTray()
    {
        if (Tray is not { } tray)
            return false;
        if (tray.IsWindowHidden)
            return true;
        if (!tray.HasIcon && tray.ShowIcon("Lightspeed", TrayMenu) is { } reason)
        {
            Announce($"Lightspeed stays open: {reason}");
            return false;
        }
        SaveState();
        tray.HideWindow();
        _hiddenNoticeAt = Host.Now + HiddenNoticeDelayMs;
        return true;
    }

    /// <summary>Quit Lightspeed, whatever closing the window is set to
    /// do: every close guard is asked, as for a close that quits, and
    /// one that refuses keeps the shell running with its question in
    /// front of the user. Takes effect at the end of the host
    /// iteration, so a command may call it from inside its own app's
    /// input.</summary>
    public void Quit() => _quitAsked = true;

    private void TrayCommand(int id)
    {
        if (id == TrayOpen)
            ShowWindow();
        else if (id == TrayQuit)
            Quit();
    }

    /// <summary>The window's share of the tick: the icon is there while
    /// closing hides or the window is hidden, the hidden notice is said
    /// when it is due, a quit that was asked for happens, and another
    /// launch's command line is taken.</summary>
    private void TickWindow()
    {
        if (Tray is { } tray)
        {
            var wanted = Window.CloseHides || tray.IsWindowHidden;
            if (!wanted)
            {
                _iconRefused = false;
                if (tray.HasIcon)
                    tray.RemoveIcon();
            }
            else if (!tray.HasIcon && !_iconRefused
                && tray.ShowIcon("Lightspeed", TrayMenu) is { } reason)
            {
                // Said once; hiding tries again and says why itself.
                _iconRefused = true;
                Announce($"Lightspeed cannot hide: {reason}");
            }
        }
        if (_hiddenNoticeAt is { } at && Host.Now >= at)
        {
            _hiddenNoticeAt = null;
            Announce("Lightspeed is in the system tray");
        }
        if (_quitAsked)
        {
            _quitAsked = false;
            _quitting = true;
            bool going;
            try
            {
                going = Host.RequestQuit();
            }
            finally
            {
                _quitting = false;
            }
            // A guard has put up what the user must settle first, and
            // that needs the window.
            if (!going && WindowHidden)
                ShowWindow();
        }
        if (Launches?.Invoke() is { } arguments)
            OpenFromOutside(arguments);
    }

    /// <summary>Lightspeed was started again while running - from the
    /// Start menu, or by Windows to open a file - and that process
    /// handed its command line over and left. The window comes
    /// forward, and each path opens as it would have from inside:
    /// through the router, or in the program <c>--with</c> names, which
    /// is what the Windows registrations ask for
    /// (<see cref="LaunchArguments"/>).</summary>
    public void OpenFromOutside(IReadOnlyList<string> arguments, bool raise = true)
    {
        if (raise)
            ShowWindow();
        var launch = LaunchArguments.Parse(arguments);
        if (launch.Program is { } program
            && !Definitions.Any(d => string.Equals(d.Name, program, StringComparison.Ordinal)))
        {
            Announce($"{program} is not installed");
            return;
        }
        foreach (var path in launch.Paths)
        {
            var isDirectory = IsDirectory(path);
            if (launch.Program is { } chosen)
            {
                Recency.Touch(path, isDirectory);
                OpenVia(new OpenRoute.Internal(chosen), path, isDirectory);
            }
            else if (LeadsBackOutside(path, isDirectory))
                OpenInside(path, isDirectory);
            else
                OpenPath(path, isDirectory);
        }
    }

    /// <summary>Whether the router would hand the path to another
    /// program or to Windows. From inside that is the user's routing;
    /// for a path Windows itself just handed to Lightspeed it is a
    /// loop - Lightspeed asks Windows, Windows starts Lightspeed.</summary>
    private bool LeadsBackOutside(string path, bool isDirectory) =>
        !(!isDirectory && Executables.ExtensionOf(path) == ProgramPackage.Extension.TrimStart('.'))
        && Router.Resolve(path, isDirectory) is not (null or OpenRoute.Internal);

    /// <summary>Open a path in the program of ours with the strongest
    /// claim on it, whatever the routing says - else one that opens
    /// any file, else the Open With chooser, where going outside is
    /// the user's own pick.</summary>
    private void OpenInside(string path, bool isDirectory)
    {
        var extension = Executables.ExtensionOf(path);
        var taker = isDirectory
            ? Definitions.Where(d => d.CanOpenFolder(path)).MaxBy(d => d.FolderPriority)
            : Definitions.Where(d => d.CanOpen(extension)).MaxBy(d => d.FilePriority(extension))
                ?? Definitions.FirstOrDefault(d => d.OpensAnyFile);
        if (taker is not null)
        {
            Recency.Touch(path, isDirectory);
            OpenVia(new OpenRoute.Internal(taker.Name), path, isDirectory);
        }
        else if (OpenWithChooser is { } chooser)
            chooser(path, isDirectory);
        else
            Announce($"No program can open {Path.GetFileName(path)}");
    }

    /// <summary>Windows is shutting down or the user is signing out,
    /// and the process ends when this returns. No guard is asked - no
    /// answer could be waited for - but every instance closes, so its
    /// close-time state (playback positions, last folders) is written,
    /// and then everything is flushed.</summary>
    private void OnSessionEnding()
    {
        try
        {
            foreach (var hosted in _instances.Keys.ToList())
                hosted.Close();
        }
        catch
        {
            // One program's close must not cost the others their save.
        }
        finally
        {
            SaveState();
        }
    }

    /// <summary>The command sets whose system-wide bindings are live:
    /// every Go Here, and the app commands of every running instance.
    /// A program with no instance open has nothing to answer with, so
    /// its combos are not held from other programs meanwhile.</summary>
    private IEnumerable<CommandSet> HotkeySources()
    {
        foreach (var (set, _) in _goHere.Values)
            yield return set;
        foreach (var instance in _instances.Values)
            yield return instance.AppCommands;
    }

    /// <summary>Bring the OS registrations into line with the live
    /// system-wide bindings, once per host iteration. A membership
    /// change (a spawn, a close, a registration) invalidates the
    /// check; a rebind, or a set rebuilt by its owner, is caught by the
    /// versions, which between membership changes only rise, so their
    /// sum is an exact change detector. Running on the tick rather
    /// than inside the change keeps a refusal out of the middle of a
    /// spawn's focus read. A refused combo is announced once and
    /// retried on every later sync, quietly.</summary>
    private void SyncHotkeys()
    {
        if (Hotkeys is not { } registrar)
            return;
        var versions = Bindings.Version;
        foreach (var set in HotkeySources())
            versions += set.Version;
        if (versions == _hotkeySetVersions)
            return;
        _hotkeySetVersions = versions;

        var wanted = new HashSet<KeyCombo>();
        foreach (var set in HotkeySources())
            foreach (var command in set.Commands)
                if (command.Scope == CommandScope.Global)
                    foreach (var combo in command.SystemBindings)
                        wanted.Add(combo);
        foreach (var (combo, id) in _registeredHotkeys.ToList())
            if (!wanted.Contains(combo))
            {
                registrar.Unregister(id);
                _registeredHotkeys.Remove(combo);
            }
        foreach (var combo in wanted)
        {
            if (_registeredHotkeys.ContainsKey(combo))
                continue;
            var id = _nextHotkeyId++;
            if (registrar.Register(id, combo) is { } reason)
            {
                _refusedReasons[combo] = reason;
                if (_refusedHotkeys.Add(combo))
                    Announce($"{combo.DisplayName()} {reason}");
                continue;
            }
            _registeredHotkeys[combo] = id;
            _refusedHotkeys.Remove(combo);
            _refusedReasons.Remove(combo);
        }
        // A combo no longer wanted is no longer refused either; one
        // still wanted stays on the list and is retried next sync.
        _refusedHotkeys.RemoveWhere(combo => !wanted.Contains(combo));
        foreach (var combo in _refusedReasons.Keys.Where(combo => !wanted.Contains(combo)).ToList())
            _refusedReasons.Remove(combo);
    }

    /// <summary>A membership change: the next tick resyncs from the
    /// new sources.</summary>
    private void HotkeySourcesChanged() => _hotkeySetVersions = -1;

    /// <summary>A program's code threw in one of its instances - a
    /// handler, a message, a ticker. The instance closes, since its
    /// state is suspect, and the error goes in a message box on the
    /// app the user lands on: read at leisure, not heard once. Home is
    /// the shell root, so it stays and the box opens on it. Nothing
    /// may take the shell down (CLAUDE.md 4.5).</summary>
    private void OnAppFailed(HostedApp hosted, Exception e)
    {
        var name = hosted.Name;
        var isRoot = HomeProgram is { } home
            && _instances.TryGetValue(hosted, out var instance)
            && instance.Definition.Name == home;
        if (!isRoot)
            hosted.Close();
        var error = $"{e.GetType().Name}: {e.Message}";
        Active?.App.ShowMessage(isRoot ? $"{name} failed: {error}" : $"{name} closed: {error}");
    }

    /// <summary>What a registration owns beyond its place in the list:
    /// its Go Here and its tick.</summary>
    private void Wire(ProgramDefinition definition)
    {
        foreach (var ticks in definition.Capabilities.OfType<Capability.Ticks>())
            _ticking.Add((definition, ticks));
        var set = new CommandSet(Bindings, definition.Name);
        var command = set.Add(new Command
        {
            Name = GoHereName,
            Category = "Navigation",
            Description = $"Switch to {definition.Name}",
            Scope = CommandScope.Global,
            Execute = () => GoTo(definition.Name),
        });
        _goHere[definition.Name] = (set, command);
    }

    /// <summary>Add a program at run time - a reloaded one's new
    /// generation, or one just installed. Throws on a name or settings
    /// key already taken; the loader checks first, so reaching the
    /// throw is programmer error, as in the constructor. Registration
    /// order is the router's tie-break between equal claims, so a
    /// reloaded generation is put back <paramref name="at"/> the place
    /// the old one held rather than at the end, where it would lose
    /// ties it won at launch.</summary>
    public void Register(ProgramDefinition definition, int? at = null)
    {
        if (_definitions.Any(d => string.Equals(d.Name, definition.Name, StringComparison.Ordinal)))
            throw new ArgumentException($"a program named {definition.Name} is already registered");
        var declared = _definitions
            .Where(d => d.SettingsKey is not null)
            .Select(d => d.SettingsKey!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (SettingsKeyConflict(definition, declared) is { } conflict)
            throw new ArgumentException($"{definition.Name}: {conflict}");
        _definitions.Insert(Math.Clamp(at ?? _definitions.Count, 0, _definitions.Count), definition);
        DefinitionsVersion++;
        Wire(definition);
        HotkeySourcesChanged();
    }

    /// <summary>A program's last instance closed. The loader applies a
    /// deferred update here.</summary>
    public Action<ProgramDefinition>? LastInstanceClosed { get; set; }

    /// <summary>The programs with background work, ticked once per host
    /// iteration. A program's entry leaves the moment its tick throws:
    /// a tick that fails once would fail every few milliseconds, and
    /// the refusal is one program's, not the shell's.</summary>
    private readonly List<(ProgramDefinition Definition, Capability.Ticks Ticks)> _ticking =
        new();

    private void TickPrograms()
    {
        // By index and tolerant of removal: a tick may spawn or close
        // apps, and a failing one removes itself.
        for (var i = 0; i < _ticking.Count; i++)
        {
            var (definition, ticks) = _ticking[i];
            try
            {
                ticks.Tick(this);
            }
            catch (Exception e)
            {
                _ticking.RemoveAt(i--);
                Announce($"{definition.Name} stopped its background work: {e.Message}");
            }
        }
        SyncHotkeys();
        TickWindow();
        PollTickets();
        Notifications.Tick();
        DrainAnnouncements();
    }

    /// <summary>Messages raised before any app existed to speak them.
    /// Drained onto the first app the shell activates.</summary>
    private readonly List<string> _pendingAnnouncements = new();

    /// <summary>Speak on the active app, or hold it until one exists.
    /// The shell's own voice: settings warnings at launch, and a
    /// program that failed where the user was not looking.</summary>
    public void Announce(string message)
    {
        if (Active is { } active)
            active.App.Announce(message);
        else
            _pendingAnnouncements.Add(message);
    }

    private void DrainAnnouncements()
    {
        if (_pendingAnnouncements.Count == 0 || Active is not { } active)
            return;
        foreach (var message in _pendingAnnouncements)
            active.App.Announce(message);
        _pendingAnnouncements.Clear();
    }

    /// <summary>The live Go Here command for a program, or null for
    /// names the shell does not register.</summary>
    internal Command? GoHereFor(string program) =>
        _goHere.TryGetValue(program, out var entry) ? entry.Command : null;

    /// <summary>Jump to the program's most recent instance, spawning
    /// one when none runs. Null when that spawn failed.</summary>
    public HostedApp? GoTo(string name)
    {
        foreach (var hosted in _recentApps)
            if (!hosted.IsClosed && DefinitionOf(hosted)?.Name is { } running
                && string.Equals(running, name, StringComparison.Ordinal))
            {
                Activate(hosted);
                return hosted;
            }
        return Spawn(name);
    }

    /// <summary>The window was asked to close, or <see cref="Quit"/>
    /// was called. Closing hides in the system tray when the user set
    /// it to (<see cref="WindowSettings.CloseHides"/>) and there is a
    /// tray; a hidden window is not a quit, so the answer is no.
    /// Otherwise the guarded quit walk: it asks every
    /// instance's close guard first. A refusal aborts the quit and
    /// activates the refusing app - its guard has put up whatever the
    /// user must resolve (an unsaved-changes dialog) - and quitting is
    /// a fresh request once they have. On consent every app is closed
    /// before the loop stops, so close-time state flushes (playback
    /// positions, last folders) run exactly as they do for Ctrl+W.</summary>
    private bool OnQuitRequested()
    {
        if (!_quitting && Window.CloseHides && Tray is not null)
        {
            HideToTray();
            return false;
        }
        foreach (var (hosted, instance) in _instances.ToList())
        {
            if (hosted.IsClosed || instance.Context.CloseGuard is not { } guard)
                continue;
            if (!guard())
            {
                Host.Activate(hosted);
                return false;
            }
        }
        foreach (var hosted in _instances.Keys.ToList())
            hosted.Close();
        // The last flush happens here, not after the host has gone:
        // close-time state (playback positions, last folders) has just
        // been written by the closes above, and a failed final write
        // still has an app to announce itself on.
        SaveState();
        return true;
    }

    public void OpenPalette() => CommandPalette.Push(this);

    /// <summary>The open palette, if any - a second open while it is
    /// up is a silent no-op rather than a palette inside a palette.</summary>
    internal Dialog? Palette { get; set; }

    /// <summary>Why a combo cannot be user-bound in the app, if it
    /// cannot: the framework's and host's reservations, plus the
    /// shell's own combos (not yet host-registered reservations).</summary>
    public string? ReservedReasonFor(SruiApp app, KeyCombo combo)
    {
        if (app.ReservedReasonFor(combo) is { } reason)
            return reason;
        if (OpensPalette(combo))
            return "reserved for the command palette";
        if (combo == CloseAppCombo)
            return "reserved for closing the app";
        if (combo == HomeCombo)
            return "reserved for going home";
        return null;
    }

    /// <summary>The shell's host-level bindings, running only after the
    /// active app declined the input, so no widget behavior is
    /// overridden.</summary>
    private bool HandleHostInput(InputEvent input)
    {
        // The active app's app-owned command bindings run first: its
        // widgets already declined the input, and app commands are
        // alive from anywhere in the app, dialogs included.
        if (Active is { } current && AppCommandsOf(current) is { } commands
            && commands.TryHandle(input))
            return true;
        // Other apps' global commands fire from anywhere, most recent
        // owner first, executing in place without a switch.
        foreach (var (hosted, appCommands) in GlobalSources())
        {
            var handled = false;
            var localInput = input;
            RunInBackground(hosted, () => handled = appCommands.TryHandleGlobal(localInput));
            if (handled)
                return true;
        }
        // Task jumps: a bound Go Here fires from anywhere, last.
        foreach (var (set, _) in _goHere.Values)
            if (set.TryHandle(input))
                return true;
        if ((PaletteCombo is { } palette && input.Is(palette))
            || ContextCombos.Any(combo => input.Is(combo)))
        {
            OpenPalette();
            return true;
        }
        if (CloseAppCombo is { } close && input.Is(close) && Active is { } active)
        {
            if (DefinitionOf(active) is { Closable: false })
                active.App.Announce($"{active.Name} cannot be closed");
            else if (_instances.TryGetValue(active, out var instance)
                && instance.Context.CloseGuard is { } guard && !guard())
            {
                // The guard took over (an unsaved-changes dialog owns
                // the outcome now).
            }
            else
                active.App.Quit();
            return true;
        }
        if (HomeCombo is { } home && input.Is(home) && HomeProgram is { } program)
        {
            Spawn(program);
            return true;
        }
        return false;
    }

    /// <summary>Whether the host would act on the combo if the active
    /// app's widgets let it through - the shell's own combos, the active
    /// app's commands, every app's global commands, and the Go Here
    /// bindings - asked without acting. A widget that otherwise takes
    /// every key (a console) asks this to leave the shell's keys alone.</summary>
    public bool HostClaims(KeyCombo combo)
    {
        if (OpensPalette(combo) || combo == CloseAppCombo || combo == HomeCombo)
            return true;
        if (Active is { } current && AppCommandsOf(current) is { } commands && commands.Reserves(combo))
            return true;
        foreach (var (_, appCommands) in GlobalSources())
            if (appCommands.BindsGlobal(combo))
                return true;
        foreach (var (set, _) in _goHere.Values)
            if (set.Reserves(combo))
                return true;
        return false;
    }

    /// <summary>The definition behind a running app, or null for apps
    /// the shell did not spawn.</summary>
    public ProgramDefinition? DefinitionOf(HostedApp hosted) =>
        _instances.TryGetValue(hosted, out var instance) ? instance.Definition : null;

    /// <summary>The instance's app-owned commands, or null for apps
    /// the shell did not spawn.</summary>
    public CommandSet? AppCommandsOf(HostedApp hosted) =>
        _instances.TryGetValue(hosted, out var instance) ? instance.AppCommands : null;

    /// <summary>The non-active shell-spawned apps, most recently
    /// active first - the palette's Go Here entries.</summary>
    internal IEnumerable<HostedApp> RecentInstances()
    {
        foreach (var hosted in _recentApps)
            if (!hosted.IsActive && !hosted.IsClosed && _instances.ContainsKey(hosted))
                yield return hosted;
    }

    /// <summary>The non-active apps that could answer a global command
    /// or contribute palette entries, most recently active first.</summary>
    internal IEnumerable<(HostedApp Hosted, CommandSet Commands)> GlobalSources()
    {
        foreach (var hosted in _recentApps)
        {
            if (hosted.IsActive || hosted.IsClosed)
                continue;
            if (AppCommandsOf(hosted) is { } commands
                && commands.Commands.Any(c => c.Scope == CommandScope.Global))
                yield return (hosted, commands);
        }
    }

    /// <summary>Run something in a non-active app so its announcements
    /// are heard: cross-app commands speak from an app the user is not
    /// in, which the host would otherwise mute.</summary>
    internal static void RunInBackground(HostedApp hosted, Action action)
    {
        var announced = hosted.AnnouncesInBackground;
        hosted.AnnouncesInBackground = true;
        try
        {
            action();
            // Announcements queue and the forwarder filters at
            // dispatch time - flush while the opt-in still holds.
            hosted.App.DispatchEvents();
        }
        finally
        {
            hosted.AnnouncesInBackground = announced;
        }
    }

    public IEnumerable<HostedApp> InstancesOf(string name) =>
        Host.Apps.Where(hosted =>
            DefinitionOf(hosted) is { } definition &&
            string.Equals(definition.Name, name, StringComparison.Ordinal));

    /// <summary>
    /// Starts (or, for a running single-instance program, activates)
    /// the named program and makes it the active app. The argument
    /// reaches a new instance through its <see cref="ProgramContext"/>
    /// and a running one through its mailbox - or, for a multi-instance
    /// program, through a running instance's
    /// <see cref="ProgramContext.OpenClaim"/>, in which case that
    /// instance is returned, unactivated. The announcement grade
    /// follows the same rule as app switching: the default speaks the
    /// program's name, <see cref="SwitchAnnouncement.FocusOnly"/> is for
    /// activations where the user just picked the name from a list.
    ///
    /// Null when the program's factory threw: the failure is announced
    /// and nothing is left registered. An unknown name is a caller bug
    /// and still throws.
    /// </summary>
    public HostedApp? Spawn(
        string name,
        string? argument = null,
        SwitchAnnouncement announcement = SwitchAnnouncement.NameAndFocus) =>
        Spawn(name, argument, announcement, notification: null);

    private HostedApp? Spawn(
        string name,
        string? argument,
        SwitchAnnouncement announcement,
        Notification? notification)
    {
        var definition = Definitions.FirstOrDefault(d =>
            string.Equals(d.Name, name, StringComparison.Ordinal))
            ?? throw new ArgumentException($"no program named \"{name}\" is registered", nameof(name));

        if (definition.SingleInstance && InstancesOf(name).FirstOrDefault() is { } running)
        {
            if (argument is not null)
                running.Send(argument);
            Activate(running, announcement);
            return running;
        }

        var activeBefore = Active;
        if (argument is not null && ClaimingInstance(name, argument) is { } taker)
        {
            // The taker stays in the background - the user is feeding
            // it from wherever they are - so the shell says where the
            // argument went, by the taker's task name, unless the user
            // has switched that off, or the taker came forward itself
            // and its arrival already said it.
            if (Speech.AnnounceSentTo && !(taker.IsActive && !ReferenceEquals(activeBefore, taker)))
                Active?.App.Announce($"Sent to {taker.Name}");
            return taker;
        }

        var hosted = Host.Add(definition.Name);
        // Home is reached on purpose — its combo, a task jump, Go Here
        // — and never by cycling through it; ctrl+tab moves between the
        // programs the user is working in.
        hosted.ExcludedFromCycling = HomeProgram is { } root
            && string.Equals(definition.Name, root, StringComparison.Ordinal);
        var appCommands = new CommandSet(Bindings, definition.Name);
        var context = new ProgramContext
        {
            Shell = this,
            Definition = definition,
            Hosted = hosted,
            Argument = argument,
            Notification = notification,
            AppCommands = appCommands,
        };
        _instances[hosted] = new Instance(definition, appCommands, context);
        // Every instance carries a flush ticker (background tickers
        // keep running), so settings persist while any app lives;
        // SaveState throttles itself against the herd.
        hosted.App.StartTicker(FlushIntervalMs).Tick += OnFlushTick;
        _recentApps.Insert(0, hosted);
        hosted.Activated += () =>
        {
            _recentApps.Remove(hosted);
            _recentApps.Insert(0, hosted);
            // FocusOnly means the user chose the task by name, except
            // on a spawn, where the name they chose was the program's.
            var nameHeard = hosted.LastSwitch == SwitchAnnouncement.NameAndFocus
                || (hosted.LastSwitch == SwitchAnnouncement.FocusOnly
                    && !ReferenceEquals(_spawning, hosted));
            context.Arrived?.Invoke(nameHeard);
        };
        hosted.Closed += () =>
        {
            _instances.Remove(hosted);
            _recentApps.Remove(hosted);
            HotkeySourcesChanged();
        };
        try
        {
            definition.Build(context);
        }
        catch (Exception e)
        {
            // A program that throws while building must not take the
            // shell with it, and must not leave a half-registered
            // instance for the palette, Go Here, and the task list to
            // find. Close unwinds the registration through the handlers
            // above; the explicit removes cover a Closed that defers.
            _instances.Remove(hosted);
            _recentApps.Remove(hosted);
            hosted.Close();
            ReleaseAudioIfLast(definition);
            Announce($"{definition.Name} failed to start: {e.Message}");
            return null;
        }
        // Registered after Build, so it runs after the instance's own
        // close handlers: those still need their channel alive to read
        // a playback position out of it.
        hosted.Closed += () =>
        {
            ReleaseAudioIfLast(definition);
            if (!InstancesOf(definition.Name).Any())
                LastInstanceClosed?.Invoke(definition);
        };
        HotkeySourcesChanged();
        _spawning = hosted;
        try
        {
            Activate(hosted, announcement);
        }
        finally
        {
            _spawning = null;
        }
        DrainAnnouncements();
        return hosted;
    }

    /// <summary>Hand an opened notification back to its program: the
    /// running instance that takes it through its
    /// <see cref="ProgramContext.NotificationClaim"/>, asked most
    /// recently active first, comes forward; else a single-instance
    /// program's running one does; else a new instance is made with it.
    /// The user picked it from a list that said the program's name, so
    /// the switch reads the focus alone. False when a new instance
    /// failed to start, which is announced.</summary>
    public bool OpenNotification(ProgramDefinition definition, Notification notification)
    {
        foreach (var hosted in _recentApps.ToList())
        {
            if (hosted.IsClosed
                || !_instances.TryGetValue(hosted, out var instance)
                || !ReferenceEquals(instance.Definition, definition)
                || instance.Context.NotificationClaim is not { } claim)
                continue;
            if (claim(notification))
            {
                Activate(hosted, SwitchAnnouncement.FocusOnly);
                return true;
            }
        }
        if (definition.SingleInstance && InstancesOf(definition.Name).FirstOrDefault() is { } running)
        {
            Activate(running, SwitchAnnouncement.FocusOnly);
            return true;
        }
        return Spawn(definition.Name, null, SwitchAnnouncement.FocusOnly, notification) is not null;
    }

    /// <summary>The running instance of the named program that takes
    /// the argument through its <see cref="ProgramContext.OpenClaim"/>,
    /// asked most recently active first, or null when none does.</summary>
    private HostedApp? ClaimingInstance(string name, string argument)
    {
        foreach (var hosted in _recentApps.ToList())
        {
            if (hosted.IsClosed
                || !_instances.TryGetValue(hosted, out var instance)
                || !string.Equals(instance.Definition.Name, name, StringComparison.Ordinal)
                || instance.Context.OpenClaim is not { } claim)
                continue;
            if (claim(argument))
                return hosted;
        }
        return null;
    }

    /// <summary>Drop a program: close its instances (no close guard -
    /// this is teardown, not a user's close), remove it from the
    /// registry the router shares, drop its Go Here and its tick,
    /// reclaim its audio, and evict its settings document. After this
    /// the shell holds nothing of the program, which is what lets its
    /// assembly go (section 4.7) - and it is the ordinary close made
    /// exact, so it is tested on compiled-in programs too. False when
    /// the definition was not registered.</summary>
    public bool Unregister(ProgramDefinition definition)
    {
        if (!_definitions.Remove(definition))
            return false;
        DefinitionsVersion++;
        foreach (var hosted in InstancesOf(definition.Name).ToList())
            hosted.Close();
        _goHere.Remove(definition.Name);
        _ticking.RemoveAll(entry => ReferenceEquals(entry.Definition, definition));
        Audio.ReleaseOwner(definition.Name);
        if (definition.SettingsKey is { } key)
            Settings.Evict(key);
        HotkeySourcesChanged();
        return true;
    }

    /// <summary>A program's bus, and any channel an instance forgot to
    /// dispose, go when its last instance does. The objects are the
    /// shell's, so reclaiming them is the shell's job rather than
    /// something a program can fail to do.</summary>
    private void ReleaseAudioIfLast(ProgramDefinition definition)
    {
        if (!InstancesOf(definition.Name).Any())
            Audio.ReleaseOwner(definition.Name);
    }

    /// <summary>Takes a program package (<c>.lsi</c>) activated
    /// anywhere: the install dialog on the app the user is in, wired
    /// by the host. Installing is the shell's own contract with the
    /// user, so it is not routed to a program.</summary>
    public Action<HostedApp, string>? PackageOpened { get; set; }

    /// <summary>Takes a program the server publishes, activated from
    /// search: the download and install where the user stands, wired
    /// by the host for the same reason as <see cref="PackageOpened"/>.</summary>
    public Action<FeedProgram>? InstallRequested { get; set; }

    /// <summary>
    /// Opens a path the way activating it anywhere in Lightspeed should:
    /// recency is touched, the router resolves the ladder, and the route
    /// dispatches - an internal program spawns with the path as its
    /// argument, external routes go through the OS opener, a package
    /// goes to <see cref="PackageOpened"/>. Pass
    /// <paramref name="isDirectory"/> when the caller already knows;
    /// otherwise the filesystem is asked. Returns false when nothing
    /// opened and the failure was announced on the active app. The
    /// Open With chooser is also false: it has opened nothing yet, and
    /// the caller should treat it as the user's Shift+Enter would -
    /// recency is not touched until the chooser's pick opens something.
    /// </summary>
    public bool OpenPath(string path, bool? isDirectory = null)
    {
        bool isDir;
        if (isDirectory is { } known)
            isDir = known;
        else if (Drives.IsLocal(path))
            isDir = Directory.Exists(path);
        else
        {
            // A remote path nobody has listed - a recent, a learned
            // pick: the drive says what it is, and when it cannot, or
            // nothing is there, that is the answer, in the drive
            // layer's own error dialog. Guessing "a file" would route
            // a lost folder by an extension it does not have.
            string? trouble;
            try
            {
                var entry = Drives.Stat(path);
                trouble = entry is null ? "Not found" : null;
                isDir = entry is { IsDirectory: true };
            }
            catch (DriveException e)
            {
                trouble = e.Message;
                isDir = false;
            }
            if (trouble is not null)
            {
                Active?.App.ShowMessage(trouble);
                return false;
            }
        }
        if (!isDir && PackageOpened is { } install && Active is { } here
            && Executables.ExtensionOf(path) == ProgramPackage.Extension.TrimStart('.'))
        {
            Recency.Touch(path, isDir);
            install(here, path);
            return true;
        }
        var route = Router.Resolve(path, isDir);
        if (route is null)
        {
            if (OpenWithChooser is { } chooser)
            {
                chooser(path, isDir);
                return false;
            }
            var name = Path.GetFileName(path);
            if (name.Length == 0)
                name = path;
            Active?.App.Announce($"No program can open {name}");
            return false;
        }
        Recency.Touch(path, isDir);
        return OpenVia(route, path, isDir);
    }

    /// <summary>Open a path by a route already chosen - the router's,
    /// or the Open With chooser's pick - so that both fetch a remote
    /// file the same way before anything is handed it.</summary>
    public bool OpenVia(OpenRoute route, string path, bool isDir)
    {
        switch (route)
        {
            case OpenRoute.Internal(var program):
                if (isDir && !Drives.IsLocal(path)
                    && Definitions.FirstOrDefault(d => d.Name == program) is { } taker
                    && !taker.CanOpenFolder(path))
                {
                    Active?.App.Announce($"{program} cannot open folders on a remote drive");
                    return false;
                }
                // The user just activated this path from a list, so the
                // program name would be noise on top of the focus read.
                if (Drives.IsLocal(path) || isDir || Active is not { } opener)
                    return Spawn(program, argument: path, SwitchAnnouncement.FocusOnly) is not null;
                // A remote file is fetched first, the way the program
                // says it takes one, and the program spawned once it
                // has landed: its own read or materialize then finishes
                // inline, so the spawn's focus read is of the loaded
                // document and nothing speaks in between (the
                // repository CLAUDE.md, section 5.3). Only a program
                // that needs a real file puts one in the cache.
                var transfers = Drives.For(opener.App);
                void SpawnIfLanded(Outcome<string> outcome)
                {
                    if (outcome.Completed)
                        Spawn(program, argument: path, SwitchAnnouncement.FocusOnly);
                }
                var definition = Definitions.FirstOrDefault(d =>
                    string.Equals(d.Name, program, StringComparison.Ordinal));
                switch (definition?.RemoteFiles)
                {
                    case RemoteFiles.Bytes:
                        transfers.ReadAhead(path, SpawnIfLanded);
                        return true;
                    case RemoteFiles.CachedFile:
                        transfers.Materialize(path, SpawnIfLanded);
                        return true;
                    default:
                        opener.App.Announce($"{program} cannot open files on a remote drive");
                        return false;
                }
            default:
                if (Drives.IsLocal(path) || isDir || Active is not { } active)
                    return OpenExternally(route, path);
                // An external program needs a real file, and may save
                // it: check it out under its own name, with a ticket
                // that sends the saves back (section 5.9). The
                // transfer's own dialogs speak for it, so this is
                // "opened" from here.
                Drives.For(active.App).CheckOut(path, outcome =>
                {
                    if (outcome.Completed)
                        OpenExternally(route, outcome.Value);
                });
                return true;
        }
    }

    /// <summary>The tickets' news, in the shell's voice: these happen
    /// while the user is in another program, so nothing else would say
    /// them. A conflict is a question on the active app.</summary>
    private void PollTickets()
    {
        foreach (var news in Drives.Tickets.Poll())
        {
            var ticket = news.Ticket;
            switch (news)
            {
                case TicketEvent.Uploaded:
                    Announce($"Uploaded {ticket.Spoken}");
                    break;
                case TicketEvent.Failed(_, var message):
                    Announce($"Could not upload {ticket.Spoken}: {message}. It will be tried again");
                    break;
                case TicketEvent.Conflict when Active is { } active:
                    active.App.Confirm(
                        $"{Drives.DisplayName(ticket.Remote)} changed on {Drives.DriveName(ticket.Remote)} "
                        + "after you opened it. Replace it with your copy?",
                        onYes: () => Drives.Tickets.Overwrite(ticket),
                        onNo: () => Drives.Tickets.Keep(ticket));
                    break;
                case TicketEvent.Conflict:
                    Drives.Tickets.Keep(ticket);
                    Announce($"Did not upload {ticket.Spoken}: it changed there after you opened it");
                    break;
            }
        }
    }

    /// <summary>Whether a path names a directory, on whatever drive
    /// it is on. An unknown drive is not a directory.</summary>
    public bool IsDirectory(string path)
    {
        try
        {
            return Drives.IsLocal(path) ? Directory.Exists(path) : Drives.IsDirectory(path);
        }
        catch (DriveException)
        {
            return false;
        }
    }

    private bool OpenExternally(OpenRoute route, string path)
    {
        switch (route)
        {
            case OpenRoute.External(var exe):
                if (Opener.OpenWithExe(path, exe))
                    return true;
                Active?.App.Announce($"Could not start {Path.GetFileNameWithoutExtension(exe)}");
                return false;
            case OpenRoute.Handler(var id):
                if (Opener.OpenWithHandler(path, id))
                    return true;
                Active?.App.Announce($"Could not open {Path.GetFileName(path)}");
                return false;
            case OpenRoute.RunExecutable:
                if (Opener.OpenWithSystemDefault(path))
                    return true;
                Active?.App.Announce($"Could not run {Path.GetFileName(path)}");
                return false;
            case OpenRoute.SystemDialog:
                Opener.OpenWithSystemDialog(path);
                return true;
            default:
                throw new InvalidOperationException($"unknown route for {path}");
        }
    }

    private const int FlushIntervalMs = 1000;
    private long _lastFlushMs;

    /// <summary>The per-instance tickers all land here; one SaveState
    /// per interval regardless of how many apps are running.</summary>
    private void OnFlushTick()
    {
        var now = Environment.TickCount64;
        if (now - _lastFlushMs < FlushIntervalMs - 100)
            return;
        _lastFlushMs = now;
        SaveState();
    }

    /// <summary>Snapshots the shell-owned state (recency, learned,
    /// routing) into its settings documents and flushes every changed
    /// document - programs' included. Runs periodically, on window
    /// focus loss, and at exit; unchanged documents cost a comparison,
    /// not a write.</summary>
    public void SaveState()
    {
        Settings.Replace("recency", Recency.ToSettings(), RecencyJsonContext.Default.RecencySettings);
        Settings.Replace("learned", Learned.ToSettings(), LearnedJsonContext.Default.LearnedSettings);
        Settings.Replace("routing", Router.ToSettings(), RoutingJsonContext.Default.RoutingSettings);
        Settings.Flush();
    }
}
