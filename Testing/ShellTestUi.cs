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

    private readonly string _settingsDir = Path.Combine(
        Path.GetTempPath(), "lightspeed-tests-" + Guid.NewGuid().ToString("N"));

    public ShellTestUi(params ProgramDefinition[] definitions)
        : this(null, definitions)
    {
    }

    public ShellTestUi(IFileOpener? opener, params ProgramDefinition[] definitions)
    {
        Shell = new Shell(
            Host, definitions,
            new SettingsService(new SettingsStore(_settingsDir)), opener ?? Opener, Audio);
    }

    public override void Dispose()
    {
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
