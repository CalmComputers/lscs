using System.Text.Json;
using Lightspeed.Core;
using Lightspeed.Editor;
using Lightspeed.Home;
using Lightspeed.Wikipedia;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>
/// Reload: a program is updated, its instances restart, and they come
/// back with their state. The shell half (capture, restore, register)
/// is tested on compiled-in dummies; the whole path - new assembly in,
/// old assembly out, instances respawned, deferral until the last
/// instance closes - on the real Wikipedia and Editor assemblies
/// copied into a temp layout.
/// </summary>
public sealed class ReloadTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "lightspeed-tests-" + Guid.NewGuid().ToString("N"));

    private readonly string _root;
    private readonly FileIndexService _index = new();
    private readonly ProgramServices _services;

    public ReloadTests()
    {
        _root = Path.Combine(_dir, "programs");
        Directory.CreateDirectory(_root);
        _index.Start();
        var settings = new SettingsService(new SettingsStore(Path.Combine(_dir, "settings")));
        _services = new ProgramServices
        {
            Index = _index,
            Subscriptions = new IndexSubscriptions(_index, settings),
            IndexLog = new IndexLog(_dir),
            Settings = settings,
            ProgramsRoot = _root,
            Trust = TestSigning.Trust,
        };
    }

    public void Dispose()
    {
        _index.Dispose();
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private string Place(string key, string version, string assemblyPath, string name) =>
        TestSigning.Place(_root, key, version, assemblyPath, name);

    private static string WikipediaAssembly => typeof(WikipediaEntry).Assembly.Location;
    private static string EditorAssembly => typeof(EditorEntry).Assembly.Location;

    // -- The shell half --

    /// <summary>A program whose instances resume as their argument
    /// with a mark appended, or decline when the argument says so.</summary>
    private static ProgramDefinition Resumable(string name) => new()
    {
        Name = name,
        Build = context =>
        {
            _ = new ListBox(context.App, name + " list", Array.Empty<string>());
            context.Resume = () => context.Argument == "dirty" ? null : context.Argument + "!";
        },
    };

    private static ProgramDefinition Plain(string name) => new()
    {
        Name = name,
        Build = context => _ = new ListBox(context.App, name + " list", Array.Empty<string>()),
    };

    [Fact]
    public void CaptureFollowsHostOrderAndMarksTheActiveInstance()
    {
        using var ui = new ShellTestUi(Plain("Home"), Resumable("Notes"), Plain("Other"));
        ui.Shell.Spawn("Home");
        var first = ui.Shell.Spawn("Notes", "a")!;
        ui.Shell.Spawn("Other");
        ui.Shell.Spawn("Notes", "b");
        ui.Host.Activate(first);
        ui.Drain();

        var notes = ui.Shell.Definitions.Single(d => d.Name == "Notes");
        var points = ui.Shell.CaptureResume(new[] { notes })!;
        Assert.Equal(
            new[] { new Shell.ResumePoint("Notes", "a!", true), new Shell.ResumePoint("Notes", "b!", false) },
            points);
    }

    [Fact]
    public void AnInstanceWithoutAResumeHookComesBackWithItsArgument()
    {
        using var ui = new ShellTestUi(Plain("Home"), Plain("Other"));
        ui.Shell.Spawn("Home");
        ui.Shell.Spawn("Other", "x");
        ui.Shell.Spawn("Other");
        var other = ui.Shell.Definitions.Single(d => d.Name == "Other");

        var points = ui.Shell.CaptureResume(new[] { other })!;
        Assert.Equal(new[] { "x", "" }, points.Select(p => p.Argument));
    }

    [Fact]
    public void OneInstanceThatDeclinesDefersTheWholeCapture()
    {
        using var ui = new ShellTestUi(Plain("Home"), Resumable("Notes"));
        ui.Shell.Spawn("Home");
        ui.Shell.Spawn("Notes", "a");
        ui.Shell.Spawn("Notes", "dirty");
        var notes = ui.Shell.Definitions.Single(d => d.Name == "Notes");

        Assert.Null(ui.Shell.CaptureResume(new[] { notes }));
    }

    [Fact]
    public void RestoreRespawnsInOrderAndReturnsTheUserToTheirInstance()
    {
        using var ui = new ShellTestUi(Plain("Home"), Resumable("Notes"));
        var home = ui.Shell.Spawn("Home")!;
        ui.Shell.Spawn("Notes", "a");
        var second = ui.Shell.Spawn("Notes", "b")!;
        ui.Host.Activate(second);
        ui.Drain();
        var notes = ui.Shell.Definitions.Single(d => d.Name == "Notes");
        var points = ui.Shell.CaptureResume(new[] { notes })!;

        // Out with the old generation, in with a new one of the same
        // name, then the instances come back.
        Assert.True(ui.Shell.Unregister(notes));
        ui.Drain();
        ui.Shell.Register(Resumable("Notes"));
        ui.Shell.Restore(points);
        var spoken = ui.Spoken();

        var instances = ui.Shell.InstancesOf("Notes").ToList();
        Assert.Equal(2, instances.Count);
        Assert.Equal(new[] { home, instances[0], instances[1] }, ui.Host.Apps);
        Assert.True(instances[1].IsActive);
        // One switch announcement, for the instance the user was in;
        // the silent spawn before it said nothing.
        Assert.Equal(1, spoken.Count(s => s == "Notes"));
    }

    [Fact]
    public void RestoreLeavesTheUserWhereTheyWereWhenTheyWereElsewhere()
    {
        using var ui = new ShellTestUi(Plain("Home"), Resumable("Notes"));
        var home = ui.Shell.Spawn("Home")!;
        ui.Shell.Spawn("Notes", "a");
        ui.Host.Activate(home);
        ui.Drain();
        var notes = ui.Shell.Definitions.Single(d => d.Name == "Notes");
        var points = ui.Shell.CaptureResume(new[] { notes })!;

        ui.Shell.Unregister(notes);
        ui.Shell.Register(Resumable("Notes"));
        ui.Shell.Restore(points);

        Assert.True(home.IsActive);
        Assert.Empty(ui.Spoken());
    }

    [Fact]
    public void RegisterAddsAProgramTheShellCanSpawnAndJumpTo()
    {
        using var ui = new ShellTestUi(Plain("Home"));
        ui.Shell.Spawn("Home");
        var seen = ui.Shell.DefinitionsVersion;

        ui.Shell.Register(Plain("Late"));
        Assert.NotEqual(seen, ui.Shell.DefinitionsVersion);
        Assert.NotNull(ui.Shell.GoHereFor("Late"));
        Assert.NotNull(ui.Shell.GoTo("Late"));
        Assert.Throws<ArgumentException>(() => ui.Shell.Register(Plain("Late")));
    }

    // -- The whole path --

    private (ShellTestUi Ui, ProgramLoader Loader) Open(params ProgramDefinition[] builtIn)
    {
        var loader = new ProgramLoader(_services);
        loader.AddBuiltIn(builtIn);
        var definitions = builtIn.Concat(loader.LoadAll(new[] { new ProgramRoot(_root, Signed: true) }).SelectMany(p => p.Definitions));
        var ui = new ShellTestUi(definitions.ToArray());
        loader.Attach(ui.Shell);
        return (ui, loader);
    }

    [Fact]
    public void AnUpdateSwapsTheAssemblyAndRestartsTheInstance()
    {
        Place("wikipedia", "1.0.0", WikipediaAssembly, "Wick");
        var (ui, loader) = Open(HomeProgram.Create());
        using (ui)
        {
            ui.Shell.Spawn("Home");
            var before = ui.Shell.Spawn(WikipediaProgram.ProgramName)!;
            ui.Drain();
            var oldDefinition = ui.Shell.Definitions.Single(d => d.Name == WikipediaProgram.ProgramName);

            Place("wikipedia", "2.0.0", WikipediaAssembly, "Wick");
            var result = loader.Reload("wikipedia");
            var spoken = ui.Spoken();

            Assert.Equal(ReloadOutcome.Updated, result.Outcome);
            Assert.Equal("Updated Wick to 2.0.0.", result.Message);
            Assert.True(before.IsClosed);
            var after = Assert.Single(ui.Shell.InstancesOf(WikipediaProgram.ProgramName));
            Assert.True(after.IsActive);
            var newDefinition = ui.Shell.Definitions.Single(d => d.Name == WikipediaProgram.ProgramName);
            Assert.NotSame(oldDefinition, newDefinition);
            Assert.NotSame(
                oldDefinition.Build.Method.Module.Assembly, newDefinition.Build.Method.Module.Assembly);
            Assert.Equal(new Version(2, 0, 0), Assert.Single(loader.Loaded).Installed.Version);
            Assert.Equal("2.0.0", Assert.Single(_services.Programs.Programs, r => r.Key == "wikipedia").Version);
            // The user hears the switch back into Wick, once.
            Assert.Equal(1, spoken.Count(s => s == WikipediaProgram.ProgramName));
        }
    }

    [Fact]
    public void AnUpdateToAProgramNotRunningJustStartsIt()
    {
        var (ui, loader) = Open(HomeProgram.Create());
        using (ui)
        {
            ui.Shell.Spawn("Home");
            Place("wikipedia", "1.0.0", WikipediaAssembly, "Wick");

            var result = loader.Reload("wikipedia");
            Assert.Equal(ReloadOutcome.Started, result.Outcome);
            Assert.Contains(ui.Shell.Definitions, d => d.Name == WikipediaProgram.ProgramName);
            Assert.Empty(ui.Shell.InstancesOf(WikipediaProgram.ProgramName));
            Assert.NotNull(ui.Shell.Spawn(WikipediaProgram.ProgramName));
        }
    }

    /// <summary>A dev build reinstalled without a version bump: the
    /// same version, different bits, and the program must answer with
    /// the new bits. Two emitted assemblies that differ only by a tag,
    /// because two contexts loading the same file would each have an
    /// <c>Assembly</c> of their own and prove nothing - the runtime
    /// hands a second load from a path it already holds the old image,
    /// which is what the next generation's directory exists to
    /// avoid.</summary>
    [Fact]
    public void TheSameVersionWithDifferentBitsReloadsAndRunsTheNewBits()
    {
        Place("fixture", "1.0.0",
            EmittedPrograms.Emit(_dir, "Fixture", shape: EntryShape.Tagged, tag: "first"), "Fixture");
        var (ui, loader) = Open(HomeProgram.Create());
        using (ui)
        {
            ui.Shell.Spawn("Home");
            var before = ui.Shell.Spawn(FixturePrograms.Name)!;
            ui.Drain();
            Assert.Equal("first", ui.Shell.Definitions.Single(d => d.Name == FixturePrograms.Name).Tagline);

            var second = Place("fixture", "1.0.0",
                EmittedPrograms.Emit(_dir, "Fixture", shape: EntryShape.Tagged, tag: "second"), "Fixture");
            Assert.Equal("1.0.0-2", Path.GetFileName(second));

            var result = loader.Reload("fixture");
            Assert.Equal(ReloadOutcome.Updated, result.Outcome);
            Assert.Equal("Updated Fixture to 1.0.0.", result.Message);
            Assert.True(before.IsClosed);
            var after = Assert.Single(ui.Shell.InstancesOf(FixturePrograms.Name));
            Assert.True(after.IsActive);
            Assert.Equal("second", ui.Shell.Definitions.Single(d => d.Name == FixturePrograms.Name).Tagline);
            var running = Assert.Single(loader.Loaded).Installed;
            Assert.Equal(second, running.Directory);
            Assert.Equal(2, running.Generation);
            // Same bits again: nothing to do, and said as what it is.
            Assert.Equal(ReloadOutcome.UpToDate, loader.Reload("fixture").Outcome);
            Assert.Equal("Fixture 1.0.0 is already installed.", loader.Reload("fixture").Message);
        }
    }

    [Fact]
    public void TheSameVersionWithTheSameBitsIsLeftAlone()
    {
        Place("wikipedia", "1.0.0", WikipediaAssembly, "Wick");
        var (ui, loader) = Open(HomeProgram.Create());
        using (ui)
        {
            ui.Shell.Spawn("Home");
            var running = ui.Shell.Spawn(WikipediaProgram.ProgramName)!;
            // The same package again: same table, so nothing to do,
            // and the instance is not disturbed.
            Place("wikipedia", "1.0.0", WikipediaAssembly, "Wick");

            Assert.Equal(ReloadOutcome.UpToDate, loader.Reload("wikipedia").Outcome);
            Assert.False(running.IsClosed);
        }
    }

    [Fact]
    public void TheRunningVersionIsLeftAloneWhenNothingNewerIsInstalled()
    {
        Place("wikipedia", "1.0.0", WikipediaAssembly, "Wick");
        var (ui, loader) = Open(HomeProgram.Create());
        using (ui)
        {
            Assert.Equal(ReloadOutcome.UpToDate, loader.Reload("wikipedia").Outcome);
            Assert.Equal(ReloadOutcome.NotInstalled, loader.Reload("nothing").Outcome);
        }
    }

    [Fact]
    public void ARefusedUpdateLeavesTheOldVersionRunning()
    {
        Place("wikipedia", "1.0.0", WikipediaAssembly, "Wick");
        var (ui, loader) = Open(HomeProgram.Create());
        using (ui)
        {
            ui.Shell.Spawn("Home");
            var running = ui.Shell.Spawn(WikipediaProgram.ProgramName)!;
            var garbage = Path.Combine(_dir, "Lightspeed.Wikipedia.dll");
            File.WriteAllBytes(garbage, new byte[] { 1, 2, 3 });
            Place("wikipedia", "2.0.0", garbage, "Wick");

            var result = loader.Reload("wikipedia");
            Assert.Equal(ReloadOutcome.Refused, result.Outcome);
            Assert.StartsWith("Wick 2.0.0 did not load:", result.Message);
            Assert.False(running.IsClosed);
            Assert.Equal(new Version(1, 0, 0), Assert.Single(loader.Loaded).Installed.Version);
            // A second attempt says the same thing rather than tripping
            // over its own bookkeeping.
            Assert.Equal(ReloadOutcome.Refused, loader.Reload("wikipedia").Outcome);
        }
    }

    [Fact]
    public void AnEditorWithUnsavedWorkDefersTheUpdateUntilItCloses()
    {
        Place("editor", "1.0.0", EditorAssembly, "Editor");
        var (ui, loader) = Open(HomeProgram.Create());
        using (ui)
        {
            ui.Shell.Spawn("Home");
            var editor = ui.Shell.Spawn("Editor")!;
            ui.Drain();
            // Typing dirties the document; a dirty editor cannot be
            // restored without loss.
            Assert.True(ui.Host.HandleInput(InputEvent.TypeChar('x')));
            ui.Drain();
            Place("editor", "2.0.0", EditorAssembly, "Editor");

            var result = loader.Reload("editor");
            Assert.Equal(ReloadOutcome.Deferred, result.Outcome);
            Assert.Equal("Editor will update when it is closed.", result.Message);
            Assert.False(editor.IsClosed);
            Assert.Equal(new Version(1, 0, 0), Assert.Single(loader.Loaded).Installed.Version);

            // The user closes it (the harness bypasses the save guard);
            // the update applies on the spot and is announced where
            // the user now is.
            editor.Close();
            var spoken = ui.Spoken();
            Assert.Equal(new Version(2, 0, 0), Assert.Single(loader.Loaded).Installed.Version);
            Assert.Contains("Updated Editor to 2.0.0.", spoken);
            Assert.Empty(ui.Shell.InstancesOf("Editor"));
        }
    }

    [Theory]
    [InlineData("Wikipedia:Cat", WikiSite.Wikipedia, "Cat")]
    [InlineData("wiktionary:dog:fish", WikiSite.Wiktionary, "dog:fish")]
    public void APageReferenceRoundTripsAsAString(string text, WikiSite site, string title)
    {
        var page = WikiPageRef.TryParse(text)!;
        Assert.Equal(new WikiPageRef(site, title), page);
        Assert.Equal(page, WikiPageRef.TryParse(page.Format()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Cat")]
    [InlineData("Mars:Cat")]
    [InlineData("Wikipedia:")]
    public void AMalformedPageReferenceIsNotOne(string? text) =>
        Assert.Null(WikiPageRef.TryParse(text));
}
