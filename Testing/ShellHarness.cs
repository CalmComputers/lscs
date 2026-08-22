using Lightspeed.Core;
using Srui;
using Srui.Audio;

namespace Lightspeed.Testing;

/// <summary>Records the shared accessibility stream and renders it to
/// utterances, the way SRUI's own behavioral tests assert speech.</summary>
public sealed class RecordingReader : IReader
{
    public List<AccessibilityEvent> Events { get; } = new();

    public void OnEvent(AccessibilityEvent e) => Events.Add(e);
}

/// <summary>A headless shell over a temp settings directory: build
/// programs, spawn, drive input, assert what the shared reader hears.</summary>
public sealed class ShellTestUi : IDisposable
{
    public MultiAppHost Host { get; } = MultiAppHost.Headless();
    public Shell Shell { get; }
    public RecordingReader Reader { get; } = new();
    public FakeOpener Opener { get; } = new();

    private readonly string _settingsDir = Path.Combine(
        Path.GetTempPath(), "lightspeed-tests-" + Guid.NewGuid().ToString("N"));

    public ShellTestUi(params ProgramDefinition[] definitions)
        : this(null, definitions)
    {
    }

    /// <summary>The shell's audio, faked: a headless suite must never
    /// open a device, and the fake is where the media tests read what
    /// the player asked the audio stack to do.</summary>
    public FakeAudioService Audio { get; } = new();

    public ShellTestUi(IFileOpener? opener, params ProgramDefinition[] definitions)
    {
        Host.AddReader(Reader);
        Shell = new Shell(
            Host, definitions,
            new SettingsService(new SettingsStore(_settingsDir)), opener ?? Opener, Audio);
    }

    public void Dispose()
    {
        Host.Dispose();
        if (Directory.Exists(_settingsDir))
            Directory.Delete(_settingsDir, recursive: true);
    }

    /// <summary>Deliver queued messages and output, returning the
    /// utterances heard since the last call.</summary>
    public List<string> Spoken()
    {
        Host.DispatchEvents();
        var result = Reader.Events
            .Select(SpeechRenderer.RenderEvent)
            .Where(s => s is not null)
            .Select(s => s!)
            .ToList();
        Reader.Events.Clear();
        return result;
    }

    public void Drain()
    {
        Host.DispatchEvents();
        Reader.Events.Clear();
    }

    public bool Input(InputKind kind) => Host.HandleInput(InputEvent.Simple(kind));

    public bool Combo(KeyCombo combo)
    {
        var (key, mods) = combo.ToFlat();
        return Host.HandleInput(InputEvent.RawKey(key, mods));
    }

    /// <summary>One host iteration - what folds a hosted app's Quit
    /// into Close.</summary>
    public void Tick() => Host.Tick();
}

/// <summary>A single headless app with a recording reader - for
/// widget-level tests that need no shell.</summary>
public sealed class AppTestUi : IDisposable
{
    public SruiApp App { get; } = SruiApp.Headless();
    public RecordingReader Reader { get; } = new();

    public AppTestUi() => App.AddReader(Reader);

    public void Dispose() => App.Dispose();

    public List<string> Spoken()
    {
        App.DispatchEvents();
        var result = Reader.Events
            .Select(SpeechRenderer.RenderEvent)
            .Where(s => s is not null)
            .Select(s => s!)
            .ToList();
        Reader.Events.Clear();
        return result;
    }

    public void Drain()
    {
        App.DispatchEvents();
        Reader.Events.Clear();
    }

    public bool Input(InputKind kind) => App.HandleInput(InputEvent.Simple(kind));

    public bool Type(char c) => App.HandleInput(InputEvent.TypeChar(c));

    public bool Combo(KeyCombo combo)
    {
        var (key, mods) = combo.ToFlat();
        return App.HandleInput(InputEvent.RawKey(key, mods));
    }
}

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

    public IAudioChannel OpenChannel(string owner)
    {
        var channel = new FakeAudioChannel(owner) { FailNextLoad = FailNextLoad };
        FailNextLoad = false;
        Channels.Add(channel);
        return channel;
    }

    public void PlayOneShot(string owner, string path, float pitch = 1f, float volume = 1f) =>
        OneShots.Add(new FakeOneShot(owner, path, pitch, volume));

    public void ReleaseOwner(string owner)
    {
        Released.Add(owner);
        foreach (var channel in Channels.Where(c => c.Owner == owner).ToList())
            channel.Dispose();
    }
}

public sealed record FakeOneShot(string Owner, string Path, float Pitch, float Volume);

public sealed class FakeAudioChannel : IAudioChannel
{
    public FakeAudioChannel(string owner) => Owner = owner;

    public string Owner { get; }
    public List<string> Loaded { get; } = new();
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
        Loaded.Add(path);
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

    public void Dispose() => IsDisposed = true;
}
