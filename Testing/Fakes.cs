using Lightspeed.Core;
using Srui;
using Srui.Audio;

namespace Lightspeed.Testing;

/// <summary>An IFileOpener that records every call.</summary>
public sealed class FakeOpener : IFileOpener
{
    public List<string> Calls { get; } = new();

    /// <summary>Set false to simulate a launch the OS refused.</summary>
    public bool Succeeds { get; set; } = true;

    public bool OpenWithExe(string path, string exe)
    {
        Calls.Add($"exe:{exe}:{path}");
        return Succeeds;
    }

    public bool OpenWithSystemDefault(string path)
    {
        Calls.Add($"default:{path}");
        return Succeeds;
    }

    public bool OpenWithHandler(string path, string handlerId)
    {
        Calls.Add($"handler:{handlerId}:{path}");
        return Succeeds;
    }

    public void OpenWithSystemDialog(string path) => Calls.Add($"dialog:{path}");

    public IReadOnlyList<ShellHandler> EnumerateHandlers(string extension) =>
        Array.Empty<ShellHandler>();

    /// <summary>What the Start menu lists. A shell reads it when a test
    /// calls <c>Shell.StartMenu.Refresh()</c>, not before.</summary>
    public List<StartMenuEntry> StartMenu { get; } = new();

    public IReadOnlyList<StartMenuEntry> EnumerateStartMenu() => StartMenu.ToList();

    public bool LaunchStartMenuApp(string appId)
    {
        Calls.Add($"app:{appId}");
        return Succeeds;
    }
}

/// <summary>An <see cref="IAudioService"/> with no device behind it:
/// channels record what was asked of them, and tests drive the state a
/// real one would report (at-end, position).</summary>
public sealed class FakeAudioService : IAudioService
{
    public List<FakeAudioChannel> Channels { get; } = new();

    /// <summary>The most recently opened channel - what a test that
    /// runs one program means by "the audio".</summary>
    public FakeAudioChannel? Channel => Channels.Count > 0 ? Channels[^1] : null;

    /// <summary>Seeded onto the next channel opened, for the tests that
    /// need a load to fail before the channel exists.</summary>
    public bool FailNextLoad { get; set; }

    public List<string> Released { get; } = new();

    /// <summary>Every one-shot fired, in order.</summary>
    public List<FakeOneShot> OneShots { get; } = new();

    public uint PeriodFrames { get; set; } = AudioSettings.DefaultPeriodFrames;

    public uint GrantedPeriodFrames => PeriodFrames;

    public uint SampleRate => 48_000;

    public bool IsHrtfAvailable => false;

    /// <summary>What <see cref="ProbeDurationMs"/> answers, by path;
    /// zero for a path not listed, as the real service says of a file
    /// no decoder reads.</summary>
    public Dictionary<string, ulong> Durations { get; } =
        new(StringComparer.OrdinalIgnoreCase);

    public ulong ProbeDurationMs(string path) =>
        Durations.TryGetValue(path, out var ms) ? ms : 0;

    public IAudioChannel OpenChannel(string owner)
    {
        var channel = new FakeAudioChannel(owner) { FailNextLoad = FailNextLoad };
        FailNextLoad = false;
        Channels.Add(channel);
        return channel;
    }

    public void PlayOneShot(string owner, string path, float pitch = 1f, float volume = 1f) =>
        OneShots.Add(new FakeOneShot(owner, path, pitch, volume));

    public void PlayOneShot(string owner, string path, float pitch, float volume, float pan) =>
        OneShots.Add(new FakeOneShot(owner, path, pitch, volume, pan));

    /// <summary>Every scene opened, in order.</summary>
    public List<FakeAudioScene> Scenes { get; } = new();

    public IAudioScene OpenScene(string owner)
    {
        var scene = new FakeAudioScene(owner);
        Scenes.Add(scene);
        return scene;
    }

    public void ReleaseOwner(string owner)
    {
        Released.Add(owner);
        foreach (var scene in Scenes.Where(s => s.Owner == owner).ToList())
            scene.Dispose();
        foreach (var channel in Channels.Where(c => c.Owner == owner).ToList())
            channel.Dispose();
    }
}

/// <summary>An <see cref="IAudioScene"/> that records: where the
/// listener was put, the sources opened and where each is, and what
/// was played with no position. Its channels and one-shots are its
/// own lists, not the service's.</summary>
public sealed class FakeAudioScene : IAudioScene
{
    public FakeAudioScene(string owner) => Owner = owner;

