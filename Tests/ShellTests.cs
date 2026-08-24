using Lightspeed.Core;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

public sealed class ShellTests
{
    private static ProgramDefinition Simple(string name, Action<ProgramContext>? build = null,
        bool singleInstance = false, Capability[]? capabilities = null) => new()
    {
        Name = name,
        SingleInstance = singleInstance,
        Capabilities = capabilities ?? Array.Empty<Capability>(),
        Build = build ?? (context => _ = new ListBox(context.App, name + " list", Array.Empty<string>())),
    };

    [Fact]
    public void DuplicateSettingsKeysAreRefusedAtConstruction()
    {
        var first = new ProgramDefinition
            { Name = "A", SettingsKey = "notes", Build = _ => { } };
        var second = new ProgramDefinition
            { Name = "B", SettingsKey = "Notes", Build = _ => { } };
        Assert.Throws<ArgumentException>(() => new ShellTestUi(first, second));
    }

    // "audio" and "index" belong to the shared device and to
    // IndexSubscriptions; neither is declared by a program, so only
    // this list stops one quietly sharing the document.
    [Theory]
    [InlineData("recency")]
    [InlineData("learned")]
    [InlineData("routing")]
    [InlineData("bindings")]
    [InlineData("audio")]
    [InlineData("index")]
    public void ReservedSettingsKeysAreRefusedAtConstruction(string key)
    {
        var program = new ProgramDefinition
            { Name = "A", SettingsKey = key, Build = _ => { } };
        Assert.Throws<ArgumentException>(() => new ShellTestUi(program));
    }

    [Fact]
    public void SpawnBuildsActivatesAndAnnounces()
    {
        using var ui = new ShellTestUi(Simple("Editor"));
        var hosted = ui.Shell.Spawn("Editor")!;

        Assert.True(hosted.IsActive);
        Assert.Same(ui.Shell.DefinitionOf(hosted), ui.Shell.Definitions[0]);
        var spoken = ui.Spoken();
        Assert.Contains("Editor", spoken);
        Assert.Contains(spoken, s => s.Contains("Editor list"));
    }

    [Fact]
    public void SpawnUnknownProgramThrows()
    {
        using var ui = new ShellTestUi(Simple("Editor"));
        Assert.Throws<ArgumentException>(() => ui.Shell.Spawn("Nope"));
    }

    [Fact]
    public void EachSpawnOfAMultiInstanceProgramIsANewApp()
    {
        using var ui = new ShellTestUi(Simple("Editor"));
        var first = ui.Shell.Spawn("Editor")!;
        var second = ui.Shell.Spawn("Editor")!;

        Assert.NotSame(first, second);
        Assert.Equal(2, ui.Shell.InstancesOf("Editor").Count());
    }

    [Fact]
    public void SingleInstanceSpawnReactivatesAndDeliversTheArgument()
    {
        var received = new List<object>();
        var definition = Simple("Player", singleInstance: true);
        using var ui = new ShellTestUi(definition, Simple("Editor"));

        var first = ui.Shell.Spawn("Player")!;
        first.MessageReceived += received.Add;
        ui.Shell.Spawn("Editor");
        ui.Drain();

        var again = ui.Shell.Spawn("Player", argument: "some playlist")!;
        ui.Drain();

        Assert.Same(first, again);
        Assert.True(first.IsActive);
        Assert.Single(ui.Shell.InstancesOf("Player"));
        Assert.Equal(new object[] { "some playlist" }, received);
    }

    [Fact]
    public void ClosedInstancesLeaveTheRegistry()
    {
        using var ui = new ShellTestUi(Simple("Editor"));
        var hosted = ui.Shell.Spawn("Editor")!;
        hosted.Close();

        Assert.Empty(ui.Shell.InstancesOf("Editor"));
        Assert.Null(ui.Shell.DefinitionOf(hosted));
    }

    [Fact]
    public void OpenPathSpawnsTheClaimingProgramWithThePath()
    {
        object? argument = null;
        var definition = Simple("Editor",
            build: context => argument = context.Argument,
            capabilities: new Capability[] { new Capability.OpensFiles("txt") });
        using var ui = new ShellTestUi(definition);

        ui.Shell.OpenPath(@"C:\notes.txt", isDirectory: false);

        Assert.Equal(@"C:\notes.txt", argument);
        Assert.Single(ui.Shell.InstancesOf("Editor"));
        Assert.Equal(@"C:\notes.txt", ui.Shell.Recency.RecentPaths[0].Path);
    }

    [Fact]
    public void OpenPathLeavesRecencyToTheChooserWhenNothingClaimsThePath()
    {
        using var ui = new ShellTestUi(Simple("Editor"));
        string? offered = null;
        ui.Shell.OpenWithChooser = (path, _) => offered = path;

        Assert.False(ui.Shell.OpenPath(@"C:\mystery.xyz", isDirectory: false));

        Assert.Equal(@"C:\mystery.xyz", offered);
        Assert.Empty(ui.Shell.Recency.RecentPaths);
    }

