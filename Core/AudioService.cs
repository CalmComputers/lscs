using Srui;
using Srui.Audio;

namespace Lightspeed.Core;

/// <summary>
/// One live sound: load a file, transport it, seek it, and hang an
/// ordered effect chain on it. Opened from <see cref="IAudioService"/>
/// and owned by it - the native objects behind the handle belong to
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

    /// <summary>0 to 1, remembered across loads - so it may be set
    /// before anything is loaded, and a load does not reset it.</summary>
    float Volume { get; set; }

    /// <summary>Playback rate, 1 for natural; remembered across loads
    /// like the volume. Pitch and tempo together - a cheap resample,
    /// which is what game earcons and music wind-downs want.</summary>
    float Pitch { get; set; }

    /// <summary>Whether the source repeats at its end; remembered
    /// across loads like the volume.</summary>
    bool Looping { get; set; }

    /// <summary>Whether the source is sounding right now: started,
    /// and neither paused, stopped, nor played out.</summary>
    bool IsPlaying { get; }

    /// <summary>The loaded file's length in milliseconds; 0 while
    /// unloaded.</summary>
    ulong LengthMs { get; }

    /// <summary>Load a file: streamed for the formats the engine
    /// decodes itself, through Media Foundation for the rest. With
    /// <paramref name="preload"/>, a native-format file is decoded
    /// whole into memory instead - for short sounds that must start
    /// the instant they are asked for (earcons), where a stream's
    /// first read is latency. Throws <see cref="AudioException"/>
    /// when the file will not open.</summary>
    void Load(string path, bool preload = false);

    /// <summary>Load samples the program made itself - a tone it
    /// synthesised, a graph played as sound - interleaved frame by
    /// frame, at their own rate, which the engine converts. The
    /// samples cross as data, and the channel keeps its own copy, so
    /// the caller may reuse the array.</summary>
    void LoadSamples(float[] samples, uint channels, uint sampleRate);

    void Play();
    void Pause();
    void Stop();

    /// <summary>Replace the effect chain - ordered, kinds repeatable,
    /// empty for none - remembered across loads like the volume. The
    /// chain is data (<see cref="SoundEffect"/> is a record hierarchy
    /// with no delegates), which is what keeps program code off the
    /// audio thread.</summary>
    void SetEffects(IReadOnlyList<SoundEffect> effects);
}