    public string Owner { get; }
    public float Volume { get; set; } = 1f;
    public (float X, float Y, float Z, float Angle) Listener { get; private set; } = (0, 0, 0, 90);

    /// <summary>Every source opened, disposed ones included.</summary>
    public List<FakeAudioSource> Sources { get; } = new();
    public List<FakeAudioChannel> Channels { get; } = new();
    public List<FakeOneShot> OneShots { get; } = new();
    public bool IsDisposed { get; private set; }

    public void SetListener(float x, float y, float z, float angleDegrees) =>
        Listener = (x, y, z, angleDegrees);

    public IAudioSource OpenSource()
    {
        var source = new FakeAudioSource(Owner);
        Sources.Add(source);
        return source;
    }

    public IAudioChannel OpenChannel()
    {
        var channel = new FakeAudioChannel(Owner);
        Channels.Add(channel);
        return channel;
    }

    public void PlayOneShot(string path, float pitch = 1f, float volume = 1f) =>
        OneShots.Add(new FakeOneShot(Owner, path, pitch, volume));

    public void Dispose()
    {
        IsDisposed = true;
        foreach (var source in Sources)
            source.Dispose();
        foreach (var channel in Channels)
            channel.Dispose();
    }
}

public sealed class FakeAudioSource : IAudioSource
{
    public FakeAudioSource(string owner) => Owner = owner;

    public string Owner { get; }
    public (float X, float Y, float Z) Position { get; private set; }
    public float MaxDistance { get; set; } = 100f;
    public List<FakeAudioChannel> Channels { get; } = new();
    public List<FakeOneShot> OneShots { get; } = new();
    public bool IsDisposed { get; private set; }

    public void SetPosition(float x, float y, float z) => Position = (x, y, z);

    public IAudioChannel OpenChannel()
    {
        var channel = new FakeAudioChannel(Owner);
        Channels.Add(channel);
        return channel;
    }

    public void PlayOneShot(string path, float pitch = 1f, float volume = 1f) =>
        OneShots.Add(new FakeOneShot(Owner, path, pitch, volume));

    public void Dispose()
    {
        IsDisposed = true;
        foreach (var channel in Channels)
            channel.Dispose();
    }
}

public sealed record FakeOneShot(string Owner, string Path, float Pitch, float Volume, float Pan = 0f);

public sealed record FakeSamples(float[] Samples, uint Channels, uint SampleRate);

/// <summary>A live stream as the audio stack received it: every sample
/// written is taken at once.</summary>
public sealed class FakeAudioFeed(uint channels, uint sampleRate) : IAudioFeed
{
    private readonly List<float> _samples = new();

    public uint Channels { get; } = channels;
    public uint SampleRate { get; } = sampleRate;
    public bool IsClosed { get; set; }
    public bool IsCompleted { get; private set; }

    public int SampleCount
    {
        get
        {
            lock (_samples)
                return _samples.Count;
        }
    }

    public int Write(ReadOnlySpan<float> samples)
    {
        if (IsClosed)
            return 0;
        lock (_samples)
            _samples.AddRange(samples.ToArray());
        return samples.Length;
    }

    public void Complete() => IsCompleted = true;
}

public sealed class FakeAudioChannel : IAudioChannel
{
    public FakeAudioChannel(string owner) => Owner = owner;

    public string Owner { get; }
    public List<string> Loaded { get; } = new();

    /// <summary>Every buffer of samples loaded, in order.</summary>
    public List<FakeSamples> LoadedSamples { get; } = new();
    public List<string> Calls { get; } = new();
    public List<IReadOnlyList<SoundEffect>> Chains { get; } = new();
    public bool IsDisposed { get; private set; }
    public float Volume { get; set; } = 1f;
    public float Pitch { get; set; } = 1f;
    public bool Looping { get; set; }
    public bool FailNextLoad { get; set; }

    /// <summary>What the channel reports as its length; a test sets it
    /// for the program that paces itself by it.</summary>
    public ulong LengthMs { get; set; }

    private bool _loaded;
    private bool _atEnd;
    private bool _playing;
    private ulong _position;

    public bool IsPlaying => IsLoaded && _playing && !_atEnd;

    // A disposed channel is a dead channel, as the real one is: its
    // sound is gone, so it reports nothing loaded and no position.
    // Tests of close-time ordering depend on that being modelled.
    public bool IsLoaded => _loaded && !IsDisposed;

