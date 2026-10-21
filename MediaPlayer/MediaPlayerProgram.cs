using Lightspeed.Core;
using Lightspeed.Files;
using Srui;
using Srui.Audio;

[assembly: ProgramAssembly(typeof(Lightspeed.MediaPlayer.MediaPlayerEntry))]

namespace Lightspeed.MediaPlayer;

/// <summary>
/// Media Player - playlists over one merged timeline. The exact-batch
/// tests in Tests/MediaPlayerTests.cs are normative.
/// </summary>
public sealed class MediaPlayerEntry : IProgramEntry
{
    /// <inheritdoc/>
    public IEnumerable<ProgramDefinition> Programs(ProgramServices services) =>
        new[] { MediaPlayerProgram.Create(services.Index) };
}

public static class MediaPlayerProgram
{
    public const string ProgramName = "Media Player";

    /// <summary>The settings document - shared with
    /// <see cref="PlaylistSearchProvider"/>, which reads it outside a
    /// program context.</summary>
    internal const string SettingsDocument = "media-player";

    public static ProgramDefinition Create(FileIndexService index) => Create(index, null);

    /// <param name="created">Hands a test the instance as it is built,
    /// so the headless suite can read state the widgets do not show.
    /// Per definition, never global: two shells in two tests do not
    /// see each other's players.</param>
    internal static ProgramDefinition Create(
        FileIndexService index, Action<PlayerInstance>? created) => new()
    {
        Name = ProgramName,
        SettingsKey = SettingsDocument,
        Capabilities = new Capability[]
        {
            new Capability.OpensFiles(AudioFiles.Claimed) { Remote = RemoteFiles.CachedFile },
            new Capability.OpensFolders { Remote = true },
            new Capability.ContributesSearch(shell => new PlaylistSearchProvider(shell.Settings)),
            new Capability.DeclaresSettings(DeclareSettings),
        },
        Build = context =>
        {
            var player = new PlayerInstance(context, index);
            created?.Invoke(player);
        },
    };

    /// <summary>The player's settings for the Settings screen, bound
    /// to the shared document - the same live object every running
    /// player reads, so a change applies at once. The clear-positions
    /// actions are palette commands on a player, not settings.</summary>
    internal static IReadOnlyList<SettingDescriptor> DeclareSettings(Shell shell)
    {
        var s = shell.Settings.Get(SettingsDocument, MediaPlayerJsonContext.Default.MediaPlayerSettings);
        var keywords = new[] { "media player", "playback", "music" };
        return new SettingDescriptor[]
        {
            new SettingDescriptor.Toggle(
                "Remember position in saved playlists",
                "Resume a saved playlist, folder, or m3u where it was left.",
                Get: () => s.SavePositionPlaylists,
                Set: on =>
                {
                    s.SavePositionPlaylists = on;
                    return null;
                })
            {
                Keywords = keywords.Append("resume").ToArray(),
            },
            new SettingDescriptor.Choice(
                "Remember position in individual files",
                "Resume a file opened on its own where it was left - never, always, or only past a length.",
                Options: () => PlayerInstance.FilePositionOptions,
                Get: () => Math.Clamp(
                    s.SavePositionFilesIndex, 0, PlayerInstance.FilePositionOptions.Length - 1),
                Set: index =>
                {
                    s.SavePositionFilesIndex = index;
                    return null;
                })
            {
                Keywords = keywords.Append("resume").Append("audiobook").ToArray(),
            },
            new SettingDescriptor.Toggle(
                "Announce when playing file changes",
                "Say the next track when one ends, and the end of the playlist.",
                Get: () => s.AnnouncePlayback,
                Set: on =>
                {
                    s.AnnouncePlayback = on;
                    return null;
                })
            {
                Keywords = keywords.Append("now playing").ToArray(),
            },
            new SettingDescriptor.Choice(
                "Opened files, for new players",
                "What a new player does with files opened while it runs: ignore them so another player opens, add them, add and play, or replace its playlist.",
                Options: () => PlayerInstance.OpeningModeNames.Select(m => m.Name).ToArray(),
                Get: () => Math.Max(0, Array.FindIndex(
                    PlayerInstance.OpeningModeNames, m => m.Mode == s.DefaultOpeningMode)),
                Set: index =>
                {
                    s.DefaultOpeningMode = PlayerInstance.OpeningModeNames[index].Mode;
                    return null;
                })
            {
                Keywords = keywords.Append("sent to").Append("feed").Append("enqueue").ToArray(),
            },
        };
    }
}

/// <summary>The step list: its label is the live position display,
/// renamed from the ticker with the name kept out of the reading, so
/// speech only carries it on focus and announcements.</summary>
internal sealed class StepList : ListBox
{
    public StepList(IWidgetContainer parent)
        : base(parent, "Seek Step", SeekStep.All.Select(s => s.Label).ToArray())
    {
        // Typed letters fall through to the player's plain-letter
        // commands; a four-item list has no need of prefix search.
        Typeahead = false;
    }

    public void SetLabel(string label)
    {
        Name = label;
        Suppress(Fields.Name);
    }

    /// <summary>Move the cursor for a step chosen by command; the
    /// command's own announcement names it.</summary>
    public void JumpTo(int index)
    {
        SelectedIndex = index;
        Suppress(Fields.Value, Fields.Position);
    }
}

/// <summary>Play/Pause button whose name follows playback state
/// without a reading - the transport announcements carry the news.</summary>
internal sealed class TransportButton : Button
{
    public TransportButton(IWidgetContainer parent) : base(parent, "Play")
    {
    }

    public void SetLabel(string label)
    {
        Name = label;
        Suppress(Fields.Name);
    }
}

/// <summary>The effects list. The chain's commands ride on the widget
/// (Space adds, Enter edits, Delete removes, Shift+Up/Down reorder),
/// so they are visible in the palette exactly while the list is
/// focused and need no "only from the effects list" gate. Typeahead
/// is off: the command keys and the player's plain-letter commands
/// stay live.</summary>
internal sealed class FxList : ListBox<PlayerInstance.FxItem>, ICommandOwner
{
    public CommandSet Commands { get; }

    public FxList(IWidgetContainer parent, CommandBindings? bindings)
        : base(parent, "Effects", Array.Empty<PlayerInstance.FxItem>(), numbered: true)
    {
        Typeahead = false;
        Commands = new CommandSet(bindings, "Effects");
    }

    /// <summary>Move the cursor for a chain edit whose own announcement
    /// names the landing.</summary>
    public void JumpTo(int index)
    {
        SelectedIndex = index;
        Suppress(Fields.Value, Fields.Position);
    }

    /// <summary>Replace the lines - for the add, whose editor opens on
    /// top in the same keypress and takes the reading with it.</summary>
    public void SetQuietly(IReadOnlyList<PlayerInstance.FxItem> items) => Items = items;

