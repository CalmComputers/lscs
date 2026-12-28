using System.Text.RegularExpressions;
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

    /// <summary>Expect one line, its position checked but not how many
    /// lines the list has: "Dark mode: off 1 of N". The list grows with
    /// every setting any program declares, which is not these tests'
    /// business.</summary>
    private static void ExpectLine(ShellTestUi ui, string expected)
    {
        var heard = ui.Spoken().Select(u => Regex.Replace(u, @"(\d+) of \d+", "$1 of N")).ToList();
        Assert.Equal([expected], heard);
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
        ExpectLine(ui, "list Indexed folders: 0 1 of N no filter");
    }

    [Fact]
    public void AltSpaceSaysWhatTheLineUnderTheCursorDoes()
    {
        using var ui = Open();
        ui.Spoken();
        Assert.True(ui.Press("alt+space"));
        ui.Expect("The folders filesystem search covers.");
        ui.Press("down");
        ui.Spoken();
        Assert.True(ui.Press("alt+space"));
        ui.Expect("The audio device's period. Smaller answers faster; larger resists dropouts.");
        // A page as well as a setting, and with a filter typed.
        ui.Type("indexing log");
        ui.Spoken();
        Assert.True(ui.Press("alt+space"));
        ui.Expect("What the index did and why.");
        ui.Type("zzzz");
        ui.Spoken();
        Assert.True(ui.Press("alt+space"));
        ui.Expect("No setting");
    }

    [Fact]
    public void FoldersEditorAddsAndRemoves()
    {
        using var ui = Open();
        Assert.True(ui.Press("enter"));
        ui.Expect("list empty");

        // The editor: folder list, Add, Remove. Add opens the path
        // prompt; typing a path and Enter (the dialog primary) lists
        // and indexes it.
        Assert.True(ui.Press("tab")); // Add folder
        Assert.True(ui.Press("enter"));
        ui.Type(_sandbox.Root);
        Assert.True(ui.Press("enter"));
        ui.Expect($"Added {_sandbox.Root}", "Add folder button");
        Assert.Contains(_sandbox.Root, _subscriptions.Folders);

        ui.Until(() => _index.IsCovered(_sandbox.Root), "the index to cover the folder");
        Assert.True(_index.IsCovered(_sandbox.Root));

        // The add prompt closed onto the Add button (re-announced by
        // the restore); the refreshed list is one step back, Remove
        // one step forward.
        Assert.True(ui.Press("shift+tab"));
        ui.Expect($"list {_sandbox.Root}");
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
        ExpectLine(ui, "Buffer size 2 of N");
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
        ui.Expect("list 512 frames, 10.7 milliseconds");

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
        ExpectLine(ui, $"list Get programs 1 of N filter {query}");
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
        ui.Expect("Typing echo 1 of 6");
        ui.Press("down");
        ui.Expect("Report indentation 2 of 6");
        ui.Press("down");
        ui.Expect("Returning from dialogs 3 of 6");
        ui.Press("down");
        ui.Expect("Announce widget type: on 4 of 6");
        Assert.True(ui.Shell.Speech.Roles);

        // The flip is heard as the line it changed, in place.
        Assert.True(ui.Press("enter"));
        ui.Expect("Announce widget type: off");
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
        ExpectLine(ui, "list Typing echo 1 of N filter echo");
        Assert.True(ui.Press("enter"));
        ui.Expect("list Characters and words");

        ui.Press("down");
        ui.Expect("Characters");
        Assert.Equal(TypingEcho.Characters, ui.Shell.Speech.Echo);
        Assert.Equal(TypingEcho.Characters, ui.Host.Verbosity.Echo);
    }

    /// <summary>How indentation is reported is off until chosen, and a
    /// choice over the same document and live verbosity.</summary>
    [Fact]
    public void ReportIndentationEditsTheDocumentAndTheLiveVerbosity()
    {
        using var ui = Open();
        Assert.Equal(IndentReading.Off, ui.Host.Verbosity.Indent);
        ui.Type("report indentation");
        Assert.True(ui.Press("enter"));
        ui.Expect("list Off");

        ui.Press("end");
        ui.Expect("Speech and tones");
        Assert.Equal(IndentReading.SpeechAndTones, ui.Shell.Speech.Indent);
        Assert.Equal(IndentReading.SpeechAndTones, ui.Host.Verbosity.Indent);
    }

    /// <summary>The restore mode is the same document and live
    /// verbosity - and its own editor closes under it: the pick
    /// applies on selection, so picking "Changes only" makes that very
    /// close a delta restore over an unchanged line, which is
    /// silence.</summary>
    [Fact]
    public void TheRestoreModeEditsTheDocumentAndItsOwnCloseObeysIt()
    {
        using var ui = Open();
        ui.Type("dialogs");
        ui.Input(InputKind.SpeakFocus);
        ui.Expect("list Returning from dialogs 1 of 1 filter dialogs");
        Assert.True(ui.Press("enter"));
        ui.Expect("list Full announcement");

        ui.Press("down");
        ui.Expect("Changes only");
        Assert.Equal(RestoreAnnouncement.Changes, ui.Shell.Speech.Restore);
        Assert.Equal(RestoreAnnouncement.Changes, ui.Host.Verbosity.Restore);

        ui.Press("escape");
        ui.ExpectNoSpeech();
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
        ui.Type("indexing log");
        Assert.True(ui.Press("enter"));

        // Newest first: the focused line is the refusal. The line
        // carries the entry's wall-clock timestamp, so an exact batch
        // is impossible.
        var line = Assert.Single(ui.Spoken());
        Assert.StartsWith("list ", line);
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
        ExpectLine(ui, "Dark mode: off 1 of N");

        // The flip is heard as the line it changed - the live getter
        // re-renders it under the cursor.
        Assert.True(ui.Press("enter")); // dispatch runs the posted activation
        Assert.True(state.Dark);
        ui.Expect("Dark mode: on");

        ui.Input(InputKind.SpeakFocus);
        ExpectLine(ui, "list Dark mode: on 1 of N filter theme");
    }

    /// <summary>A program reloads while the user is on one of its
    /// settings, under a filter: the cursor stays on the line, nothing
    /// is said, and the line now edits the new program's setting.</summary>
    [Fact]
    public void AReloadLeavesTheCursorOnItsLineAndBindsTheNewSetting()
    {
        var old = new FakeState();
        var declaring = Declaring(old);
        using var ui = Open(declaring);
        ui.Type("theme");
        ExpectLine(ui, "Dark mode: off 1 of N");

        var fresh = new FakeState();
        var at = ui.Shell.Definitions.ToList().IndexOf(declaring);
        ui.Shell.Unregister(declaring);
        ui.Shell.Register(Declaring(fresh), at);
        ui.Wait(400);
        ui.ExpectNoSpeech();

        Assert.True(ui.Press("enter"));
        ui.Expect("Dark mode: on");
        Assert.True(fresh.Dark);
        Assert.False(old.Dark);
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
        ui.Expect("edit blank");
        ui.Type(@"C:\Things");
        Assert.True(ui.Press("enter")); // the dialog primary, Save
        // The closing restore re-announces the list line; the doubled
        // value is this fixture's own setter announcing it (real
        // descriptors return null and let the line speak alone).
        ui.Expect(@"Library at C:\Things", @"list Library folder: C:\Things 1 of 1 filter library");

        Assert.Equal(@"C:\Things", state.Library);
        ui.Input(InputKind.SpeakFocus);
        ui.Expect(@"list Library folder: C:\Things 1 of 1 filter library");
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
        ui.Expect("list Editor, built in");

        Assert.True(ui.Press("down"));
        ui.Expect("Wick 1.2.0, installed");
        Assert.True(ui.Press("down"));
        ui.Expect("Did not load: stale 0.9.0: built for contract version 0");
    }

    [Fact]
    public void TheProgramsPageSaysWhenALoadedProgramWasBuilt()
    {
        var directory = Path.Combine(Path.GetTempPath(), "lightspeed-page-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var assembly = Path.Combine(directory, "Lightspeed.Wikipedia.dll");
            File.WriteAllText(assembly, "");
            File.SetLastWriteTime(assembly, new DateTime(2026, 9, 19, 14, 32, 0));
            var report = new ProgramReport();
            report.Add(new ProgramRecord("Wick", ProgramSource.Installed, "wikipedia", "1.2.0", directory));
            using var ui = Open(report);

            ui.Type("programs");
            Assert.True(ui.Press("enter"));
            ui.Expect("list Wick 1.2.0, installed, built 19 Sep 14:32");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>The "Sent to" line is a shell announcement with a
    /// switch of its own, found by what it says rather than by the
    /// speech switches' words.</summary>
    [Fact]
    public void TheSentToSwitchEditsTheSpeechDocument()
    {
        using var ui = Open();
        ui.Type("opened files go");
        ui.Expect("Announce where opened files go: on 1 of 1");
        Assert.True(ui.Shell.Speech.AnnounceSentTo);

        Assert.True(ui.Press("enter"));
        ui.Expect("Announce where opened files go: off");
        Assert.False(ui.Shell.Speech.AnnounceSentTo);
    }
}