    public bool AtEnd
    {
        get => _atEnd && IsLoaded;
        set => _atEnd = value;
    }

    public ulong PositionMs
    {
        get => IsLoaded ? _position : 0;
        set
        {
            if (IsLoaded)
                _position = value;
        }
    }

    /// <summary>The volume as the player's slider reads it.</summary>
    public int VolumePercent => (int)Math.Round(Volume * 100);

    public void Load(string path, bool preload = false)
    {
        if (FailNextLoad)
        {
            FailNextLoad = false;
            throw new AudioException("fake load failure");
        }
        CloseFeeds();
        Loaded.Add(path);
        _loaded = true;
        _atEnd = false;
        _playing = false;
        _position = 0;
    }

    /// <summary>Every live stream opened, in order.</summary>
    public List<FakeAudioFeed> Feeds { get; } = new();

    public IAudioFeed LoadFeed(uint channels, uint sampleRate, int bufferSeconds = 10)
    {
        CloseFeeds();
        var feed = new FakeAudioFeed(channels, sampleRate);
        Feeds.Add(feed);
        _loaded = true;
        _atEnd = false;
        _playing = false;
        _position = 0;
        return feed;
    }

    private void CloseFeeds()
    {
        foreach (var feed in Feeds)
            feed.IsClosed = true;
    }

    public void LoadSamples(float[] samples, uint channels, uint sampleRate)
    {
        CloseFeeds();
        LoadedSamples.Add(new FakeSamples((float[])samples.Clone(), channels, sampleRate));
        _loaded = true;
        _atEnd = false;
        _playing = false;
        _position = 0;
    }

    public void Play()
    {
        Calls.Add("play");
        _playing = true;
    }

    public void Pause()
    {
        Calls.Add("pause");
        _playing = false;
    }

    public void Stop()
    {
        Calls.Add("stop");
        _playing = false;
        _position = 0;
    }

    public void SetEffects(IReadOnlyList<SoundEffect> effects) => Chains.Add(effects.ToList());

    public void Dispose()
    {
        CloseFeeds();
        IsDisposed = true;
    }
}

/// <summary>An <see cref="ISystemHotkeys"/> with no OS behind it:
/// records what the shell registered, and refuses whatever a test puts
/// in <see cref="Taken"/> the way another program holding the combo
/// would.</summary>
public sealed class FakeSystemHotkeys : ISystemHotkeys
{
    public Dictionary<int, KeyCombo> Registered { get; } = new();

    /// <summary>Combos another program already holds.</summary>
    public HashSet<KeyCombo> Taken { get; } = new();

    public string? Register(int id, KeyCombo combo)
    {
        Registered.Remove(id);
        if (Taken.Contains(combo))
            return "is already taken by another program";
        Registered[id] = combo;
        return null;
    }

    public void Unregister(int id) => Registered.Remove(id);

    /// <summary>Whether the combo is registered right now.</summary>
    public bool Holds(KeyCombo combo) => Registered.ContainsValue(combo);

    /// <summary>The id the combo is registered under, or null.</summary>
    public int? IdOf(KeyCombo combo)
    {
        foreach (var (id, registered) in Registered)
            if (registered == combo)
                return id;
        return null;
    }
}

/// <summary>An <see cref="ISystemTray"/> with no taskbar behind it:
/// whether the icon is there and the window hidden, and a tray that
/// refuses the icon when a test sets <see cref="Refuses"/>, as one
/// with no Explorer running would.</summary>
public sealed class FakeSystemTray : ISystemTray
{
    /// <summary>The reason every <see cref="ShowIcon"/> fails, or null.</summary>
    public string? Refuses { get; set; }

    public string? Tooltip { get; private set; }
    public IReadOnlyList<TrayMenuItem> Menu { get; private set; } = Array.Empty<TrayMenuItem>();
    public bool HasIcon { get; private set; }
    public bool IsWindowHidden { get; private set; }

    public string? ShowIcon(string tooltip, IReadOnlyList<TrayMenuItem> menu)
    {
        if (Refuses is { } reason)
            return reason;
        Tooltip = tooltip;
        Menu = menu;
        HasIcon = true;
        return null;
    }

    public void RemoveIcon() => HasIcon = false;

    public void HideWindow() => IsWindowHidden = true;

    public void ShowWindow() => IsWindowHidden = false;
}