    /// <summary>Read the selection as a landing - for the remove, where
    /// the items are rebuilt and the cursor's place is the news.</summary>
    public void SpeakSelection()
    {
        RereadItem();
        Reread(Fields.Count);
    }

    protected override bool OnInput(in InputEvent input) =>
        Commands.TryHandle(input) || base.OnInput(input);

    public override bool ReservesKey(KeyCombo combo) =>
        Commands.Reserves(combo) || base.ReservesKey(combo);
}

internal sealed partial class PlayerInstance
{
    private readonly ProgramContext _context;
    private readonly FileIndexService _index;
    private readonly FileDialogs _dialogs;
    private readonly MediaPlayerSettings _settings;

    private readonly List<PlaylistEntry> _entries = new();
    private int _currentTrack;
    private bool _playing;
    private bool _holdAtEnd;
    private int _volume;
    /// <summary>Playback rate as a count of 2^(1/120) steps from
    /// natural - ten cents each, ten to a semitone. An integer so
    /// that a semitone up and a semitone down land on exactly 1 again;
    /// the rate is derived from it, never accumulated.</summary>
    private int _rateSteps;
    private string? _playlistId;
    private OpeningMode _openingMode;
    /// <summary>Whether the FX chain follows the playlist across
    /// opens. It does for a collection - a folder, an m3u, a saved
    /// playlist - and not for a single file, which has no chain of its
    /// own beyond the session.</summary>
    private bool _fxPersists;
    private List<FxDef> _fxChain = new();
    private readonly List<string> _pendingSpeech = new();
    private ulong _lastSaveMs;

    private IAudioChannel? _audio;
    private string? _loadedPath;

    private readonly TransportButton _playButton;
    private readonly Slider _volumeSlider;
    private readonly StepList _stepList;
    private readonly ListBox<TrackItem> _tracks;
    private readonly FxList _fxList;

    private Shell Shell => _context.Shell;
    private SruiApp App => _context.App;

    // -- Drives --

    private DriveTransfers Transfers => _index.Drives.For(App);

    /// <summary>Which load the audio is waiting on: a materialize that
    /// lands after the user has moved to another track is dropped.</summary>
    private int _loadGeneration;

    /// <summary>Whether the load in flight should play when it lands
    /// late: set by the caller that would have pressed Play had the
    /// file been here.</summary>
    private bool _playOnLand;

    private DriveEntry? StatQuietly(string path)
    {
        try
        {
            return _index.Drives.Stat(path);
        }
        catch (DriveException)
        {
            return null;
        }
    }

    private bool IsDirectoryPath(string path) =>
        Drives.IsLocal(path) ? Directory.Exists(path) : StatQuietly(path) is { IsDirectory: true };

    private bool IsFilePath(string path) =>
        Drives.IsLocal(path) ? File.Exists(path) : StatQuietly(path) is { IsDirectory: false };

    private bool ZeroByte(string path) =>
        Drives.IsLocal(path)
            ? AudioFiles.IsZeroByte(path)
            : StatQuietly(path) is { IsDirectory: false, Size: 0 };

    /// <summary>Playable files under a folder on any drive: the local
    /// walk, or a recursive listing through the drive - which carries
    /// sizes, so zero-byte files are skipped without a probe.</summary>
    private List<string> CollectAudioFiles(string directory)
    {
        if (Drives.IsLocal(directory))
            return AudioFiles.CollectAudioFiles(directory);
        var files = new List<string>();
        void Walk(string dir)
        {
            IReadOnlyList<DriveEntry> entries;
            try
            {
                entries = _index.Drives.List(dir);
            }
            catch (DriveException)
            {
                return;
            }
            foreach (var entry in entries)
            {
                var path = Drives.Combine(dir, entry.Name);
                if (entry.IsDirectory)
                    Walk(path);
                else if (AudioFiles.IsPlayable(Executables.ExtensionOf(entry.Name)) && entry.Size != 0)
                    files.Add(path);
            }
        }
        Walk(directory);
        files.Sort(StringComparer.OrdinalIgnoreCase);
        return files;
    }

    public PlayerInstance(ProgramContext context, FileIndexService index)
    {
        _context = context;
        _index = index;
        _dialogs = new FileDialogs(App, index, context.Shell.Bindings);
        _settings = context.Settings(MediaPlayerJsonContext.Default.MediaPlayerSettings);
        _volume = Math.Clamp(_settings.Volume, 0, 100);
        _openingMode = _settings.DefaultOpeningMode;
        context.OpenClaim = TakeOpening;
        _settings.SavePositionFilesIndex = Math.Clamp(
            _settings.SavePositionFilesIndex, 0, FilePositionOptions.Length - 1);

        _playButton = new TransportButton(App);
        _playButton.Activated += TogglePlayPause;
        // Alt+letter jumps for the whole view: transport and volume as
        // in Rust, the three lists (T/L/F below) as additions.
        _playButton.AddShortcut(KeyCombo.WithAlt(Key.Char('p')));
        _volumeSlider = new Slider(App, "Volume", _volume, 0, 100, smallStep: 1,
            largeStep: 10, unit: "%");
        _volumeSlider.AddShortcut(KeyCombo.WithAlt(Key.Char('v')));
        _volumeSlider.Changed += () =>
        {
            _volume = (int)_volumeSlider.Number;
            if (_audio is { } audio)
                audio.Volume = _volume / 100f;
        };
        _stepList = new StepList(App);
        _stepList.AddShortcut(KeyCombo.WithAlt(Key.Char('t')));
        _tracks = new ListBox<TrackItem>(App, "Playlist", Array.Empty<TrackItem>(),
            numbered: true, activateItems: true);
        _tracks.AddShortcut(KeyCombo.WithAlt(Key.Char('l')));
        _tracks.Activated += () =>
        {
            if (_tracks.SelectedItem is { } item)
            {
                StartTrack(item.Index);
                AnnouncePlaying();
            }
        };
        _fxList = new FxList(App, context.Shell.Bindings);
        _fxList.AddShortcut(KeyCombo.WithAlt(Key.Char('f')));

        BuildCommands();

        var ticker = App.StartTicker(100);
        ticker.Tick += OnTick;
        context.Hosted.Closed += () =>
        {
            SavePosition();
            SyncSettings();
            _audio?.Dispose();
            _audio = null;
        };

        LoadArgument(context.Argument);
        RefreshTracks();
        RefreshFxList();
        UpdateTaskName();
    }

    // -- Argument loading --

    private void LoadArgument(string? argument)
    {
        if (argument is not string target || target.Length == 0)
            return;
        if (IsDirectoryPath(target))
        {
            LoadFolder(target);
            StartRestored();
        }
        else if (IsFilePath(target))
        {
            // A remote m4b or m3u may land late; then LoadPath itself
            // starts the restored track once it has.
            if (LoadPath(target))
                StartRestored();
        }
        else if (_settings.SavedPlaylists.ContainsKey(target))
        {
            LoadSavedPlaylist(target);
        }
        else
        {
            _pendingSpeech.Add($"No saved playlist named {target}");
        }
    }

