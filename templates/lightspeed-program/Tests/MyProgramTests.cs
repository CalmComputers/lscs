using Lightspeed.MyProgram;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>Tests assert what a reader hears. The harness spawns the
/// program under a headless shell; every key press, and Spawn itself,
/// is a step, and Expect asserts exactly what that step spoke. Two
/// tests are worth writing for every screen: the walk (the focus
/// sequence, where duplication shows up as repeated words in adjacent
/// utterances) and the action (each operation speaks once, leading
/// with the outcome).</summary>
public sealed class MyProgramTests
{
    /// <summary>The program under test, spawned: the same definition
    /// the shell would load, under a headless shell.</summary>
    private static ShellTestUi Start(string? argument = null)
    {
        var ui = new ShellTestUi(MyProgramProgram.Create());
        ui.Spawn(MyProgramProgram.ProgramName, argument);
        return ui;
    }

    [Fact]
    public void SpawningSpeaksTheProgramThenItsFocusedThing()
    {
        using var ui = Start();
        ui.Expect("MyProgram", "Opened once Things list First thing");
    }

    [Fact]
    public void ActivatingAThingAnnouncesIt()
    {
        using var ui = Start();
        ui.Press("down");             // its speech goes unasserted, so it is ignored
        ui.Press("enter");
        ui.Expect("Second thing activated");
    }

    [Fact]
    public void TheArgumentIsTheContext()
    {
        using var ui = Start(@"c:\notes.txt");
        ui.Expect("MyProgram", @"Opened with c:\notes.txt Things list First thing");
    }

    [Fact]
    public void TheRecordedExchangeStillHolds()
    {
        using var ui = Start();
        ui.RunScenario(Path.Combine("scenarios", "myprogram.srs"));
    }
}
