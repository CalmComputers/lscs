using Srui;
using Srui.Audio;

namespace Lightspeed.Core;

/// <summary>
/// One live sound: load a file, transport it, seek it, and hang an
/// ordered effect chain on it. Opened from <see cref="IAudioService"/>
/// and owned by it — the native objects behind the handle belong to
/// the shell, so the device callback never runs against a program.
/// Disposing the channel releases them.
/// </summary>
public interface IAudioChannel : IDisposable
{
    /// <summary>Whether a source is loaded and addressable.</summary>
    bool IsLoaded { get; }

    /// <summary>Whether the source has played out. A consumed channel
    /// is reloaded rather than seeked.</summary>
    bool AtEnd { get; }

    /// <summary>The playback cursor, milliseconds from the start of the
    /// loaded file. Reads 0 and ignores writes while unloaded.</summary>
    ulong PositionMs { get; set; }

    /// <summary>0 to 1, remembered across loads — so it may be set
    /// before anything is loaded, and a load does not reset it.</summary>
    float Volume { get; set; }

    /// <summary>Load a file: streamed for the formats the engine
    /// decodes itself, through Media Foundation for the rest. Throws
    /// <see cref="AudioException"/> when the file will not open.</summary>
    void Load(string path);

    void Play();
    void Pause();
    void Stop();

    /// <summary>Replace the effect chain — ordered, kinds repeatable,
    /// empty for none — remembered across loads like the volume. The
    /// chain is data (<see cref="SoundEffect"/> is a record hierarchy
    /// with no delegates), which is what keeps program code off the
    /// audio thread.</summary>
    void SetEffects(IReadOnlyList<SoundEffect> effects);
}

/// <summary>
/// The shell's audio: the shared device, one bus per program, and the
/// live channels. Programs never construct anything from Srui.Audio —
/// they ask here, and what they get back is shell-owned, which is what
/// makes an instance's teardown exact and leaves nothing of a torn-down
/// program on the audio thread. Nothing in this interface takes a
/// delegate, deliberately: a program that could hand the service
/// something to run would be back on the device callback.
/// </summary>
public interface IAudioService
{
    /// <summary>The requested device period in frames, persisted in the
    /// shell's audio document. Reading it does not open the device;
    /// setting it reconfigures a device that is already open, every
    /// sound surviving with its state.</summary>
    uint PeriodFrames { get; set; }

    /// <summary>What the device actually granted, which may be aligned
    /// or clamped from the request. Opens the device to answer.</summary>
    uint GrantedPeriodFrames { get; }

    /// <summary>The device sample rate in Hz. Opens the device to
    /// answer.</summary>
    uint SampleRate { get; }

    /// <summary>Whether Steam Audio HRTF is available, so the effects
    /// that need it do something. Opens the device to answer.</summary>
    bool IsHrtfAvailable { get; }

    /// <summary>Open a channel on the named program's bus. Programs go
    /// through <see cref="ProgramContext.OpenAudioChannel"/> rather than
    /// naming themselves here.</summary>
    IAudioChannel OpenChannel(string owner);

    /// <summary>Drop everything the named program holds — its channels
    /// and its bus. The shell calls this when a program's last instance
    /// closes, so a channel an instance forgot to dispose is still
    /// reclaimed.</summary>
    void ReleaseOwner(string owner);
}

/// <summary>The production <see cref="IAudioService"/>, over the host's
/// one shared <see cref="SoundManager"/>. Everything is created lazily:
/// a session that never plays anything never opens a device.</summary>
public sealed class AudioService : IAudioService
{
    private readonly MultiAppHost _host;
    private readonly AudioSettings _document;
    private readonly Dictionary<string, Owner> _owners = new(StringComparer.Ordinal);

    /// <summary>A program's audio: its bus and the channels routed
    /// through it. The bus outlives any one instance, so a restarted
    /// program re-acquires it rather than rebuilding it.</summary>
    private sealed class Owner
    {
        public SoundGroup? Bus;
        public readonly List<SoundChannel> Channels = new();
    }