    // -- Opened files while running --

    internal OpeningMode OpeningMode => _openingMode;

    internal void SetOpeningMode(OpeningMode mode)
    {
        _openingMode = mode;
        UpdateTaskName();
        Speak(mode switch
        {
            OpeningMode.Add => "Adding opened files",
            OpeningMode.AddAndPlay => "Adding and playing opened files",
            OpeningMode.Replace => "Replacing the playlist with opened files",
            _ => "Ignoring opened files",
        });
    }

    /// <summary>The shell's ask when the program is spawned with an
    /// argument while this player runs. Speech follows the ordinary
    /// background rule: nothing for an add, and the playing
    /// announcement, gated as auto-advance is, waits for the
    /// foreground. The shell says "Sent to" on the user's side.</summary>
    private bool TakeOpening(string argument)
    {
        if (_openingMode == OpeningMode.Ignore)
            return false;
        if (_openingMode == OpeningMode.Replace)
        {
            if (!IsDirectoryPath(argument) && !IsFilePath(argument)
                && !_settings.SavedPlaylists.ContainsKey(argument))
                return false;
            SavePosition();
            ClearPlaylist();
            _playlistId = null;
            LoadArgument(argument);
            if (_entries.Count == 0 && _audio is { IsLoaded: true } audio)
                audio.Pause();
            RefreshTracks();
            RefreshFxList();
            if (_settings.AnnouncePlayback)
                AnnouncePlaying();
            return true;
        }
        if (EntriesFor(argument) is not { } incoming)
            return false;
        var wasEmpty = _entries.Count == 0;
        var first = _entries.Count;
        _entries.AddRange(incoming);
        RefreshTracks();
        if (_entries.Count == 0)
            return true;
        if (wasEmpty && _playlistId is null)
        {
            _playlistId = argument;
            _fxPersists = false;
        }
        if (_openingMode == OpeningMode.AddAndPlay || wasEmpty)
        {
            StartTrack(Math.Min(first, _entries.Count - 1));
            if (_settings.AnnouncePlayback)
                AnnouncePlaying();
        }
        return true;
    }

    /// <summary>The entries an opened argument would add: a folder's
    /// audio files, an m3u's lines, a saved playlist's entries, or one
    /// file; null when it is none of those.</summary>
    private List<PlaylistEntry>? EntriesFor(string argument)
    {
        var taken = new List<PlaylistEntry>();
        // AddEntryFor appends to _entries; collect through it so a
        // chaptered m4b expands the same way it does on load.
        void Collect(string path)
        {
            if (ZeroByte(path))
            {
                _pendingSpeech.Add($"{Path.GetFileName(path)} is 0 bytes");
                return;
            }
            var count = _entries.Count;
            // A remote m4b taken this way is one entry without its
            // chapters: the collector is synchronous, and the chapter
            // table needs the file.
            if (!Drives.IsLocal(path) && Executables.ExtensionOf(path) == "m4b")
                AddAudioFile(path);
            else
                AddEntryFor(path);
            taken.AddRange(_entries.Skip(count));
            _entries.RemoveRange(count, _entries.Count - count);
        }
        if (IsDirectoryPath(argument))
        {
            foreach (var file in CollectAudioFiles(argument))
                Collect(file);
        }
        else if (IsFilePath(argument))
        {
            if (Executables.ExtensionOf(argument) is "m3u" or "m3u8")
                foreach (var line in ReadM3u(argument))
                    Collect(line);
            else
                Collect(argument);
        }
        else if (_settings.SavedPlaylists.TryGetValue(argument, out var saved))
            taken.AddRange(saved);
        else
            return null;
        return taken;
    }

    /// <summary>The initial-spawn start: begin at the restored track
    /// and apply the restored offset once audio is up.</summary>
    private void StartRestored()
    {
        if (_entries.Count == 0)
            return;
        StartTrack(_currentTrack);
        ApplyRestoredPosition();
    }

    // -- Playlist loading --

    /// <summary>Load one path as the playlist. True when the playlist
    /// is built on return; false when a remote audiobook is still
    /// coming down, in which case the landing builds it and starts
    /// the restored track itself.</summary>
    private bool LoadPath(string path)
    {
        if (ZeroByte(path))
        {
            _pendingSpeech.Add($"{Path.GetFileName(path)} is 0 bytes");
            return true;
        }
        var extension = Executables.ExtensionOf(path);
        if (extension == "m4b")
        {
            // The chapter table is read from the file itself, so a
            // remote audiobook is fetched first - inline within the
            // budget, else behind the progress dialog.
            var built = false;
            Transfers.Materialize(path, outcome =>
            {
                if (!outcome.Completed)
                    return;
                ClearPlaylist();
                AddM4b(outcome.Value, entryPath: path);
                _playlistId = path;
                _fxPersists = false;
                RestorePosition();
                built = true;
                if (outcome.Deferred)
                {
                    RefreshTracks();
                    StartRestored();
                    UpdateTaskName();
                }
            });
            return built;
        }
        if (extension is "m3u" or "m3u8")
        {
            LoadM3u(path);
        }
        else
        {
            AddAudioFile(path);
            _playlistId = path;
            _fxPersists = false;
            RestorePosition();
        }
        return true;
    }

    private void LoadFolder(string directory)
    {
        ClearPlaylist();
        foreach (var file in CollectAudioFiles(directory))
            AddEntryFor(file);
        _playlistId = directory;
        _fxPersists = true;
        RestoreFxChain();
        RestorePosition();
    }

    private void LoadM3u(string path)
    {
        List<string> lines;
        try
        {
            lines = ReadM3u(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DriveException)
        {
            return;
        }
        ClearPlaylist();
        _playlistId = Path.GetFileNameWithoutExtension(path);
        _fxPersists = true;
        RestoreFxChain();
        foreach (var line in lines)
            if (!ZeroByte(line))
                AddEntryFor(line);
        RestorePosition();
    }

    /// <summary>An m3u's existing files, in order. A playlist is small,
    /// so a remote one comes through the blocking gate; a remote line
    /// is kept unchecked, and speaks for itself when it is played.</summary>
    private List<string> ReadM3u(string path)
    {
        var text = Drives.IsLocal(path)
            ? File.ReadAllText(path)
            : System.Text.Encoding.UTF8.GetString(_index.Drives.ReadSmall(path));
        var lines = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            if (Drives.IsLocal(line) ? File.Exists(line) : true)
                lines.Add(line);
        }
        return lines;
    }

    /// <summary>Adds a path (m4b expands to chapters).</summary>
    internal void AddEntryFor(string path)
    {
        if (Executables.ExtensionOf(path) == "m4b")
            AddM4b(path);
        else
            AddAudioFile(path);
    }

