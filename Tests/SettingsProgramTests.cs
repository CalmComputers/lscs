using Lightspeed.Core;
using Lightspeed.Settings;
using Lightspeed.Testing;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

public sealed class SettingsProgramTests : IDisposable
{
    private readonly IndexSandbox _sandbox = new();
    private readonly string _settingsDir;
    private readonly FileIndexService _index;
    private readonly IndexSubscriptions _subscriptions;
    private readonly IndexLog _log;

    public SettingsProgramTests()
    {
        _sandbox.File("thing.txt", "x");
        _settingsDir = Path.Combine(
            Path.GetTempPath(), "lightspeed-setapp-settings-" + Guid.NewGuid().ToString("N"));
        // The index under test starts with no roots; the folder editor
        // is what adds the sandbox to it.
        _index = new FileIndexService(Array.Empty<string>());
        _index.Start();
        _subscriptions = new IndexSubscriptions(
            _index, new SettingsService(new SettingsStore(_settingsDir)));
        _log = new IndexLog(_settingsDir);
    }

    public void Dispose()
    {
        _index.Dispose();
        _sandbox.Dispose();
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
        ui.Spawn("Settings");
        return ui;
    }

    [Fact]
    public void TheScreenIsOneSearchableList()
    {
        using var ui = Open();
        ui.Input(InputKind.SpeakFocus);
        // Settings' own declarations lead; the folder count renders in
        // the line.
        ui.Expect("Settings list Indexed folders: 0 no filter");
    }

    [Fact]
    public void FoldersEditorAddsAndRemoves()
    {
        using var ui = Open();
        Assert.True(ui.Press("enter"));
        ui.Expect("Indexed folders list empty");

        // The editor: folder list, Add, Remove. Add opens the path
        // prompt; typing a path and Enter (the dialog primary) lists
        // and indexes it.
        Assert.True(ui.Press("tab")); // Add folder
        Assert.True(ui.Press("enter"));
        ui.Type(_sandbox.Root);
        Assert.True(ui.Press("enter"));
        // SPEECH: the prompt closing re-reads the Add button the user pressed to open it.
        ui.Expect($"Added {_sandbox.Root}", "Add folder button");
        Assert.Contains(_sandbox.Root, _subscriptions.Folders);

        ui.Until(() => _index.IsCovered(_sandbox.Root), "the index to cover the folder");
        Assert.True(_index.IsCovered(_sandbox.Root));

        // The add prompt closed onto the Add button; the refreshed
        // list is one step back, Remove one step forward.
        Assert.True(ui.Press("shift+tab"));
        ui.Expect($"Indexed folders list {_sandbox.Root}");
        Assert.True(ui.Press("tab")); // Add folder
        Assert.True(ui.Press("tab")); // Remove folder
        Assert.True(ui.Press("enter"));
        ui.Expect($"Removed {_sandbox.Root}");
        Assert.Empty(_subscriptions.Folders);
        Assert.False(_index.IsCovered(_sandbox.Root));
    }

    [Fact]
    public void TheListIncludesBufferSize()
    {
        using var ui = Open();
        ui.Press("down");
        ui.Expect("Buffer size 2 of 12");
    }

    /// <summary>The editor labels its sizes in milliseconds at the live
    /// sample rate, and picking one goes to the shell's audio service -
    /// Settings itself neither holds the device nor writes the
    /// document.</summary>
    [Fact]
    public void TheBufferEditorSizesTheDeviceThroughTheAudioService()
    {
        using var ui = Open();
        ui.Press("down");
        Assert.True(ui.Press("enter"));
        // 48 kHz, so 512 frames reads as 10.7 milliseconds.
        ui.Expect("Buffer size list 512 frames, 10.7 milliseconds");

        ui.Press("up"); // 256 frames
        ui.Expect("256 frames, 5.3 milliseconds");
        Assert.Equal(256u, ui.Audio.PeriodFrames);
    }

    /// <summary>A page (Get programs) ranks by the same rules as a
    /// setting: the line the query starts comes first, whether the
    /// query is its initials or its first word - not the three speech
    /// switches whose "widget" happens to contain g, e, t.</summary>
    [Theory]
    [InlineData("gp")]
    [InlineData("get")]
    public void TheLineTheQueryStartsComesFirst(string query)
    {
        using var ui = Open();
        ui.Type(query);
        ui.Input(InputKind.SpeakFocus);
        ui.Expect($"Settings list Get programs filter {query}");
    }

    /// <summary>The speech switches are the shell's: flipping one
    /// writes the shell's speech document, which is what the next
    /// launch applies to the shared reader. (A headless host has no
    /// reader to watch follow it.)</summary>
    [Fact]
    public void TheSpeechSwitchesEditTheShellsSpeechDocument()
    {
        using var ui = Open();
        ui.Type("verbosity");
        ui.Expect("Typing echo 1 of 4");
        ui.Press("down");
        ui.Expect("Announce widget type: on 2 of 4");
        Assert.True(ui.Shell.Speech.Roles);

        Assert.True(ui.Press("enter"));
        ui.Expect("Off");
        Assert.False(ui.Shell.Speech.Roles);
        Assert.True(ui.Shell.Speech.Shortcuts);
    }

