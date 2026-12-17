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

    /// <summary>Load a live stream the program feeds as it goes - audio
    /// arriving over the network - in place of a file. Samples written
    /// to the returned feed play as the channel plays; a feed that
    /// falls behind is heard as silence until more arrives, and one
    /// that is completed plays out what it holds and ends the channel.
    /// The feed holds <paramref name="bufferSeconds"/> of audio. A live
    /// stream has no length and cannot be seeked. Loading anything else
    /// into the channel, or disposing it, closes the feed.</summary>
    IAudioFeed LoadFeed(uint channels, uint sampleRate, int bufferSeconds = 10);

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
/// The writing end of a live stream (<see cref="IAudioChannel.LoadFeed"/>).
/// Samples cross as data into a ring the shell owns, so the program
/// pushes at its own pace and nothing of it runs on the audio thread.
/// One thread writes, and it need not be the app thread.
/// </summary>
public interface IAudioFeed
{
    /// <summary>Whether the channel has let the stream go - disposed, or
    /// loaded with something else. A writer stops when it sees this.</summary>
    bool IsClosed { get; }

    /// <summary>Append interleaved samples, returning how many were
    /// taken: short, or zero, while the buffer is full, and zero once
    /// closed.</summary>
    int Write(ReadOnlySpan<float> samples);

    /// <summary>No more is coming: what is buffered plays out and the
    /// channel reaches its end.</summary>
    void Complete();
}

/// <summary>
/// A place sound comes from, in an <see cref="IAudioScene"/>: every
/// sound opened or fired here is heard from the source's position,
/// against the scene's listener - through HRTF where it is available,
/// by pan and volume where it is not - and fades to nothing at
/// <see cref="MaxDistance"/>. One spatialization per source however
/// many sounds it makes, so a thing that makes sound is one source,
/// not one per sound. Disposing it stops and releases what it holds.
/// </summary>
public interface IAudioSource : IDisposable
{
    /// <summary>Where the source is, in the scene's own coordinates.
    /// Nothing happens when it has not moved, so it may be set every
    /// frame.</summary>
    void SetPosition(float x, float y, float z);

    /// <summary>How far away the source is still heard, in the scene's
    /// units; 100 until set.</summary>
    float MaxDistance { get; set; }

    /// <summary>A live sound at the source - an engine's loop.</summary>
    IAudioChannel OpenChannel();

    /// <summary>Play a file once at the source and forget it, as
    /// <see cref="IAudioService.PlayOneShot"/>.</summary>
    void PlayOneShot(string path, float pitch = 1f, float volume = 1f);
}

/// <summary>
/// One instance's soundscape: a listener, sources placed around it, and
/// sounds with no place at all (music, an ambience, what the player's
/// own hands do). The listener is the scene's own - the service places
/// each source relative to it - so two scenes, or two instances of one
/// program, never move each other's ears. Everything in a scene runs
/// through one bus, so <see cref="Volume"/> turns the whole of it down
/// at once: a game that pauses in the background sets it to 0.
/// Disposing the scene releases everything opened through it.
/// </summary>
public interface IAudioScene : IDisposable
{
    /// <summary>0 to 1, over everything in the scene.</summary>
    float Volume { get; set; }

    /// <summary>Where the listener is and which way it faces: degrees
    /// on the unit circle in the x-y plane, 0 facing +X and 90 facing
    /// +Y, with +Z up. A side-view game whose plane is x-z faces the
    /// listener at 90 and puts its sources a little way along +Y.</summary>
    void SetListener(float x, float y, float z, float angleDegrees);

    /// <summary>A new source, at the origin until placed.</summary>
    IAudioSource OpenSource();

    /// <summary>A live sound with no position, in the listener's head.</summary>
    IAudioChannel OpenChannel();

    /// <summary>Play a file once with no position and forget it.</summary>
    void PlayOneShot(string path, float pitch = 1f, float volume = 1f);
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

