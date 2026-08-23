using System.Text.Json;
using Lightspeed.Core;
using Lightspeed.Editor;
using Lightspeed.Home;
using Lightspeed.Wikipedia;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>
/// Reload: a program is updated and, once it has no instance open, the
/// new assembly takes the old one's place. The shell half (register)
/// is tested on a compiled-in dummy; the whole path - new assembly in,
/// old assembly out, deferral while an instance is open and the swap
/// when the last one closes - on the real Wikipedia and Editor
/// assemblies copied into a temp layout.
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

    private static ProgramDefinition Plain(string name) => new()
    {
        Name = name,
        Build = context => _ = new ListBox(context.App, name + " list", Array.Empty<string>()),
    };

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
    public void AnUpdateToAProgramWithNoInstanceOpenSwapsTheAssembly()
    {
        Place("wikipedia", "1.0.0", WikipediaAssembly, "Wick");
        var (ui, loader) = Open(HomeProgram.Create());
        using (ui)
        {
            ui.Shell.Spawn("Home");
            ui.Drain();
            var oldDefinition = ui.Shell.Definitions.Single(d => d.Name == WikipediaProgram.ProgramName);

            Place("wikipedia", "2.0.0", WikipediaAssembly, "Wick");
            var result = loader.Reload("wikipedia");

            Assert.Equal(ReloadOutcome.Updated, result.Outcome);
            Assert.Equal("Updated Wick to 2.0.0.", result.Message);
            Assert.Empty(ui.Shell.InstancesOf(WikipediaProgram.ProgramName));
            var newDefinition = ui.Shell.Definitions.Single(d => d.Name == WikipediaProgram.ProgramName);
            Assert.NotSame(oldDefinition, newDefinition);
            Assert.NotSame(
                oldDefinition.Build.Method.Module.Assembly, newDefinition.Build.Method.Module.Assembly);
            Assert.Equal(new Version(2, 0, 0), Assert.Single(loader.Loaded).Installed.Version);
            Assert.Equal("2.0.0", Assert.Single(_services.Programs.Programs, r => r.Key == "wikipedia").Version);
            // Nothing was opened or closed, so nothing was said.
            Assert.Empty(ui.Spoken());
            Assert.NotNull(ui.Shell.Spawn(WikipediaProgram.ProgramName));
        }
    }

    /// <summary>Any open instance defers the update - not only one
    /// with unsaved work. An updater closes nothing of the user's;
    /// the program is replaced when they close it.</summary>
    [Fact]
    public void AnOpenInstanceDefersTheUpdateUntilItCloses()
    {
        Place("wikipedia", "1.0.0", WikipediaAssembly, "Wick");
        var (ui, loader) = Open(HomeProgram.Create());
        using (ui)
        {
            ui.Shell.Spawn("Home");
            var running = ui.Shell.Spawn(WikipediaProgram.ProgramName)!;
            ui.Drain();
            var oldDefinition = ui.Shell.Definitions.Single(d => d.Name == WikipediaProgram.ProgramName);
            Place("wikipedia", "2.0.0", WikipediaAssembly, "Wick");

            var result = loader.Reload("wikipedia");
            Assert.Equal(ReloadOutcome.Deferred, result.Outcome);
            Assert.Equal("Wick will update when it is closed.", result.Message);
            Assert.False(running.IsClosed);
            Assert.Same(oldDefinition, ui.Shell.Definitions.Single(d => d.Name == WikipediaProgram.ProgramName));
            Assert.Equal(new Version(1, 0, 0), Assert.Single(loader.Loaded).Installed.Version);

            running.Close();
            var spoken = ui.Spoken();
            Assert.Equal(new Version(2, 0, 0), Assert.Single(loader.Loaded).Installed.Version);
            Assert.NotSame(oldDefinition, ui.Shell.Definitions.Single(d => d.Name == WikipediaProgram.ProgramName));
            Assert.Contains("Updated Wick to 2.0.0.", spoken);
            Assert.Empty(ui.Shell.InstancesOf(WikipediaProgram.ProgramName));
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
            ui.Drain();
            Assert.Equal("first", ui.Shell.Definitions.Single(d => d.Name == FixturePrograms.Name).Tagline);

            var second = Place("fixture", "1.0.0",
                EmittedPrograms.Emit(_dir, "Fixture", shape: EntryShape.Tagged, tag: "second"), "Fixture");
            Assert.Equal("1.0.0-2", Path.GetFileName(second));

            var result = loader.Reload("fixture");
            Assert.Equal(ReloadOutcome.Updated, result.Outcome);
            Assert.Equal("Updated Fixture to 1.0.0.", result.Message);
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
    public void ARefusedUpdateLeavesTheOldVersionLoaded()
    {
        Place("wikipedia", "1.0.0", WikipediaAssembly, "Wick");
        var (ui, loader) = Open(HomeProgram.Create());
        using (ui)
        {
            ui.Shell.Spawn("Home");
            var garbage = Path.Combine(_dir, "Lightspeed.Wikipedia.dll");
            File.WriteAllBytes(garbage, new byte[] { 1, 2, 3 });
            Place("wikipedia", "2.0.0", garbage, "Wick");

            var result = loader.Reload("wikipedia");
            Assert.Equal(ReloadOutcome.Refused, result.Outcome);
            Assert.StartsWith("Wick 2.0.0 did not load:", result.Message);
            Assert.Equal(new Version(1, 0, 0), Assert.Single(loader.Loaded).Installed.Version);
            // A second attempt says the same thing rather than tripping
            // over its own bookkeeping, and the old version still opens.
            Assert.Equal(ReloadOutcome.Refused, loader.Reload("wikipedia").Outcome);
            Assert.NotNull(ui.Shell.Spawn(WikipediaProgram.ProgramName));
        }
    }

    /// <summary>The deferred update waits for the program's last
    /// instance, not its first: with two open, closing one changes
    /// nothing.</summary>
    [Fact]
    public void ADeferredUpdateWaitsForTheLastInstance()
    {
        Place("editor", "1.0.0", EditorAssembly, "Editor");
        var (ui, loader) = Open(HomeProgram.Create());
        using (ui)
        {
            ui.Shell.Spawn("Home");
            var first = ui.Shell.Spawn("Editor")!;
            var editor = ui.Shell.Spawn("Editor")!;
            ui.Drain();
            Place("editor", "2.0.0", EditorAssembly, "Editor");

            var result = loader.Reload("editor");
            Assert.Equal(ReloadOutcome.Deferred, result.Outcome);
            Assert.Equal("Editor will update when it is closed.", result.Message);
            Assert.False(editor.IsClosed);
            Assert.Equal(new Version(1, 0, 0), Assert.Single(loader.Loaded).Installed.Version);

            first.Close();
            Assert.Equal(new Version(1, 0, 0), Assert.Single(loader.Loaded).Installed.Version);
            Assert.Empty(ui.Spoken());

            // The last one closes; the update applies on the spot and
            // is announced where the user now is.
            editor.Close();
            var spoken = ui.Spoken();
            Assert.Equal(new Version(2, 0, 0), Assert.Single(loader.Loaded).Installed.Version);
            Assert.Contains("Updated Editor to 2.0.0.", spoken);
            Assert.Empty(ui.Shell.InstancesOf("Editor"));
        }
    }

    // -- Through the dialog --

    /// <summary>A shell wired the way the entry point wires it, with
    /// the loader attached so an install applies at once.</summary>
    private (ShellTestUi Ui, ProgramLoader Loader) OpenWithDialog()
    {
        var (ui, loader) = Open(HomeProgram.Create());
        ui.Shell.PackageOpened = (hosted, path) => ProgramInstallDialog.Push(
            hosted.App, path, _root, TestSigning.Trust, _services.Programs);
        return (ui, loader);
    }

    private string Package(string version)
    {
        var path = Path.Combine(_dir, "wick-" + version + ProgramPackage.Extension);
        TestSigning.Pack(path, WikipediaAssembly, "wikipedia", version, "Wick");
        return path;
    }

    /// <summary>The dialog's first line was the name and version; the
    /// outcome says only what happened.</summary>
    [Fact]
    public void AnUpdateThroughTheDialogIsSpokenWithoutTheName()
    {
        Place("wikipedia", "1.0.0", WikipediaAssembly, "Wick");
        var (ui, loader) = OpenWithDialog();
        using (ui)
        {
            ui.Shell.Spawn("Home");
            ui.Drain();

            ui.Shell.OpenPath(Package("2.0.0"), isDirectory: false);
            ui.Drain();
            Assert.True(ui.Input(InputKind.Activate));
            Assert.Contains("Updated.", ui.Spoken());
            Assert.Equal(new Version(2, 0, 0), Assert.Single(loader.Loaded).Installed.Version);
        }
    }

    [Fact]
    public void ADeferredUpdateThroughTheDialogSaysItWillWait()
    {
        Place("wikipedia", "1.0.0", WikipediaAssembly, "Wick");
        var (ui, loader) = OpenWithDialog();
        using (ui)
        {
            ui.Shell.Spawn("Home");
            ui.Shell.Spawn(WikipediaProgram.ProgramName);
            ui.Shell.GoTo("Home");
            ui.Drain();

            ui.Shell.OpenPath(Package("2.0.0"), isDirectory: false);
            ui.Drain();
            Assert.True(ui.Input(InputKind.Activate));
            Assert.Contains("Installed; will update when it is closed.", ui.Spoken());
            Assert.Equal(new Version(1, 0, 0), Assert.Single(loader.Loaded).Installed.Version);
        }
    }

    /// <summary>Registration order is the router's tie-break, so an
    /// update must not move a program to the back of the list - the
    /// folder opener that won at launch would lose folders to the next
    /// claimant until a restart.</summary>
    [Fact]
    public void AReloadedProgramKeepsItsPlaceInTheRegistry()
    {
        Place("editor", "1.0.0", EditorAssembly, "Editor");
        Place("wikipedia", "1.0.0", WikipediaAssembly, "Wick");
        var (ui, loader) = Open(HomeProgram.Create());
        using (ui)
        {
            ui.Shell.Spawn("Home");
            ui.Drain();
            var before = ui.Shell.Definitions.Select(d => d.Name).ToList();
            Assert.Contains("Editor", before);
            Assert.Contains(WikipediaProgram.ProgramName, before);
            Place("editor", "2.0.0", EditorAssembly, "Editor");

            Assert.Equal(ReloadOutcome.Updated, loader.Reload("editor").Outcome);

            Assert.Equal(before, ui.Shell.Definitions.Select(d => d.Name).ToList());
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
