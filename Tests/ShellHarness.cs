using Lightspeed.Core;
using Srui;

namespace Lightspeed.Tests;

/// <summary>Records the shared accessibility stream and renders it to
/// utterances, the way SRUI's own behavioral tests assert speech.</summary>
internal sealed class RecordingReader : IReader
{
    public List<AccessibilityEvent> Events { get; } = new();

    public void OnEvent(AccessibilityEvent e) => Events.Add(e);
}

/// <summary>A headless shell over a temp settings directory: build
/// programs, spawn, drive input, assert what the shared reader hears.</summary>
internal sealed class ShellTestUi : IDisposable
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

    public ShellTestUi(IFileOpener? opener, params ProgramDefinition[] definitions)
    {
        Host.AddReader(Reader);
        Shell = new Shell(
            Host, definitions,
            new SettingsService(new SettingsStore(_settingsDir)), opener ?? Opener);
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

    /// <summary>One host iteration — what folds a hosted app's Quit
    /// into Close.</summary>
    public void Tick() => Host.Tick();
}

/// <summary>A single headless app with a recording reader — for
/// widget-level tests that need no shell.</summary>
internal sealed class AppTestUi : IDisposable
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
internal sealed class FakeOpener : IFileOpener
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