    /// <summary>A one-shot placed between the speakers:
    /// <paramref name="pan"/> is -1 for hard left to 1 for hard right.
    /// For a sound with a side and no place - a MUD's soundpack - where
    /// a scene would be a listener and a source for one number.</summary>
    void PlayOneShot(string owner, string path, float pitch, float volume, float pan);

    /// <summary>Open a scene on the named program's bus: positioned
    /// sound. Programs go through
    /// <see cref="ProgramContext.OpenAudioScene"/>.</summary>
    IAudioScene OpenScene(string owner);

    /// <summary>Drop everything the named program holds - its scenes,
    /// its channels, and its bus. The shell calls this when a program's last instance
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
        public readonly List<Scene> Scenes = new();
    }

    private Owner OwnerOf(string owner)
    {
        if (!_owners.TryGetValue(owner, out var entry))
            _owners[owner] = entry = new Owner();
        return entry;
    }

    private SoundGroup BusOf(Owner owner) => owner.Bus ??= _host.Audio.CreateGroup();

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
        var entry = OwnerOf(owner);
        var channel = new SoundChannel(this, () => BusOf(entry), entry.Channels);
        entry.Channels.Add(channel);
        return channel;
    }

    public void PlayOneShot(string owner, string path, float pitch = 1f, float volume = 1f) =>
        PlayOneShot(owner, path, pitch, volume, 0f);

    public void PlayOneShot(string owner, string path, float pitch, float volume, float pan)
    {
        var entry = OwnerOf(owner);
        var manager = _host.Audio;
        // A one-shot voice: the manager disposes it when it finishes,
        // and the bus going with the owner takes any still sounding.
        // Decoded rather than streamed - the engine's decode cache
        // makes a repeat of the same file free, and a stream's first
        // read is exactly the latency a one-shot cannot afford.
        var sound = manager.CreateSound(BusOf(entry), oneshot: true);
        sound.Load(path);
        sound.Pitch = pitch;
        sound.BaseVolume = volume;
        if (pan != 0f)
            sound.Pan = Math.Clamp(pan, -1f, 1f);
        sound.Play();
    }

    public IAudioScene OpenScene(string owner)
    {
        var entry = OwnerOf(owner);
        var scene = new Scene(this, entry);
        entry.Scenes.Add(scene);
        return scene;
    }

    public void ReleaseOwner(string owner)
    {
        if (!_owners.Remove(owner, out var entry))
            return;
        // Sounds first: a bus does not dispose what is routed through
        // it, and a live sound on a freed bus is a crash. Scenes before
        // the program's bus for the same reason: theirs hang off it.
        foreach (var scene in entry.Scenes.ToList())
            scene.Dispose();
        foreach (var channel in entry.Channels.ToList())
            channel.Dispose();
        entry.Bus?.Dispose();
    }

    /// <summary>Where a point is for a listener kept at the origin
    /// facing +Y, given where the point and its own listener are. The
    /// device has one listener and every scene has its own, so the
    /// device's never moves and each source is placed relative to its
    /// scene's instead: the offset, turned by the difference between
    /// the two facings. Distance is unchanged, so attenuation is too.</summary>
    internal static (float X, float Y, float Z) ListenerRelative(
        float x, float y, float z, float listenerX, float listenerY, float listenerZ, float listenerAngle)
    {
        var (dx, dy) = (x - listenerX, y - listenerY);
        if (listenerAngle == DeviceListenerAngle)
            return (dx, dy, z - listenerZ);
        var turn = (DeviceListenerAngle - listenerAngle) * (MathF.PI / 180f);
        var (sin, cos) = MathF.SinCos(turn);
        return (dx * cos - dy * sin, dx * sin + dy * cos, z - listenerZ);
    }

    private const float DeviceListenerAngle = 90f;

    /// <summary>A one-shot on a bus that can go away before the sound
    /// has finished - a scene's, a source's - so whoever owns the bus
    /// keeps the voices still sounding in <paramref name="live"/> and
    /// disposes them ahead of it.</summary>
    private void Fire(SoundGroup bus, List<Sound> live, string path, float pitch, float volume)
    {
        live.RemoveAll(done => done.IsDisposed);
        var sound = _host.Audio.CreateSound(bus, oneshot: true);
        try
        {
            sound.Load(path);
        }
        catch
        {
            sound.Dispose();
            throw;
        }
        sound.Pitch = pitch;
        sound.BaseVolume = volume;
        sound.Play();
        live.Add(sound);
    }

    private sealed class Scene : IAudioScene
    {
        private readonly AudioService _service;
        private readonly Owner _owner;
        private readonly List<Source> _sources = new();
        private readonly List<SoundChannel> _channels = new();
        private readonly List<Sound> _oneShots = new();
        private SoundGroup? _bus;
        private float _volume = 1f;
        private bool _disposed;

        public float ListenerX, ListenerY, ListenerZ;
        public float ListenerAngle = DeviceListenerAngle;

        public Scene(AudioService service, Owner owner)
        {
            _service = service;
            _owner = owner;
        }

        public AudioService Service => _service;

        /// <summary>The scene's bus, under the program's, made on the
        /// first thing that makes noise.</summary>
        public SoundGroup Bus
        {
            get
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_bus is null)
                {
                    _bus = _service._host.Audio.CreateGroup(_service.BusOf(_owner));
                    _bus.Volume = _volume;
                }
                return _bus;
            }
        }

        public float Volume
        {
            get => _volume;
            set
            {
                _volume = value;
                if (_bus is not null)
                    _bus.Volume = value;
            }
        }

        public void SetListener(float x, float y, float z, float angleDegrees)
        {
            if (ListenerX == x && ListenerY == y && ListenerZ == z && ListenerAngle == angleDegrees)
                return;
            (ListenerX, ListenerY, ListenerZ, ListenerAngle) = (x, y, z, angleDegrees);
            foreach (var source in _sources)
                source.Place();
        }

        public IAudioSource OpenSource()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var source = new Source(this);
            _sources.Add(source);
            return source;
        }

        public void Closed(Source source) => _sources.Remove(source);

        public IAudioChannel OpenChannel()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var channel = new SoundChannel(_service, () => Bus, _channels);
            _channels.Add(channel);
            return channel;
        }

        public void PlayOneShot(string path, float pitch = 1f, float volume = 1f) =>
            _service.Fire(Bus, _oneShots, path, pitch, volume);

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _owner.Scenes.Remove(this);
            foreach (var source in _sources.ToList())
                source.Dispose();
            foreach (var channel in _channels.ToList())
                channel.Dispose();
            foreach (var sound in _oneShots)
                sound.Dispose();
            _oneShots.Clear();
            _bus?.Dispose();
            _bus = null;
        }
    }

    private sealed class Source : IAudioSource
    {
        private readonly Scene _scene;
        private readonly List<SoundChannel> _channels = new();
        private readonly List<Sound> _oneShots = new();
        private SoundEntity? _entity;
        private float _x, _y, _z;
        private float _maxDistance = 100f;
        private bool _disposed;

        public Source(Scene scene) => _scene = scene;

        /// <summary>The engine's half of the source, made on the first
        /// sound: a source that never sounds costs no convolver.</summary>
        private SoundEntity Entity
        {
            get
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_entity is null)
                {
                    var manager = _scene.Service._host.Audio;
                    // Every scene's sources are placed against this one
                    // fixed listener (ListenerRelative).
                    manager.SetListener(0, 0, 0, DeviceListenerAngle);
                    _entity = manager.CreateEntity(_scene.Bus);
                    _entity.Hrtf = manager.IsHrtfAvailable;
                    _entity.MaxDistance = _maxDistance;
                    Place();
                }
                return _entity;
            }
        }

        public void Place()
        {
            if (_entity is null)
                return;
            var (x, y, z) = ListenerRelative(
                _x, _y, _z, _scene.ListenerX, _scene.ListenerY, _scene.ListenerZ, _scene.ListenerAngle);
            _entity.SetPosition(x, y, z);
        }

        public void SetPosition(float x, float y, float z)
        {
            if (_x == x && _y == y && _z == z)
                return;
            (_x, _y, _z) = (x, y, z);
            Place();
        }

        public float MaxDistance
        {
            get => _maxDistance;
            set
            {
                _maxDistance = value;
                if (_entity is not null)
                    _entity.MaxDistance = value;
            }
        }

        public IAudioChannel OpenChannel()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var channel = new SoundChannel(_scene.Service, () => Entity.Group, _channels);
            _channels.Add(channel);
            return channel;
        }

        public void PlayOneShot(string path, float pitch = 1f, float volume = 1f) =>
            _scene.Service.Fire(Entity.Group, _oneShots, path, pitch, volume);

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _scene.Closed(this);
            foreach (var channel in _channels.ToList())
                channel.Dispose();
            foreach (var sound in _oneShots)
                sound.Dispose();
            _oneShots.Clear();
            _entity?.Dispose();
            _entity = null;
        }
    }

    /// <summary>The formats the engine decodes itself; everything else
    /// goes through Media Foundation. A property of the audio stack,
    /// not of whoever is playing the file.</summary>
    private static readonly string[] NativeFormats =
        { "mp3", "wav", "flac", "ogg", "opus" };

    private sealed class SoundChannel : IAudioChannel
    {
        private readonly AudioService _service;
        private readonly Func<SoundGroup> _bus;
        private readonly List<SoundChannel> _home;
        private Sound? _sound;
        private Feed? _feed;

        private float _volume = 1f;
        private float _pitch = 1f;
        private bool _looping;
        private IReadOnlyList<SoundEffect> _effects = Array.Empty<SoundEffect>();

        /// <param name="bus">Where the sound is routed: the program's
        /// bus, a scene's, or a source's. Asked on first use.</param>
        /// <param name="home">The list that holds the channel for
        /// whoever reclaims it, which it leaves when disposed.</param>
        public SoundChannel(AudioService service, Func<SoundGroup> bus, List<SoundChannel> home)
        {
            _service = service;
            _bus = bus;
            _home = home;
        }

        /// <summary>The device, the bus, and the sound all come into
        /// being here, on the first thing that actually needs to make
        /// noise - a program that opens a channel and never loads
        /// anything costs nothing.</summary>
        private Sound Sound
        {
            get
            {
                return _sound ??= _service._host.Audio.CreateSound(_bus());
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
            CloseFeed();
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
            CloseFeed();
            Sound.LoadPull(new SampleSource((float[])samples.Clone(), channels, sampleRate));
            Replay();
        }

        public IAudioFeed LoadFeed(uint channels, uint sampleRate, int bufferSeconds = 10)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bufferSeconds);
            CloseFeed();
            var source = new PushAudioSource(channels, sampleRate, checked(sampleRate * (uint)bufferSeconds));
            Sound.LoadPull(source);
            Replay();
            return _feed = new Feed(source);
        }

        private void CloseFeed()
        {
            _feed?.Close();
            _feed = null;
        }

        /// <summary>The ring is managed memory, so a write that races the
        /// close lands in a buffer nobody drains any more.</summary>
        private sealed class Feed(PushAudioSource source) : IAudioFeed
        {
            private volatile bool _closed;

            public bool IsClosed => _closed;

            public int Write(ReadOnlySpan<float> samples) => _closed ? 0 : source.Write(samples);

            public void Complete() => source.Complete();

            public void Close() => _closed = true;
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
            CloseFeed();
            _home.Remove(this);
            _sound?.Dispose();
            _sound = null;
        }
    }
}
