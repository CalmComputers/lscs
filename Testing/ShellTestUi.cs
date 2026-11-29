using Lightspeed.Core;
using Srui;
using Srui.Testing;

namespace Lightspeed.Testing;

/// <summary>A headless shell over a temp settings directory: register
/// programs, spawn, drive input, assert what the shared reader hears.
/// SRUI's <see cref="TestHost"/> supplies the discipline - every input
/// method, <see cref="Spawn"/>, <see cref="TestHost.Tick"/>, and
/// <see cref="Harness.Wait"/> is a step whose speech is the next
/// batch, and <see cref="Harness.Expect"/> asserts that batch exactly.
/// The shell's opener and audio are faked, so nothing here launches a
/// process or opens a device; a test reads what the program asked of
/// them off the fakes.</summary>
public class ShellTestUi : TestHost
{
    public Shell Shell { get; }
    public FakeOpener Opener { get; } = new();

    /// <summary>The shell's audio, faked: a headless suite must never
    /// open a device, and the fake is where the media tests read what
    /// the player asked the audio stack to do.</summary>
    public FakeAudioService Audio { get; } = new();

    /// <summary>The OS hotkey table, faked: what the shell registered
    /// system-wide, and where a test presses one.</summary>
    public FakeSystemHotkeys Hotkeys { get; } = new();

    /// <summary>The system tray, faked: whether the icon is there and
    /// the window hidden. A test activates the icon or picks from its
    /// menu through the host's hooks, as the pump would.</summary>
    public FakeSystemTray Tray { get; } = new();

    /// <summary>The shell's embeddings, faked: hashed letters, no
    /// model.</summary>
    public FakeEmbeddings Embeddings { get; } = new();

    private readonly string _settingsDir = Path.Combine(
        Path.GetTempPath(), "lightspeed-tests-" + Guid.NewGuid().ToString("N"));

    public ShellTestUi(params ProgramDefinition[] definitions)
        : this(null, definitions)
    {
    }

    public ShellTestUi(IFileOpener? opener, params ProgramDefinition[] definitions)
        : this(opener, null, definitions)
    {
    }

    /// <summary>A shell over a given drive registry - the one the
    /// test's <see cref="IndexSandbox"/> carries, so a fake remote is
    /// seen by the index and the shell alike.</summary>
    public ShellTestUi(IFileOpener? opener, Drives? drives, params ProgramDefinition[] definitions)
    {
        Shell = new Shell(
            Host, definitions,
            new SettingsService(new SettingsStore(_settingsDir)), opener ?? Opener, Audio, drives);
        Shell.Hotkeys = Hotkeys;
        Shell.Tray = Tray;
        Shell.Embeddings = Embeddings;
    }

    /// <summary>Press a system-wide hotkey the way the OS delivers one:
    /// by its registration, from wherever focus is, no key events. A
    /// step. Fails when the combo is not registered - the press would
    /// have gone to whatever program held it instead.</summary>
    public void Hotkey(string combo)
    {
        var parsed = ComboSpec.Parse(combo);
        if (Hotkeys.IdOf(parsed) is not { } id)
            throw new SruiAssertException($"{parsed.DisplayName()} is not registered system-wide");
        Step(() =>
        {
            Shell.HotkeyPressed(id);
            return true;
        });
    }

    public override void Dispose()
    {
        // As quitting does: every instance closes, so its close-time
        // work runs and what it holds (an open database) is let go
        // before the settings folder is deleted.
        foreach (var hosted in Host.Apps.ToList())
            if (!hosted.IsClosed)
                hosted.Close();
        base.Dispose();
        if (Directory.Exists(_settingsDir))
            Directory.Delete(_settingsDir, recursive: true);
    }

    /// <summary>Spawn a program and activate it - a step, so what the
    /// spawn speaks (the program's name, then its focused widget) is
    /// the next batch. Null when the factory threw and the shell
    /// refused it, as <see cref="Shell.Spawn"/>.</summary>
    public HostedApp? Spawn(
        string name,
        string? argument = null,
        SwitchAnnouncement announcement = SwitchAnnouncement.NameAndFocus)
    {
        HostedApp? hosted = null;
        Step(() =>
        {
            hosted = Shell.Spawn(name, argument, announcement);
            return hosted is not null;
        });
        return hosted;
    }
}