    [Fact]
    public void OpenPathAnnouncesFocusButNotTheProgramName()
    {
        var definition = Simple("Editor",
            capabilities: new Capability[] { new Capability.OpensFiles("txt") });
        using var ui = new ShellTestUi(definition);

        ui.Shell.OpenPath(@"C:\notes.txt", isDirectory: false);

        var spoken = ui.Spoken();
        Assert.DoesNotContain("Editor", spoken);
        Assert.Contains(spoken, s => s.Contains("Editor list"));
    }

    [Fact]
    public void OpenPathRoutesExternalOverridesThroughTheOpener()
    {
        using var ui = new ShellTestUi(Simple("Editor"));
        ui.Shell.Router.SetOverride("pdf",
            new SavedOpener { Kind = OpenerKind.External, Exe = @"C:\reader.exe" });

        ui.Shell.OpenPath(@"C:\doc.pdf", isDirectory: false);

        Assert.Equal(new[] { @"exe:C:\reader.exe:C:\doc.pdf" }, ui.Opener.Calls);
    }

    [Fact]
    public void OpenPathRunsExecutables()
    {
        using var ui = new ShellTestUi(Simple("Editor"));
        ui.Shell.OpenPath(@"C:\tools\thing.exe", isDirectory: false);

        Assert.Equal(new[] { @"default:C:\tools\thing.exe" }, ui.Opener.Calls);
    }

    [Fact]
    public void OpenPathAnnouncesWhenNothingClaimsThePath()
    {
        using var ui = new ShellTestUi(Simple("Editor"));
        ui.Shell.Spawn("Editor");
        ui.Drain();

        ui.Shell.OpenPath(@"C:\data.xyz", isDirectory: false);

        Assert.Contains("No program can open data.xyz", ui.Spoken());
        Assert.Empty(ui.Opener.Calls);
    }

    [Fact]
    public void CloseComboClosesTheActiveApp()
    {
        using var ui = new ShellTestUi(Simple("Home"), Simple("Editor"));
        var home = ui.Shell.Spawn("Home")!;
        var editor = ui.Shell.Spawn("Editor")!;
        ui.Drain();

        Assert.True(ui.Combo(KeyCombo.WithCtrl(Key.Char('w'))));
        ui.Tick();

        Assert.True(editor.IsClosed);
        Assert.True(home.IsActive);
    }

    [Fact]
    public void CloseComboRefusesANonClosableProgramAloud()
    {
        var home = new ProgramDefinition
        {
            Name = "Home",
            Closable = false,
            Build = context => _ = new ListBox(context.App, "Programs", Array.Empty<string>()),
        };
        using var ui = new ShellTestUi(home);
        var hosted = ui.Shell.Spawn("Home")!;
        ui.Drain();

        Assert.True(ui.Combo(KeyCombo.WithCtrl(Key.Char('w'))));
        ui.Tick();

        Assert.False(hosted.IsClosed);
        Assert.Contains("Home cannot be closed", ui.Spoken());
    }

    [Fact]
    public void HomeComboJumpsHome()
    {
        using var ui = new ShellTestUi(Simple("Home", singleInstance: true), Simple("Editor"));
        ui.Shell.HomeProgram = "Home";
        var home = ui.Shell.Spawn("Home")!;
        ui.Shell.Spawn("Editor");
        ui.Drain();

        Assert.True(ui.Combo(KeyCombo.CtrlShift(Key.Char('h'))));

        Assert.True(home.IsActive);
        Assert.Single(ui.Shell.InstancesOf("Home"));
    }

    [Fact]
    public void CtrlTabSkipsHome()
    {
        using var ui = new ShellTestUi(
            Simple("Home", singleInstance: true), Simple("Editor"), Simple("Player"));
        ui.Shell.HomeProgram = "Home";
        ui.Shell.Spawn("Home");
        var editor = ui.Shell.Spawn("Editor")!;
        var player = ui.Shell.Spawn("Player")!;
        ui.Drain();

        // Player is active; the cycle runs Editor, then back to
        // Player, never landing on Home.
        Assert.True(ui.Combo(KeyCombo.WithCtrl(Key.Tab)));
        Assert.True(editor.IsActive);
        Assert.True(ui.Combo(KeyCombo.WithCtrl(Key.Tab)));
        Assert.True(player.IsActive);

        // From Home itself, the cycle leaves for the programs.
        Assert.True(ui.Combo(KeyCombo.CtrlShift(Key.Char('h'))));
        Assert.True(ui.Combo(KeyCombo.WithCtrl(Key.Tab)));
        Assert.True(editor.IsActive);
    }