    /// <summary>One entry for a file. A remote file's duration is not
    /// probed - that needs the bytes - and stays 0, unknown, until the
    /// track is loaded, when the channel's length fills it in.</summary>
    private void AddAudioFile(string path)
    {
        var duration = Drives.IsLocal(path) ? Shell.Audio.ProbeDurationMs(path) : 0;
        _entries.Add(new PlaylistEntry(path, Path.GetFileName(path), 0, duration));
    }

    /// <summary>Chapter entries from an audiobook. The table is read
    /// from <paramref name="path"/>, a real file; the entries carry
    /// <paramref name="entryPath"/>, the path the playlist knows the
    /// book by, which for a remote book is the remote path.</summary>
    private void AddM4b(string path, string? entryPath = null)
    {
        entryPath ??= path;
        M4bMetadata meta;
        try
        {
            meta = M4bChapters.ExtractMetadata(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _pendingSpeech.Add(
                $"Could not read chapters for {Path.GetFileName(entryPath)}: {e.Message}");
            AddAudioFile(entryPath);
            return;
        }
        if (meta.Chapters.Count == 0)
        {
            _entries.Add(new PlaylistEntry(
                entryPath, Path.GetFileName(entryPath), 0, meta.TotalDurationMs));
            return;
        }
        for (var i = 0; i < meta.Chapters.Count; i++)
        {
            var chapter = meta.Chapters[i];
            var duration = chapter.DurationMs > 0
                ? chapter.DurationMs
                : i == meta.Chapters.Count - 1
                    ? meta.TotalDurationMs - chapter.StartMs
                    : 0;
            _entries.Add(new PlaylistEntry(entryPath, chapter.Title, chapter.StartMs, duration));
        }
    }

    private void ClearPlaylist()
    {
        _playing = false;
        _entries.Clear();
        _currentTrack = 0;
        _fxChain.Clear();
    }

    internal void LoadSavedPlaylist(string name)
    {
        if (!_settings.SavedPlaylists.TryGetValue(name, out var entries))
        {
            Speak($"Failed to load {name}");
            return;
        }
        ClearPlaylist();
        _playlistId = name;
        _fxPersists = true;
        _entries.AddRange(entries);
        RestoreFxChain();
        RefreshTracks();
        RefreshFxList();
        if (_entries.Count == 0)
        {
            Speak($"Playlist {name} is empty");
            return;
        }
        RestorePosition();
        StartTrack(_currentTrack);
        ApplyRestoredPosition();
        AnnouncePlaying();
        UpdateTaskName();
    }

    private bool IsChaptered =>
        _entries.Count > 1 && _entries.All(e =>
            string.Equals(e.Path, _entries[0].Path, StringComparison.OrdinalIgnoreCase));

    // -- Audio plumbing --

    private IAudioChannel EnsureAudio() => _audio ??= _context.OpenAudioChannel();

    /// <summary>Position the engine at an offset into an entry; the
    /// same-file seek fast path covers chapter transitions, but a
    /// consumed (at-end) channel reloads. Never touches _playing.</summary>
    private void LoadOrSeek(int index, ulong offsetIntoEntry)
    {
        if (index >= _entries.Count)
            return;
        _currentTrack = index;
        var entry = _entries[index];
        var absolute = entry.StartMs + offsetIntoEntry;

        var canSeekInPlace = _audio is { IsLoaded: true } current
            && string.Equals(_loadedPath, entry.Path, StringComparison.OrdinalIgnoreCase)
            && !current.AtEnd;
        if (canSeekInPlace)
        {
            _audio!.PositionMs = absolute;
            return;
        }

        // A real file for the decoder: the path itself locally, the
        // cache copy for a remote - inline within the budget, else
        // behind the progress dialog, landing later.
        var generation = ++_loadGeneration;
        Transfers.Materialize(entry.Path, outcome =>
        {
            if (generation != _loadGeneration)
                return; // the user moved on while it came down
            if (!outcome.Completed)
            {
                _playing = false;
                _loadedPath = null;
                RefreshPlayButton();
                UpdateTaskName();
                return;
            }
            LoadLocal(index, outcome.Value, absolute);
            if (!outcome.Deferred)
                return;
            // Landed late: the caller has been and gone. Do what it
            // would have done had the file been here.
            if (_playOnLand && _audio is { IsLoaded: true } landed && _loadedPath is not null)
            {
                landed.Play();
                _playing = true;
                AnnouncePlaying();
            }
            RefreshPlayButton();
            UpdateTaskName();
        });
    }

    /// <summary>Load a real file into the channel for an entry and
    /// position it. Fills in a duration the playlist did not know.</summary>
    private void LoadLocal(int index, string localPath, ulong absolute)
    {
        var entry = _entries[index];
        var audio = EnsureAudio();
        try
        {
            audio.Load(localPath);
        }
        catch (AudioException e)
        {
            Speak(e.Message);
            _playing = false;
            _loadedPath = null;
            return;
        }
        _loadedPath = entry.Path;
        if (entry.DurationMs == 0 && audio.LengthMs > entry.StartMs)
            _entries[index] = entry with { DurationMs = audio.LengthMs - entry.StartMs };
        audio.Volume = _volume / 100f;
        audio.Pitch = (float)Rate;
        audio.PositionMs = absolute;
        ApplyFxChain();
        // The next track, if remote, comes down while this one plays.
        if (index + 1 < _entries.Count)
            Transfers.Prefetch(_entries[index + 1].Path);
    }

    private void StartTrack(int index)
    {
        if (index >= _entries.Count)
            return;
        _holdAtEnd = false;
        _playOnLand = true;
        LoadOrSeek(index, 0);
        if (_audio is { IsLoaded: true } audio && _loadedPath is not null)
        {
            audio.Play();
            _playing = true;
        }
        UpdateTaskName();
        RefreshPlayButton();
    }

    internal int TrackCount => _entries.Count;

    internal string CurrentTrackName =>
        _currentTrack < _entries.Count ? _entries[_currentTrack].Title : "unknown";

    // -- Transport --

    /// <summary>"Playing X" - only when the track actually started:
    /// a failed load already spoke its refusal, and announcing
    /// playback over it would be a lie.</summary>
    private void AnnouncePlaying()
    {
        if (_playing)
            Speak($"Playing {CurrentTrackName}");
    }

    internal void TogglePlayPause()
    {
        if (_entries.Count == 0)
        {
            Speak("Playlist is empty");
            return;
        }
        if (_audio is not { IsLoaded: true } audio || _loadedPath is null)
        {
            StartTrack(_currentTrack);
            AnnouncePlaying();
            return;
        }
        if (_playing)
        {
            audio.Pause();
            _playing = false;
            Speak("Paused");
        }
        else
        {
            audio.Play();
            _playing = true;
            Speak($"Playing {CurrentTrackName}");
        }
        RefreshPlayButton();
    }

    internal void Stop()
    {
        SavePosition();
        SyncSettings();
        if (_audio is { IsLoaded: true } audio)
            audio.Stop();
        _loadedPath = null;
        _playing = false;
        Speak("Stopped");
        RefreshPlayButton();
    }

    internal void SkipTrack(int delta)
    {
        if (_entries.Count == 0)
        {
            Speak("Playlist is empty");
            return;
        }
        var target = Math.Clamp(_currentTrack + delta, 0, _entries.Count - 1);
        if (target == _currentTrack)
        {
            Speak(delta > 0 ? "last track" : "first track");
            return;
        }
        StartTrack(target);
        AnnouncePlaying();
    }

    private void CheckAutoAdvance()
    {
        if (!_playing || _entries.Count == 0 || _audio is not { IsLoaded: true } audio)
            return;
        var entry = _entries[_currentTrack];
        var atEnd = entry.StartMs > 0 || IsChaptered
            ? audio.PositionMs >= entry.StartMs + entry.DurationMs
            : audio.AtEnd;
        if (!atEnd || _holdAtEnd)
            return;
        if (_currentTrack + 1 < _entries.Count)
        {
            StartTrack(_currentTrack + 1);
            if (_settings.AnnouncePlayback && _playing)
                Speak($"Now playing {CurrentTrackName}");
        }
        else
        {
            _playing = false;
            audio.Pause();
            if (_settings.AnnouncePlayback)
                Speak("End of playlist");
            RefreshPlayButton();
        }
    }

    internal void AdjustVolume(int delta)
    {
        _volume = Math.Clamp(_volume + delta, 0, 100);
        if (_audio is { } audio)
            audio.Volume = _volume / 100f;
        _volumeSlider.Number = _volume;
        _volumeSlider.Suppress(Fields.Number);
        Speak($"{_volume}%");
    }

    /// <summary>Two octaves either way.</summary>
    private const int MaxRateSteps = 240;

    /// <summary>The playback rate, 1 for natural. Rounded to six
    /// places so what is applied is what is spoken.</summary>
    internal double Rate => Math.Round(Math.Pow(2, _rateSteps / 120.0), 6);

    /// <summary>Move the playback rate by <paramref name="steps"/>
    /// steps of 2^(1/120), or to natural when 0, and speak the
    /// result to three places: "1.059 play rate".</summary>
    internal void AdjustRate(int steps)
    {
        _rateSteps = steps == 0 ? 0 : Math.Clamp(_rateSteps + steps, -MaxRateSteps, MaxRateSteps);
        if (_audio is { } audio)
            audio.Pitch = (float)Rate;
        Speak($"{Rate:0.000} play rate");
    }

    // -- The merged timeline --

    private ulong TotalDurationMs => _entries.Aggregate(0UL, (sum, e) => sum + e.DurationMs);

    private ulong TrackOffsetMs(int index) =>
        _entries.Take(index).Aggregate(0UL, (sum, e) => sum + e.DurationMs);

    internal ulong GlobalPositionMs()
    {
        if (_audio is not { IsLoaded: true } audio || _loadedPath is null)
            return TrackOffsetMs(_currentTrack);
        var entry = _entries.Count > _currentTrack ? _entries[_currentTrack] : null;
        var entryStart = entry?.StartMs ?? 0;
        var entryDuration = entry?.DurationMs ?? 0;
        // At end, the backend's report is unreliable; the entry's known
        // duration stands in - this is what lets "seek back from the
        // end" compute a sensible target.
        var withinEntry = audio.AtEnd
            ? entryDuration
            : Saturating(audio.PositionMs, entryStart);
        return TrackOffsetMs(_currentTrack) + withinEntry;
    }

    private static ulong Saturating(ulong value, ulong minus) =>
        value > minus ? value - minus : 0;

    internal void SeekToGlobal(ulong positionMs)
    {
        if (_entries.Count == 0)
            return;
        var remaining = positionMs;
        var target = _entries.Count - 1;
        for (var i = 0; i < _entries.Count; i++)
        {
            if (remaining < _entries[i].DurationMs || i == _entries.Count - 1)
            {
                target = i;
                break;
            }
            remaining -= _entries[i].DurationMs;
        }
        // Seeking out of auto-paused-at-end resumes playback; detect
        // before LoadOrSeek invalidates the channel.
        var wasAtEnd = _audio is { IsLoaded: true } current && _loadedPath is not null
            && current.AtEnd;
        var wasPlaying = _playing;
        _playOnLand = wasPlaying || wasAtEnd;
        LoadOrSeek(target, remaining);
        if ((wasPlaying || wasAtEnd) && _audio is { IsLoaded: true } audio && _loadedPath is not null)
        {
            audio.Play();
            _playing = true;
            RefreshPlayButton();
        }
        UpdateTaskName();
    }

    internal void Seek(bool forward)
    {
        if (_entries.Count == 0)
        {
            Speak("Playlist is empty");
            return;
        }
        var step = SeekStep.All[_stepList.SelectedIndex];
        switch (step)
        {
            case SeekStep.Files(var count):
                SkipTrack(forward ? count : -count);
                return;
            case SeekStep.BeginningOrEnd:
            {
                var trackOffset = TrackOffsetMs(_currentTrack);
                ulong target;
                if (forward)
                {
                    _holdAtEnd = true;
                    var duration = _entries[_currentTrack].DurationMs;
                    target = trackOffset + Saturating(duration, 1);
                }
                else
                {
                    _holdAtEnd = false;
                    target = trackOffset;
                }
                SeekToGlobal(target);
                break;
            }
            case SeekStep.Time(var ms, _):
            {
                _holdAtEnd = false;
                var position = (long)GlobalPositionMs() + (forward ? (long)ms : -(long)ms);
                var total = TotalDurationMs;
                SeekToGlobal((ulong)Math.Clamp(position, 0, (long)total));
                break;
            }
        }
        Speak($"{PlayerFormat.Duration(GlobalPositionMs())} of {PlayerFormat.Duration(TotalDurationMs)}");
    }

    internal void ChangeSeekStep(int direction)
    {
        var target = Math.Clamp(
            _stepList.SelectedIndex + direction, 0, SeekStep.All.Count - 1);
        _stepList.JumpTo(target);
        Speak(SeekStep.All[target].Label);
    }

    internal void AnnouncePosition()
    {
        if (_entries.Count == 0)
        {
            Speak("No audio loaded");
            return;
        }
        Speak($"{PlayerFormat.Duration(GlobalPositionMs())} of {PlayerFormat.Duration(TotalDurationMs)}");
    }

    // -- Position persistence --

    internal static readonly string[] FilePositionOptions =
    {
        "Never", "Always", "Longer than 1 minute", "Longer than 5 minutes",
        "Longer than 10 minutes", "Longer than 30 minutes", "Longer than 1 hour",
    };

    private static readonly ulong[] FilePositionThresholdsMs =
    {
        0, 0, 60_000, 300_000, 600_000, 1_800_000, 3_600_000,
    };

    private static bool IsFilePathId(string id) =>
        id.Contains('/') || id.Contains('\\') || id.Contains('.');

    internal void SavePosition()
    {
        if (_playlistId is not { } id || _entries.Count == 0)
            return;
        var isFile = IsFilePathId(id);
        if (isFile)
        {
            if (_settings.SavePositionFilesIndex == 0)
                return;
            var threshold = FilePositionThresholdsMs[_settings.SavePositionFilesIndex];
            if (TotalDurationMs < threshold)
                return;
        }
        else if (!_settings.SavePositionPlaylists)
        {
            return;
        }

        var remaining = GlobalPositionMs();
        var track = 0;
        for (var i = 0; i < _entries.Count; i++)
        {
            if (remaining < _entries[i].DurationMs || i == _entries.Count - 1)
            {
                track = i;
                break;
            }
            remaining -= _entries[i].DurationMs;
        }
        var saved = new SavedPosition(track, remaining);
        if (isFile)
            _settings.FilePositions[id] = saved;
        else
            _settings.PlaylistPositions[id] = saved;
    }

    private void RestorePosition()
    {
        if (_playlistId is not { } id)
            return;
        var store = IsFilePathId(id) ? _settings.FilePositions : _settings.PlaylistPositions;
        if (store.TryGetValue(id, out var saved) && saved.Track < _entries.Count)
            _currentTrack = saved.Track;
    }

    private void ApplyRestoredPosition()
    {
        if (_playlistId is not { } id || _audio is not { IsLoaded: true } audio
            || _loadedPath is null)
            return;
        var store = IsFilePathId(id) ? _settings.FilePositions : _settings.PlaylistPositions;
        if (!store.TryGetValue(id, out var saved) || _currentTrack >= _entries.Count)
            return;
        audio.PositionMs = _entries[_currentTrack].StartMs + saved.PositionMs;
    }

    /// <summary>Forget every remembered position of one kind - the
    /// two maintenance actions the old settings dialog carried, now
    /// palette commands; the settings themselves are declared to the
    /// Settings screen.</summary>
    private void ClearPositions(Dictionary<string, SavedPosition> positions, string kind)
    {
        var count = positions.Count;
        positions.Clear();
        SyncSettings();
        Speak($"Cleared {count} saved {kind} positions");
    }

    /// <summary>Copy the instance's live state (volume, the current
    /// FX chain) into the shared settings document; the settings layer
    /// persists it from there.</summary>
    internal void SyncSettings()
    {
        _settings.Volume = _volume;
        if (_playlistId is { } id && _fxPersists)
        {
            if (_fxChain.Count > 0)
                _settings.PlaylistFxChains[id] = new List<FxDef>(_fxChain);
            else
                _settings.PlaylistFxChains.Remove(id);
        }
    }

    // -- FX --

    /// <summary>The chain saved under the current playlist, if it
    /// keeps one; otherwise empty.</summary>
    private void RestoreFxChain() =>
        _fxChain = _fxPersists && _playlistId is { } id
            && _settings.PlaylistFxChains.TryGetValue(id, out var chain)
            ? new List<FxDef>(chain)
            : new List<FxDef>();

    internal IReadOnlyList<FxDef> FxChain => _fxChain;
    internal MediaPlayerSettings Settings => _settings;

    internal void ApplyFxChain()
    {
        if (_audio is { IsLoaded: true } audio && _loadedPath is not null)
            audio.SetEffects(_fxChain.Select(fx => fx.ToSoundEffect()).ToList());
    }

    internal void SetFxAt(int index, FxDef def)
    {
        if (index >= _fxChain.Count)
            return;
        _fxChain[index] = def;
        ApplyFxChain();
        SyncSettings();
        RefreshFxList();
    }

    internal void AddEffect()
    {
        // The transparent default band: 20 Hz, 0 dB - inaudible
        // whatever Q later does to it.
        var fresh = new FxDef { Kind = FxKind.Band, Frequency = 20, GainDb = 0, Q = 1 };
        _fxChain.Add(fresh);
        ApplyFxChain();
        SyncSettings();
        // Silently: the editor opens on top in the same keypress, and
        // its own announcement is the news.
        RefreshFxList(quiet: true);
        _fxList.JumpTo(_fxChain.Count - 1);
        PushFxEdit(_fxChain.Count - 1);
    }

    internal void MoveSelectedEffect(int delta)
    {
        var index = _fxList.SelectedIndex;
        if (index < 0 || index >= _fxChain.Count)
            return;
        var target = index + delta;
        if (target < 0 || target >= _fxChain.Count)
        {
            Speak(delta < 0 ? "Already first" : "Already last");
            return;
        }
        (_fxChain[index], _fxChain[target]) = (_fxChain[target], _fxChain[index]);
        ApplyFxChain();
        SyncSettings();
        // No "Moved" announcement: the selection following the effect
        // already speaks the line with its new position.
        RefreshFxList();
        _fxList.SelectedIndex = target;
    }

    internal void RemoveSelectedEffect()
    {
        var index = _fxList.SelectedIndex;
        if (index < 0 || index >= _fxChain.Count)
            return;
        _fxChain.RemoveAt(index);
        ApplyFxChain();
        SyncSettings();
        // No "Removed" announcement: the removal was volitional, and
        // the landing says it. The refresh cannot speak that landing
        // itself - item text reads live from the already-shrunk
        // chain, so a top delete compares the new first effect
        // against itself and stays mute - so refresh quietly and
        // speak the selection explicitly.
        RefreshFxList(quiet: true);
        _fxList.SpeakSelection();
    }

    internal void LoadFxPreset(string name)
    {
        if (!_settings.SavedFxPresets.TryGetValue(name, out var chain))
            return;
        _fxChain = new List<FxDef>(chain);
        ApplyFxChain();
        SyncSettings();
        RefreshFxList();
        var count = _fxChain.Count;
        Speak($"Loaded {name}, {count} {(count == 1 ? "effect" : "effects")}");
    }

    internal void SaveFxPreset(string name)
    {
        _settings.SavedFxPresets[name] = new List<FxDef>(_fxChain);
        SyncSettings();
        RefreshCommands();
        Speak($"Saved {name}");
    }

    internal void DeleteFxPreset(string name)
    {
        _settings.SavedFxPresets.Remove(name);
        SyncSettings();
        RefreshCommands();
        Speak($"Deleted {name}");
    }

    internal void SavePlaylistAs(string name)
    {
        _settings.SavedPlaylists[name] = new List<PlaylistEntry>(_entries);
        _playlistId = name;
        _fxPersists = true;
        SyncSettings();
        RefreshCommands();
        Speak($"Saved {name}");
    }

    // -- Files --

    internal void AddFiles()
    {
        _dialogs.PushOpenFile(AddFilesStartFolder(), picked =>
        {
            if (picked is null)
                return;
            _settings.LastFolder = Drives.Parent(picked) ?? "";
            if (ZeroByte(picked))
            {
                Speak($"{Path.GetFileName(picked)} is 0 bytes");
                return;
            }
            var wasEmpty = _entries.Count == 0;
            AddEntryFor(picked);
            // Dialog opens bypass Shell.OpenPath; record the recency
            // it would have.
            Shell.Recency.Touch(picked, isDirectory: false);
            RefreshTracks();
            if (wasEmpty && _entries.Count > 0)
            {
                if (_playlistId is null)
                {
                    _playlistId = picked;
                    _fxPersists = false;
                }
                StartTrack(0);
                AnnouncePlaying();
            }
            else
            {
                Speak("Added to playlist");
            }
        }, allowRemote: true);
    }

    /// <summary>Where Add Files opens: the last folder a file was
    /// added from, else Music, else the C: root.</summary>
    private string AddFilesStartFolder() =>
        FileDialogs.StartFolder(_settings.LastFolder, FileDialogs.Music);

    // -- UI upkeep --

    internal void OnTick()
    {
        if (App.IsForeground && _pendingSpeech.Count > 0)
        {
            foreach (var line in _pendingSpeech)
                App.Announce(line);
            _pendingSpeech.Clear();
        }
        CheckAutoAdvance();
        if (_playing && App.Now - _lastSaveMs >= 30_000)
        {
            SavePosition();
            SyncSettings();
            _lastSaveMs = App.Now;
        }
        _stepList.SetLabel(_entries.Count == 0
            ? "Seek Step"
            : $"{PlayerFormat.Duration(GlobalPositionMs())} of {PlayerFormat.Duration(TotalDurationMs)}");
    }

    private void Speak(string text)
    {
        if (App.IsForeground)
            App.Announce(text);
        else
            _pendingSpeech.Add(text);
    }

    private void RefreshPlayButton() => _playButton.SetLabel(_playing ? "Pause" : "Play");

    internal void RefreshTracks()
    {
        _tracks.Items = _entries
            .Select((_, i) => new TrackItem(this, i))
            .ToList();
        UpdateTaskName();
        RefreshCommands();
    }

    internal void RefreshFxList(bool quiet = false)
    {
        // Only ask the audio stack when a phonon effect is actually in
        // the chain - creating the device just to label a list is rude.
        var phonon = !_fxChain.Any(fx => fx.NeedsPhonon) || Shell.Audio.IsHrtfAvailable;
        var items = _fxChain
            .Select((_, i) => new FxItem(this, i, phonon))
            .ToList();
        if (quiet)
            _fxList.SetQuietly(items);
        else
            _fxList.Items = items;
    }

    internal static readonly (OpeningMode Mode, string Name)[] OpeningModeNames =
    {
        (OpeningMode.Ignore, "Ignore"),
        (OpeningMode.Add, "Add to Playlist"),
        (OpeningMode.AddAndPlay, "Add and Play"),
        (OpeningMode.Replace, "Replace Playlist"),
    };

    /// <summary>"track, Media Player", then the receiving mode when
    /// one is on - so the task list and the shell's "Sent to" say
    /// which player is taking files.</summary>
    private void UpdateTaskName()
    {
        var name = _entries.Count == 0
            ? MediaPlayerProgram.ProgramName
            : $"{CurrentTrackName}, {MediaPlayerProgram.ProgramName}";
        _context.Hosted.Name = _openingMode switch
        {
            OpeningMode.Add => $"{name}, adding",
            OpeningMode.AddAndPlay => $"{name}, adding and playing",
            OpeningMode.Replace => $"{name}, replacing",
            _ => name,
        };
    }

    private sealed partial class TrackItem : Element
    {
        private readonly PlayerInstance _player;
        public int Index { get; }

        public TrackItem(PlayerInstance player, int index)
        {
            _player = player;
            Index = index;
        }

        [Field]
        public string Value
        {
            get
            {
                // The line is read at the tick end, after the backing
                // list may already have shrunk - a slipped index reads
                // as nothing.
                if (Index >= _player._entries.Count)
                    return "";
                var entry = _player._entries[Index];
                return Index == _player._currentTrack && _player._playing
                    ? $"{entry.Title} (playing)"
                    : entry.Title;
            }
        }
    }

    internal sealed partial class FxItem : Element
    {
        private readonly PlayerInstance _player;
        private readonly bool _phonon;
        public int Index { get; }

        public FxItem(PlayerInstance player, int index, bool phonon)
        {
            _player = player;
            Index = index;
            _phonon = phonon;
        }

        [Field]
        public string Value
        {
            get
            {
                // Same slipped-index tolerance as TrackItem: the read
                // happens after the chain mutated.
                if (Index >= _player._fxChain.Count)
                    return "";
                var fx = _player._fxChain[Index];
                return fx.NeedsPhonon && !_phonon
                    ? $"(nonfunctional) {fx.Summary}"
                    : fx.Summary;
            }
        }
    }

    // -- Commands --

    private void BuildCommands() => RefreshCommands();

    // Descriptions only where they add a fact the name does not carry
    // (the seek step, the 10%, the tenth of a semitone); a description
    // restating its command's name is noise on every palette line.
    private void RefreshCommands()
    {
        var commands = _context.AppCommands;
        commands.Clear();
        commands.Add(new Command
        {
            Name = "Play / Pause",
            Category = "Playback",
            Scope = CommandScope.Global,
            Binding = KeyCombo.WithCtrl(Key.Char('p')),
            ExtraBindings = new[] { KeyCombo.Plain(Key.MediaPlayPause) },
            Execute = TogglePlayPause,
        });
        commands.Add(new Command
        {
            Name = "Stop",
            Category = "Playback",
            Binding = KeyCombo.CtrlShift(Key.Char('x')),
            ExtraBindings = new[] { KeyCombo.Plain(Key.MediaStop) },
            Execute = Stop,
        });
        commands.Add(new Command
        {
            Name = "Announce Position",
            Category = "Playback",
            Binding = KeyCombo.Plain(Key.Char('p')),
            Execute = AnnouncePosition,
        });
        commands.Add(new Command
        {
            Name = "Seek Forward",
            Category = "Playback",
            Scope = CommandScope.Global,
            Description = "By the current seek step",
            Binding = KeyCombo.WithCtrl(Key.Right),
            Execute = () => Seek(forward: true),
        });
        commands.Add(new Command
        {
            Name = "Seek Backward",
            Category = "Playback",
            Scope = CommandScope.Global,
            Description = "By the current seek step",
            Binding = KeyCombo.WithCtrl(Key.Left),
            Execute = () => Seek(forward: false),
        });
        commands.Add(new Command
        {
            Name = "Increase Seek Step",
            Category = "Playback",
            Scope = CommandScope.Global,
            Binding = KeyCombo.WithCtrl(Key.Up),
            Execute = () => ChangeSeekStep(1),
        });
        commands.Add(new Command
        {
            Name = "Decrease Seek Step",
            Category = "Playback",
            Scope = CommandScope.Global,
            Binding = KeyCombo.WithCtrl(Key.Down),
            Execute = () => ChangeSeekStep(-1),
        });
        commands.Add(new Command
        {
            Name = "Next Track",
            Category = "Playback",
            Scope = CommandScope.Global,
            Binding = KeyCombo.CtrlShift(Key.Right),
            ExtraBindings = new[] { KeyCombo.Plain(Key.MediaNextTrack) },
            Execute = () => SkipTrack(1),
        });
        commands.Add(new Command
        {
            Name = "Previous Track",
            Category = "Playback",
            Scope = CommandScope.Global,
            Binding = KeyCombo.CtrlShift(Key.Left),
            ExtraBindings = new[] { KeyCombo.Plain(Key.MediaPreviousTrack) },
            Execute = () => SkipTrack(-1),
        });
        commands.Add(new Command
        {
            Name = "Volume Up",
            Category = "Playback",
            Description = "By 10%",
            Binding = KeyCombo.CtrlShift(Key.Up),
            Execute = () => AdjustVolume(10),
        });
        commands.Add(new Command
        {
            Name = "Volume Down",
            Category = "Playback",
            Description = "By 10%",
            Binding = KeyCombo.CtrlShift(Key.Down),
            Execute = () => AdjustVolume(-10),
        });
        commands.Add(new Command
        {
            Name = "Rate Up",
            Category = "Playback",
            Description = "By a tenth of a semitone",
            Binding = KeyCombo.WithCtrl(Key.Char('=')),
            Execute = () => AdjustRate(1),
        });
        commands.Add(new Command
        {
            Name = "Rate Down",
            Category = "Playback",
            Description = "By a tenth of a semitone",
            Binding = KeyCombo.WithCtrl(Key.Char('-')),
            Execute = () => AdjustRate(-1),
        });
        commands.Add(new Command
        {
            Name = "Rate Up a Semitone",
            Category = "Playback",
            Binding = KeyCombo.CtrlShift(Key.Char('=')),
            Execute = () => AdjustRate(10),
        });
        commands.Add(new Command
        {
            Name = "Rate Down a Semitone",
            Category = "Playback",
            Binding = KeyCombo.CtrlShift(Key.Char('-')),
            Execute = () => AdjustRate(-10),
        });
        commands.Add(new Command
        {
            Name = "Reset Rate",
            Category = "Playback",
            Binding = KeyCombo.WithCtrl(Key.Backspace),
            Execute = () => AdjustRate(0),
        });
        commands.Add(new Command
        {
            Name = "Add Files",
            Category = "Playlist",
            Binding = KeyCombo.WithCtrl(Key.Char('o')),
            Execute = AddFiles,
        });
        commands.Add(new Command
        {
            Name = "Save Playlist",
            Category = "Playlist",
            Binding = KeyCombo.WithCtrl(Key.Char('s')),
            Enabled = () => _entries.Count > 0,
            Execute = PushSavePlaylist,
        });
        commands.Add(new Command
        {
            Name = "Clear Saved Playlist Positions",
            Category = "Playlist",
            Execute = () => ClearPositions(_settings.PlaylistPositions, "playlist"),
        });
        commands.Add(new Command
        {
            Name = "Clear Saved File Positions",
            Category = "Playlist",
            Execute = () => ClearPositions(_settings.FilePositions, "file"),
        });
        // Four commands rather than one picker: each is bindable, and
        // a mode is set once and drummed. The task name carries the
        // current mode.
        foreach (var (mode, name) in OpeningModeNames)
        {
            var captured = mode;
            commands.Add(new Command
            {
                Name = $"Opened Files: {name}",
                Category = "Opened Files",
                Execute = () => SetOpeningMode(captured),
            });
        }

        foreach (var name in SortedNames(_settings.SavedPlaylists.Keys))
        {
            var captured = name;
            commands.Add(new Command
            {
                Name = $"Playlist: {captured}",
                Category = "Playlists",
                Execute = () => LoadSavedPlaylist(captured),
            });
        }
        foreach (var name in SortedNames(_settings.SavedFxPresets.Keys))
        {
            var captured = name;
            commands.Add(new Command
            {
                Name = $"FX Preset: {captured}",
                Category = "FX Presets",
                Execute = () => LoadFxPreset(captured),
            });
        }

        RefreshFxCommands();
    }

    /// <summary>The chain's commands, on the list itself - visible in
    /// the palette exactly while it is focused, so no gate messages.</summary>
    private void RefreshFxCommands()
    {
        var commands = _fxList.Commands;
        commands.Clear();
        commands.Add(new Command
        {
            Name = "Add Effect",
            Category = "FX",
            Binding = KeyCombo.Plain(Key.Space),
            Execute = AddEffect,
        });
        commands.Add(new Command
        {
            Name = "Edit Effect",
            Category = "FX",
            Binding = KeyCombo.Plain(Key.Enter),
            Enabled = () => _fxChain.Count > 0,
            Execute = () =>
            {
                var index = _fxList.SelectedIndex;
                if (index >= 0 && index < _fxChain.Count)
                    PushFxEdit(index);
            },
        });
        commands.Add(new Command
        {
            Name = "Remove Effect",
            Category = "FX",
            Binding = KeyCombo.Plain(Key.Delete),
            Enabled = () => _fxChain.Count > 0,
            Execute = RemoveSelectedEffect,
        });
        commands.Add(new Command
        {
            Name = "Move Effect Up",
            Category = "FX",
            Binding = KeyCombo.WithShift(Key.Up),
            Enabled = () => _fxChain.Count > 1,
            Execute = () => MoveSelectedEffect(-1),
        });
        commands.Add(new Command
        {
            Name = "Move Effect Down",
            Category = "FX",
            Binding = KeyCombo.WithShift(Key.Down),
            Enabled = () => _fxChain.Count > 1,
            Execute = () => MoveSelectedEffect(1),
        });
        commands.Add(new Command
        {
            Name = "Save FX Preset",
            Category = "FX",
            Enabled = () => _fxChain.Count > 0,
            Execute = PushSaveFxPreset,
        });
        foreach (var name in SortedNames(_settings.SavedFxPresets.Keys))
        {
            var captured = name;
            commands.Add(new Command
            {
                Name = $"Delete FX Preset: {captured}",
                Category = "FX Presets",
                Execute = () => DeleteFxPreset(captured),
            });
        }
    }

    private static IEnumerable<string> SortedNames(IEnumerable<string> names) =>
        names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase);
}