/// <summary>
/// The shell's audio: the shared device, one bus per program, and the
/// live channels. Programs never construct anything from Srui.Audio -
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

    /// <summary>The length of an audio file in milliseconds, without
    /// opening a channel on it - a playlist's timeline is built from
    /// these. Zero when no decoder can read it. Does not open the
    /// device.</summary>
    ulong ProbeDurationMs(string path);

    /// <summary>Open a channel on the named program's bus. Programs go
    /// through <see cref="ProgramContext.OpenAudioChannel"/> rather than
    /// naming themselves here.</summary>
    IAudioChannel OpenChannel(string owner);

    /// <summary>Play a file once on the named program's bus, on a voice
    /// the service reaps when it finishes - fire and forget, and many
    /// may overlap, which is what a cascade of the same earcon at
    /// rising pitches is. Nothing comes back to hold. Programs go
    /// through <see cref="ProgramContext.PlayOneShot"/>. Throws
    /// <see cref="AudioException"/> when the file will not open.</summary>
    void PlayOneShot(string owner, string path, float pitch = 1f, float volume = 1f);

    /// <summary>Drop everything the named program holds - its channels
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

    public ulong ProbeDurationMs(string path)
    {
        var native = Sound.ProbeDurationMs(path);
        return native > 0 ? native : MediaFoundationAudioSource.ProbeDurationMs(path);
    }

    public IAudioChannel OpenChannel(string owner)
    {
        if (!_owners.TryGetValue(owner, out var entry))
            _owners[owner] = entry = new Owner();
        var channel = new SoundChannel(this, entry);
        entry.Channels.Add(channel);
        return channel;
    }

    public void PlayOneShot(string owner, string path, float pitch = 1f, float volume = 1f)
    {
        if (!_owners.TryGetValue(owner, out var entry))
            _owners[owner] = entry = new Owner();
        var manager = _host.Audio;
        entry.Bus ??= manager.CreateGroup();
        // A one-shot voice: the manager disposes it when it finishes,
        // and the bus going with the owner takes any still sounding.
        // Decoded rather than streamed - the engine's decode cache
        // makes a repeat of the same file free, and a stream's first
        // read is exactly the latency a one-shot cannot afford.
        var sound = manager.CreateSound(entry.Bus, oneshot: true);
        sound.Load(path);
        sound.Pitch = pitch;
        sound.BaseVolume = volume;
        sound.Play();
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
        private float _pitch = 1f;
        private bool _looping;
        private IReadOnlyList<SoundEffect> _effects = Array.Empty<SoundEffect>();

        public SoundChannel(AudioService service, Owner owner)
        {
            _service = service;
            _owner = owner;
        }

        /// <summary>The device, the bus, and the sound all come into
        /// being here, on the first thing that actually needs to make
        /// noise - a program that opens a channel and never loads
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

        public float Pitch
        {
            get => _pitch;
            set
            {
                _pitch = value;
                if (_sound is { IsLoaded: true } sound)
                    sound.Pitch = value;
            }
        }

        public bool Looping
        {
            get => _looping;
            set
            {
                _looping = value;
                if (_sound is { IsLoaded: true } sound)
                    sound.Looping = value;
            }
        }

        public bool IsPlaying => _sound is { IsLoaded: true, IsPlaying: true };

        public ulong LengthMs => _sound is { IsLoaded: true } sound ? sound.Length : 0;

        public void Load(string path, bool preload = false)
        {
            var extension = Executables.ExtensionOf(path);
            if (!NativeFormats.Contains(extension, StringComparer.OrdinalIgnoreCase))
                Sound.LoadPull(MediaFoundationAudioSource.Open(path));
            else if (preload)
                Sound.Load(path);
            else
                Sound.LoadStreamed(path);
            Replay();
        }

        public void LoadSamples(float[] samples, uint channels, uint sampleRate)
        {
            Sound.LoadPull(new SampleSource((float[])samples.Clone(), channels, sampleRate));
            Replay();
        }

        /// <summary>Volume, pitch, looping, and effects belong to the
        /// channel, not to the file: replayed onto the new source so a
        /// load never silently drops what the caller already asked
        /// for.</summary>
        private void Replay()
        {
            Sound.BaseVolume = _volume;
            Sound.Pitch = _pitch;
            Sound.Looping = _looping;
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

        /// <summary>Samples held in memory, read out as the engine pulls
        /// them. The array is the channel's own copy, so nothing the
        /// program holds is touched on the audio thread.</summary>
        private sealed class SampleSource : PullAudioSource
        {
            private readonly float[] _samples;
            private readonly uint _channels;
            private ulong _frame;

            public SampleSource(float[] samples, uint channels, uint sampleRate)
                : base(channels, sampleRate, (ulong)(samples.Length / (int)channels))
            {
                _samples = samples;
                _channels = channels;
            }

            public override ulong Read(Span<float> buffer, ulong frameCount)
            {
                var frames = Math.Min(frameCount, LengthFrames - Math.Min(_frame, LengthFrames));
                var count = (int)(frames * _channels);
                _samples.AsSpan((int)(_frame * _channels), count).CopyTo(buffer);
                _frame += frames;
                return frames;
            }

            public override bool Seek(ulong frameIndex)
            {
                if (frameIndex > LengthFrames)
                    return false;
                _frame = frameIndex;
                return true;
            }
        }

        public void Dispose()
        {
            _owner.Channels.Remove(this);
            _sound?.Dispose();
            _sound = null;
        }
    }
}