    /// <summary>Typing echo is a choice over the same speech document,
    /// applied to the host's live verbosity on selection - so the very
    /// next keystroke follows it.</summary>
    [Fact]
    public void TypingEchoEditsTheDocumentAndTheLiveVerbosity()
    {
        using var ui = Open();
        ui.Type("echo");
        ui.Input(InputKind.SpeakFocus);
        ui.Expect("Settings list Typing echo filter echo");
        Assert.True(ui.Press("enter"));
        ui.Expect("Typing echo list Characters and words");

        ui.Press("down");
        ui.Expect("Characters");
        Assert.Equal(TypingEcho.Characters, ui.Shell.Speech.Echo);
        Assert.Equal(TypingEcho.Characters, ui.Host.Verbosity.Echo);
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
        ui.Press("down"); // Buffer size
        ui.Press("down"); // Announce widget type
        ui.Press("down"); // Announce widget shortcut
        ui.Press("down"); // Announce other widget information
        ui.Press("down"); // Typing echo
        ui.Press("down"); // API key
        ui.Press("down"); // Server
        ui.Press("down"); // Programs
        ui.Press("down"); // Get programs
        ui.Press("down"); // Install a program
        ui.Press("down"); // Indexing log
        Assert.True(ui.Press("enter"));

        // Newest first: the focused line is the refusal. The line
        // carries the entry's wall-clock timestamp, so an exact batch
        // is impossible.
        var line = Assert.Single(ui.Spoken());
        Assert.StartsWith("Indexing log list ", line);
        Assert.EndsWith("  newer entry about a refusal", line);
    }

    /// <summary>A program with declared settings, standing in for any
    /// external program: one toggle and one text value bound to plain
    /// fields.</summary>
    private sealed class FakeState
    {
        public bool Dark;
        public string Greeting = "";
        public string Library = "";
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
                new SettingDescriptor.Path(
                    "Library folder", "Where the fake program keeps its things.",
                    Get: () => state.Library,
                    Set: value => { state.Library = value; return $"Library at {value}"; }),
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
        ui.Type("theme");
        ui.Expect("Dark mode: off 1 of 7");

        Assert.True(ui.Press("enter")); // dispatch runs the posted activation
        Assert.True(state.Dark);
        ui.Expect("On");

        // The line re-renders from the live getter.
        ui.Input(InputKind.SpeakFocus);
        ui.Expect("Settings list Dark mode: on filter theme");
    }

    [Fact]
    public void ATextSettingEditsThroughItsDialog()
    {
        var state = new FakeState();
        using var ui = Open(Declaring(state));

        ui.Type("greeting");
        Assert.True(ui.Press("enter"));
        ui.Type("hello");
        Assert.True(ui.Press("enter")); // the dialog primary, Save

        Assert.Equal("hello", state.Greeting);
    }

    /// <summary>A path setting edits like text - typed, then Save -
    /// with a Browse beside it into the folder picker, and the line
    /// shows the folder it holds.</summary>
    [Fact]
    public void APathSettingEditsThroughItsDialogAndShowsItsValue()
    {
        var state = new FakeState();
        using var ui = Open(Declaring(state));

        ui.Type("library");
        Assert.True(ui.Press("enter"));
        ui.Expect("Library folder edit blank");
        ui.Type(@"C:\Things");
        Assert.True(ui.Press("enter")); // the dialog primary, Save
        // SPEECH: the setter's announcement already said the value; the closing focus restore says it again with the whole line.
        ui.Expect(@"Library at C:\Things", @"Settings list Library folder: C:\Things filter library");

        Assert.Equal(@"C:\Things", state.Library);
        ui.Input(InputKind.SpeakFocus);
        ui.Expect(@"Settings list Library folder: C:\Things filter library");
    }

    [Fact]
    public void TheProgramsPageListsWhatLoadedAndWhatDidNot()
    {
        var report = new ProgramReport();
        report.Add(new ProgramRecord("Editor", ProgramSource.BuiltIn, null, null, null));
        report.Add(new ProgramRecord("Wick", ProgramSource.Installed, "wikipedia", "1.2.0", @"C:\x"));
        report.Refuse(new ProgramRefusal("stale", "0.9.0", "built for contract version 0"));
        using var ui = Open(report);

        ui.Type("programs");
        Assert.True(ui.Press("enter"));
        ui.Expect("Programs list Editor, built in");

        Assert.True(ui.Press("down"));
        ui.Expect("Wick 1.2.0, installed");
        Assert.True(ui.Press("down"));
        ui.Expect("Did not load: stale 0.9.0: built for contract version 0");
    }
}