    [Fact]
    public void CtrlTabInHomeAloneIsSilent()
    {
        using var ui = new ShellTestUi(Simple("Home", singleInstance: true));
        ui.Shell.HomeProgram = "Home";
        var home = ui.Shell.Spawn("Home")!;
        ui.Drain();

        // Consumed, but with no program open there is nowhere to go:
        // nothing is spoken and Home stays active.
        Assert.True(ui.Combo(KeyCombo.WithCtrl(Key.Tab)));
        Assert.True(ui.Combo(KeyCombo.CtrlShift(Key.Tab)));
        Assert.Empty(ui.Spoken());
        Assert.True(home.IsActive);
    }

    [Fact]
    public void AProgramWhoseFactoryThrowsIsRefusedAndTheShellSurvives()
    {
        using var ui = new ShellTestUi(
            Simple("Home"),
            Simple("Bad", build: _ => throw new InvalidOperationException("no disk")));
        ui.Shell.Spawn("Home");
        ui.Drain();

        Assert.Null(ui.Shell.Spawn("Bad"));

        // Nothing half-registered for the palette, Go Here, or the task
        // list to find, and the user is told where they still are.
        Assert.Empty(ui.Shell.InstancesOf("Bad"));
        Assert.Contains(ui.Spoken(), s => s.Contains("Bad failed to start"));
        Assert.True(ui.Shell.InstancesOf("Home").Single().IsActive);
    }

    [Fact]
    public void AFailedSpawnLeavesTheHostWithoutTheApp()
    {
        using var ui = new ShellTestUi(
            Simple("Bad", build: _ => throw new InvalidOperationException("no disk")));

        Assert.Null(ui.Shell.Spawn("Bad"));
        Assert.DoesNotContain(ui.Host.Apps, hosted => !hosted.IsClosed);
    }

    private static ProgramDefinition Thrower(string name) => Simple(name, build: context =>
    {
        var button = new Button(context.App, "Go");
        button.Activated += () => throw new InvalidOperationException("kaboom");
    });

    /// <summary>A running program's handler throws: the instance
    /// closes, the user lands on Home, and the error is in a message
    /// box there to read. Nothing unwinds through the host.</summary>
    [Fact]
    public void AHandlerThatThrowsClosesTheInstanceAndShowsTheError()
    {
        using var ui = new ShellTestUi(Simple("Home"), Thrower("Boom"));
        ui.Shell.HomeProgram = "Home";
        ui.Shell.Spawn("Home");
        var boom = ui.Shell.Spawn("Boom")!;
        ui.Drain();

        Assert.True(ui.Input(InputKind.Activate));
        // The box opens on Home after this pass drained Home, so its
        // announcement is heard on the next drain.
        var spoken = ui.Spoken();
        spoken.AddRange(ui.Spoken());
        Assert.True(boom.IsClosed);
        Assert.Empty(ui.Shell.InstancesOf("Boom"));
        Assert.True(ui.Shell.InstancesOf("Home").Single().IsActive);
        Assert.Contains(spoken, s => s.Contains("Boom closed: InvalidOperationException: kaboom"));
    }

    [Fact]
    public void AHandlerThatThrowsInHomeKeepsHomeAndShowsTheError()
    {
        using var ui = new ShellTestUi(Thrower("Home"));
        ui.Shell.HomeProgram = "Home";
        var home = ui.Shell.Spawn("Home")!;
        ui.Drain();

        Assert.True(ui.Input(InputKind.Activate));
        // The box opens on Home after this pass drained Home, so its
        // announcement is heard on the next drain.
        var spoken = ui.Spoken();
        spoken.AddRange(ui.Spoken());
        Assert.False(home.IsClosed);
        Assert.True(home.IsActive);
        Assert.Contains(spoken, s => s.Contains("Home failed: InvalidOperationException: kaboom"));
    }

    [Fact]
    public void WarningsRaisedBeforeAnyAppExistsAreHeldUntilOneDoes()
    {
        using var ui = new ShellTestUi(Simple("Home"));
        // No app yet, so this has nowhere to land.
        ui.Shell.Announce("The audio settings file was corrupt.");
        Assert.Empty(ui.Spoken());

        ui.Shell.Spawn("Home");

        Assert.Contains("The audio settings file was corrupt.", ui.Spoken());
    }

    [Fact]
    public void SaveStatePersistsRecencyAndOverridesAcrossShells()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lightspeed-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var host = MultiAppHost.Headless())
            {
                var shell = new Shell(host, new[] { Simple("Editor") },
                    new SettingsService(new SettingsStore(dir)), new FakeOpener());
                shell.Recency.Touch(@"C:\a.txt", false);
                shell.Router.SetOverride("txt",
                    new SavedOpener { Kind = OpenerKind.Executable });
                shell.SaveState();
            }

            using var freshHost = MultiAppHost.Headless();
            var fresh = new Shell(freshHost, new[] { Simple("Editor") },
                new SettingsService(new SettingsStore(dir)), new FakeOpener());
            Assert.Equal(@"C:\a.txt", fresh.Recency.RecentPaths[0].Path);
            Assert.Equal(OpenerKind.Executable, fresh.Router.OverrideFor("txt")!.Kind);
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }
}
