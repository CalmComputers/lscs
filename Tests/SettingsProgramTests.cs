using System.IO.Compression;
using Lightspeed.Core;
using Lightspeed.Files;
using Lightspeed.Settings;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

public sealed class SettingsProgramTests : IDisposable
{
    private readonly string _root;
    private readonly string _settingsDir;
    private readonly FileIndexService _index;
    private readonly IndexSubscriptions _subscriptions;
    private readonly IndexLog _log;

    public SettingsProgramTests()
    {
        _root = Path.Combine(
            Path.GetTempPath(), "lightspeed-setapp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "thing.txt"), "x");
        _settingsDir = Path.Combine(
            Path.GetTempPath(), "lightspeed-setapp-settings-" + Guid.NewGuid().ToString("N"));
        _index = new FileIndexService(Array.Empty<string>());
        _index.Start();
        _subscriptions = new IndexSubscriptions(
            _index, new SettingsService(new SettingsStore(_settingsDir)));
        _log = new IndexLog(_settingsDir);
    }

    public void Dispose()
    {
        _index.Dispose();
        Directory.Delete(_root, recursive: true);
        if (Directory.Exists(_settingsDir))
            Directory.Delete(_settingsDir, recursive: true);
    }

    private ShellTestUi Open(params ProgramDefinition[] others) => Open(null, others);

    private ShellTestUi Open(ProgramReport? programs, params ProgramDefinition[] others)
    {
        var definitions = new List<ProgramDefinition>
            { SettingsProgram.Create(_subscriptions, _log, programs) };
        definitions.AddRange(others);
        var ui = new ShellTestUi(definitions.ToArray());
        ui.Shell.Spawn("Settings");
        ui.Drain();
        return ui;
    }

    private void Type(ShellTestUi ui, string text)
    {
        foreach (var c in text)
            ui.Host.HandleInput(InputEvent.TypeChar(c));
    }

    [Fact]
    public void TheScreenIsOneSearchableList()
    {
        using var ui = Open();
        ui.Input(InputKind.SpeakFocus);
        // Settings' own declarations lead; the folder count renders in
        // the line.
        Assert.Contains(ui.Spoken(), s =>
            s.Contains("Settings") && s.Contains("Indexed folders: 0"));
    }

    [Fact]
    public void FoldersEditorAddsAndRemoves()
    {
        using var ui = Open();
        Assert.True(ui.Input(InputKind.Activate));
        Assert.Contains(ui.Spoken(), s => s.Contains("Indexed folders"));

        // The editor: folder list, Add, Remove. Add opens the path
        // prompt; typing a path and Enter (the dialog primary) lists
        // and indexes it.
        Assert.True(ui.Input(InputKind.NavigateNext)); // Add folder
        Assert.True(ui.Input(InputKind.Activate));
        ui.Drain();
        Type(ui, _root);
        Assert.True(ui.Input(InputKind.Activate));
        Assert.Contains(ui.Spoken(), s => s.Contains($"Added {_root}"));
        Assert.Contains(_root, _subscriptions.Folders);

        for (var i = 0; i < 500 && !_index.IsCovered(_root); i++)
            Thread.Sleep(10);
        Assert.True(_index.IsCovered(_root));

        // The add prompt closed onto the Add button; the refreshed
        // list is one step back, Remove one step forward.
        Assert.True(ui.Input(InputKind.NavigatePrev));
        ui.Drain();
        ui.Input(InputKind.SpeakFocus);
        Assert.Contains(ui.Spoken(), s => s.Contains(_root));
        Assert.True(ui.Input(InputKind.NavigateNext)); // Add folder
        Assert.True(ui.Input(InputKind.NavigateNext)); // Remove folder
        Assert.True(ui.Input(InputKind.Activate));
        Assert.Contains(ui.Spoken(), s => s.Contains($"Removed {_root}"));
        Assert.Empty(_subscriptions.Folders);
        Assert.False(_index.IsCovered(_root));
    }

    [Fact]
    public void TheListIncludesBufferSize()
    {
        using var ui = Open();
        ui.Input(InputKind.MoveDown);
        Assert.Contains(ui.Spoken(), s => s.Contains("Buffer size"));
    }

    /// <summary>The editor labels its sizes in milliseconds at the live
    /// sample rate, and picking one goes to the shell's audio service —
    /// Settings itself neither holds the device nor writes the
    /// document.</summary>
    [Fact]
    public void TheBufferEditorSizesTheDeviceThroughTheAudioService()
    {
        using var ui = Open();
        ui.Input(InputKind.MoveDown);
        Assert.True(ui.Input(InputKind.Activate));
        // 48 kHz, so 512 frames reads as 10.7 milliseconds.
        Assert.Contains(ui.Spoken(), s => s.Contains("512 frames, 10.7 milliseconds"));

        ui.Input(InputKind.MoveUp); // 256 frames
        ui.Drain();
        Assert.Equal(256u, ui.Audio.PeriodFrames);
    }

    [Fact]
    public void TheBufferDefaultsToFiveHundredTwelveFrames()
    {
        Assert.Equal(512u, new AudioSettings().PeriodFrames);
        Assert.Equal(512u, AudioSettings.DefaultPeriodFrames);
    }

    [Fact]
    public void TheLogReadsNewestFirst()
    {
        _log.Append("older entry about indexing");
        _log.Append("newer entry about a refusal");
        using var ui = Open();
        ui.Input(InputKind.MoveDown); // Buffer size
        ui.Input(InputKind.MoveDown); // Programs
        ui.Input(InputKind.MoveDown); // Install a program
        ui.Input(InputKind.MoveDown); // Indexing log
        Assert.True(ui.Input(InputKind.Activate));

        var spoken = ui.Spoken();
        Assert.Contains(spoken, s => s.Contains("Indexing log"));
        // Newest first: the focused line is the refusal.
        Assert.Contains(spoken, s => s.Contains("newer entry about a refusal"));
    }

    /// <summary>A program with declared settings, standing in for any
    /// external program: one toggle and one text value bound to plain
    /// fields.</summary>
    private sealed class FakeState
    {
        public bool Dark;
        public string Greeting = "";
    }

    private static ProgramDefinition Declaring(FakeState state) => new()
    {
        Name = "Fake",
        Capabilities = new Capability[]
        {
            new Capability.DeclaresSettings(_ => new SettingDescriptor[]
            {
                new SettingDescriptor.Toggle(
                    "Dark mode", "Draws everything darkly.",
                    Get: () => state.Dark,
                    Set: value => { state.Dark = value; return null; })
                {
                    Keywords = new[] { "theme" },
                },
                new SettingDescriptor.Text(
                    "Greeting", "What the fake program says on start.",
                    Get: () => state.Greeting,
                    Set: value => { state.Greeting = value; return null; }),
            }),
        },
        Build = _ => { },
    };

    [Fact]
    public void AnotherProgramsDeclarationsAppearAndItsToggleFlipsInPlace()
    {
        var state = new FakeState();
        using var ui = Open(Declaring(state));

        // Search reaches the keyword, not just the name.
        Type(ui, "theme");
        Assert.Contains(ui.Spoken(), s => s.Contains("Dark mode: off"));

        Assert.True(ui.Input(InputKind.Activate));
        var spoken = ui.Spoken(); // dispatch runs the posted activation
        Assert.True(state.Dark);
        Assert.Contains("On", spoken);

        // The line re-renders from the live getter.
        ui.Input(InputKind.SpeakFocus);
        Assert.Contains(ui.Spoken(), s => s.Contains("Dark mode: on"));
    }

    [Fact]
    public void ATextSettingEditsThroughItsDialog()
    {
        var state = new FakeState();
        using var ui = Open(Declaring(state));

        Type(ui, "greeting");
        ui.Drain();
        Assert.True(ui.Input(InputKind.Activate));
        ui.Drain();
        Type(ui, "hello");
        Assert.True(ui.Input(InputKind.Activate)); // the dialog primary, Save
        ui.Drain(); // dispatch runs the posted activation

        Assert.Equal("hello", state.Greeting);
    }

    [Fact]
    public void TheProgramsPageListsWhatLoadedAndWhatDidNot()
    {
        var report = new ProgramReport();
        report.Add(new ProgramRecord("Editor", ProgramSource.BuiltIn, null, null, null));
        report.Add(new ProgramRecord("Wick", ProgramSource.Installed, "wikipedia", "1.2.0", @"C:\x"));
        report.Refuse(new ProgramRefusal("stale", "0.9.0", "built for contract version 0"));
        using var ui = Open(report);

        Type(ui, "programs");
        Assert.True(ui.Input(InputKind.Activate));
        var heard = ui.Spoken();
        Assert.Contains(heard, s => s.Contains("Editor, built in"));

        Assert.True(ui.Input(InputKind.MoveDown));
        Assert.Contains(ui.Spoken(), s => s.Contains("Wick 1.2.0, installed"));
        Assert.True(ui.Input(InputKind.MoveDown));
        Assert.Contains(ui.Spoken(),
            s => s.Contains("Did not load: stale 0.9.0: built for contract version 0"));
    }

    /// <summary>The install flow, from a package routed in as the
    /// launch argument: the manifest is read, the question names the
    /// program and version, Yes extracts into the layout, and the
    /// announcement says it takes effect at the next launch.</summary>
    [Fact]
    public void ActivatingAPackageInstallsItAfterConfirming()
    {
        var programsRoot = Path.Combine(_settingsDir, "programs");
        var package = Path.Combine(_settingsDir, "wick" + ProgramPackage.Extension);
        Directory.CreateDirectory(_settingsDir);
        TestSigning.Pack(
            package, typeof(Lightspeed.Wikipedia.WikipediaEntry).Assembly.Location,
            "wikipedia", "1.2.3", "Wick");

        var definitions = new[]
        {
            SettingsProgram.Create(_subscriptions, _log, null, programsRoot, TestSigning.Trust),
        };
        using var ui = new ShellTestUi(definitions);
        // The router's path: Settings claims .lsi, so opening the
        // package spawns it with the path.
        ui.Shell.OpenPath(package, isDirectory: false);
        Assert.Contains(ui.Spoken(), s => s.Contains("Install Wick 1.2.3?"));

        Assert.True(ui.Input(InputKind.Activate)); // Yes
        Assert.Contains(ui.Spoken(),
            s => s.Contains("Installed Wick 1.2.3. Restart Lightspeed to use it."));
        Assert.True(File.Exists(Path.Combine(
            programsRoot, "wikipedia", "1.2.3", ProgramPackage.ManifestFileName)));
    }

    [Fact]
    public void APackageThatIsNotOneIsRefusedAloud()
    {
        var programsRoot = Path.Combine(_settingsDir, "programs");
        var package = Path.Combine(_settingsDir, "junk" + ProgramPackage.Extension);
        Directory.CreateDirectory(_settingsDir);
        File.WriteAllText(package, "not a zip");

        var definitions = new[] { SettingsProgram.Create(_subscriptions, _log, null, programsRoot) };
        using var ui = new ShellTestUi(definitions);
        ui.Shell.OpenPath(package, isDirectory: false);
        Assert.Contains(ui.Spoken(), s => s.Contains("Could not read junk.lsi"));
        Assert.False(Directory.Exists(programsRoot));
    }
}