    public AudioService(MultiAppHost host, SettingsService settings)
    {
        _host = host;
        _document = settings.Get(AudioSettings.Key, AudioJsonContext.Default.AudioSettings);
        // Requested, not applied: the host records the size and the
        // device is born at it whenever something first opens one, so
        // nothing reconfigures mid-startup.
        _host.AudioPeriodFrames = _document.PeriodFrames;
    }

    public uint PeriodFrames
    {
        get => _document.PeriodFrames;
        set
        {
            _document.PeriodFrames = value;
            _host.AudioPeriodFrames = value;
        }
    }

    public uint GrantedPeriodFrames => _host.Audio.DevicePeriodFrames;

    public uint SampleRate => _host.Audio.SampleRate;

    public bool IsHrtfAvailable => _host.Audio.IsHrtfAvailable;

    public IAudioChannel OpenChannel(string owner)
    {
        if (!_owners.TryGetValue(owner, out var entry))
            _owners[owner] = entry = new Owner();
        var channel = new SoundChannel(this, entry);
        entry.Channels.Add(channel);
        return channel;
    }

    public void ReleaseOwner(string owner)
    {
        if (!_owners.Remove(owner, out var entry))
            return;
        // Sounds first: a bus does not dispose what is routed through
        // it, and a live sound on a freed bus is a crash.
        foreach (var channel in entry.Channels.ToList())
            channel.Dispose();
        entry.Bus?.Dispose();
    }

    /// <summary>The formats the engine decodes itself; everything else
    /// goes through Media Foundation. A property of the audio stack,
    /// not of whoever is playing the file.</summary>
    private static readonly string[] NativeFormats =
        { "mp3", "wav", "flac", "ogg", "opus" };

    private sealed class SoundChannel : IAudioChannel
    {
        private readonly AudioService _service;
        private readonly Owner _owner;
        private Sound? _sound;

        private float _volume = 1f;
        private IReadOnlyList<SoundEffect> _effects = Array.Empty<SoundEffect>();

        public SoundChannel(AudioService service, Owner owner)
        {
            _service = service;
            _owner = owner;
        }

        /// <summary>The device, the bus, and the sound all come into
        /// being here, on the first thing that actually needs to make
        /// noise — a program that opens a channel and never loads
        /// anything costs nothing.</summary>
        private Sound Sound
        {
            get
            {
                if (_sound is null)
                {
                    var manager = _service._host.Audio;
                    _owner.Bus ??= manager.CreateGroup();
                    _sound = manager.CreateSound(_owner.Bus);
                }
                return _sound;
            }
        }

        public bool IsLoaded => _sound is { IsLoaded: true };

        public bool AtEnd => _sound is { IsLoaded: true, AtEnd: true };

        public ulong PositionMs
        {
            get => _sound is { IsLoaded: true } sound ? sound.PlaybackPosition : 0;
            set
            {
                if (_sound is { IsLoaded: true } sound)
                    sound.PlaybackPosition = value;
            }
        }

        public float Volume
        {
            get => _volume;
            set
            {
                _volume = value;
                if (_sound is { IsLoaded: true } sound)
                    sound.BaseVolume = value;
            }
        }

        public void Load(string path)
        {
            var extension = Executables.ExtensionOf(path);
            if (NativeFormats.Contains(extension, StringComparer.OrdinalIgnoreCase))
                Sound.LoadStreamed(path);
            else
                Sound.LoadPull(MediaFoundationAudioSource.Open(path));
            // Volume and effects belong to the channel, not to the
            // file: replay them onto the new source so a load never
            // silently drops what the caller already asked for.
            Sound.BaseVolume = _volume;
            ApplyEffects();
        }

        public void Play()
        {
            if (IsLoaded)
                Sound.Play();
        }

        public void Pause()
        {
            if (IsLoaded)
                Sound.Pause();
        }

        public void Stop()
        {
            if (IsLoaded)
                Sound.Stop();
        }

        public void SetEffects(IReadOnlyList<SoundEffect> effects)
        {
            _effects = effects.ToList();
            if (IsLoaded)
                ApplyEffects();
        }

        private void ApplyEffects() =>
            Sound.SetFxChain(_effects.Count == 0 ? null : _effects);

        public void Dispose()
        {
            _owner.Channels.Remove(this);
            _sound?.Dispose();
            _sound = null;
        }
    }
}
