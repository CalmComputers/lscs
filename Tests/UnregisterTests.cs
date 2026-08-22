using Lightspeed.Core;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>Dropping a registration: the shell's half of teardown,
/// exercised on a compiled-in program so it is tested on its own terms
/// before any assembly depends on it.</summary>
public sealed class UnregisterTests
{
    private static ProgramDefinition Dummy(string name) => new()
    {
        Name = name,
        Build = context => _ = new ListBox(context.App, name + " list", Array.Empty<string>()),
    };

    /// <summary>A program with a settings document (the index's
    /// document type stands in - any source-generated type will do),
    /// a Go Here, and a background tick.</summary>
    private static ProgramDefinition Notes(Action? tick = null) => new()
    {
        Name = "Notes",
        SettingsKey = "notes",
        Capabilities = tick is null
            ? Array.Empty<Capability>()
            : new Capability[] { new Capability.Ticks(_ => tick()) },
        Build = context =>
        {
            var document = context.Settings(IndexJsonContext.Default.IndexSettings);
            document.Folders.Add(@"C:\from-notes");
            _ = new ListBox(context.App, "Notes list", Array.Empty<string>());
        },
    };

    [Fact]
    public void UnregisterClosesInstancesAndForgetsTheProgram()
    {
        using var ui = new ShellTestUi(Dummy("Home"), Notes());
        ui.Shell.Spawn("Home");
        var first = ui.Shell.Spawn("Notes")!;
        var second = ui.Shell.Spawn("Notes")!;
        ui.Drain();
        var definition = ui.Shell.Definitions.Single(d => d.Name == "Notes");

        Assert.True(ui.Shell.Unregister(definition));
        Assert.True(first.IsClosed);
        Assert.True(second.IsClosed);
        Assert.DoesNotContain(ui.Shell.Definitions, d => d.Name == "Notes");
        Assert.Empty(ui.Shell.InstancesOf("Notes"));
        Assert.Null(ui.Shell.GoHereFor("Notes"));
        Assert.Throws<ArgumentException>(() => ui.Shell.GoTo("Notes"));
        Assert.False(ui.Shell.Unregister(definition));
    }

    [Fact]
    public void UnregisterEvictsTheSettingsDocumentAfterSavingIt()
    {
        using var ui = new ShellTestUi(Dummy("Home"), Notes());
        ui.Shell.Spawn("Home");
        ui.Shell.Spawn("Notes");
        ui.Drain();
        Assert.True(ui.Shell.Settings.IsCached("notes"));

        ui.Shell.Unregister(ui.Shell.Definitions.Single(d => d.Name == "Notes"));
        Assert.False(ui.Shell.Settings.IsCached("notes"));
        // Evicted after a flush: a fresh load sees what the instance wrote.
        var reloaded = ui.Shell.Settings.Get("notes", IndexJsonContext.Default.IndexSettings);
        Assert.Contains(@"C:\from-notes", reloaded.Folders);
    }

    [Fact]
    public void UnregisterStopsTheProgramsTick()
    {
        var ticks = 0;
        using var ui = new ShellTestUi(Dummy("Home"), Notes(() => ticks++));
        ui.Tick();
        Assert.Equal(1, ticks);

        ui.Shell.Unregister(ui.Shell.Definitions.Single(d => d.Name == "Notes"));
        ui.Tick();
        ui.Tick();
        Assert.Equal(1, ticks);
    }

    [Fact]
    public void UnregisterAdvancesTheRegistryVersion()
    {
        using var ui = new ShellTestUi(Dummy("Home"), Dummy("Other"));
        var seen = ui.Shell.DefinitionsVersion;
        ui.Shell.Unregister(ui.Shell.Definitions.Single(d => d.Name == "Other"));
        Assert.NotEqual(seen, ui.Shell.DefinitionsVersion);
    }
}
