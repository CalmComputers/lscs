using Lightspeed.MyProgram;
using Srui;
using Xunit;

namespace MyProgram.Tests;

/// <summary>Tests assert what a reader hears. The harness spawns the
/// program under a headless shell; Spoken() returns the utterances
/// since the last call.</summary>
public sealed class MyProgramTests
{
    [Fact]
    public void SpawningSpeaksTheProgramAndItsFirstThing()
    {
        using var ui = new ShellTestUi(MyProgramProgram.Create());
        Assert.NotNull(ui.Shell.Spawn(MyProgramProgram.ProgramName));

        var spoken = ui.Spoken();
        Assert.Contains(spoken, s => s.Contains(MyProgramProgram.ProgramName));
        Assert.Contains(spoken, s => s.Contains("First thing"));
    }

    [Fact]
    public void ActivatingAThingAnnouncesIt()
    {
        using var ui = new ShellTestUi(MyProgramProgram.Create());
        ui.Shell.Spawn(MyProgramProgram.ProgramName);
        ui.Drain();

        // Focus lands on the list — the first focusable widget — so
        // Enter activates its first thing.
        Assert.True(ui.Input(InputKind.Activate));
        Assert.Contains(ui.Spoken(), s => s.Contains("First thing activated"));
    }
}
