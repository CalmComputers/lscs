using Lightspeed.Core;
using Lightspeed.Home;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

public sealed class HomeProgramTests
{
    private static ProgramDefinition Dummy(string name) => new()
    {
        Name = name,
        Build = context => _ = new ListBox(context.App, name + " list", Array.Empty<string>()),
    };

    private static ShellTestUi HomeWith(params ProgramDefinition[] others)
    {
        var definitions = new List<ProgramDefinition> { HomeProgram.Definition };
        definitions.AddRange(others);
        return new ShellTestUi(definitions.ToArray());
    }

    [Fact]
    public void HomeFocusLandsOnThePrograms()
    {
        using var ui = HomeWith(Dummy("Editor"), Dummy("Player"));
        ui.Shell.Spawn("Home");

        Assert.Contains(ui.Spoken(), s => s.Contains("Programs") && s.Contains("Editor"));
    }

    [Fact]
    public void HomeItselfIsNotListedAsAProgram()
    {
        using var ui = HomeWith(Dummy("Editor"));
        ui.Shell.Spawn("Home");
        ui.Drain();

        // One program in the list: "1 of 1" in the numbered rendering.
        Assert.True(ui.Input(InputKind.SpeakFocus));
        Assert.Contains(ui.Spoken(), s => s.Contains("Editor") && s.Contains("1 of 1"));
    }

    [Fact]
    public void EnterOnAProgramSpawnsIt()
    {
        using var ui = HomeWith(Dummy("Editor"));
        ui.Shell.Spawn("Home");
        ui.Drain();

        Assert.True(ui.Input(InputKind.Activate));
        ui.Drain();

        Assert.Single(ui.Shell.InstancesOf("Editor"));
        Assert.True(ui.Shell.InstancesOf("Editor").Single().IsActive);
    }

    [Fact]
    public void TaskListTracksOpenAppsAndSwitches()
    {
        using var ui = HomeWith(Dummy("Editor"));
        var home = ui.Shell.Spawn("Home");
        var editor = ui.Shell.Spawn("Editor");
        ui.Host.Activate(home);
        ui.Drain();

        // Tab from Programs to Tasks; the editor instance is item 1 of 1.
        Assert.True(ui.Input(InputKind.NavigateNext));
        Assert.Contains(ui.Spoken(), s => s.Contains("Tasks") && s.Contains("Editor"));

        Assert.True(ui.Input(InputKind.Activate));
        ui.Drain();
        Assert.True(editor.IsActive);
    }

    [Fact]
    public void ClosedTasksLeaveTheList()
    {
        using var ui = HomeWith(Dummy("Editor"));
        var home = ui.Shell.Spawn("Home");
        var editor = ui.Shell.Spawn("Editor");
        editor.Close();
        ui.Host.Activate(home);
        ui.Drain();

        Assert.True(ui.Input(InputKind.NavigateNext));
        Assert.Contains(ui.Spoken(), s => s.Contains("Tasks") && s.Contains("empty"));
    }
}
