using Lightspeed.Core;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>A program's background tick (<see cref="Capability.Ticks"/>):
/// runs once per host iteration with the shell in hand, needs no
/// instance, and is cut off - announced, not fatal - the first time
/// it throws.</summary>
public sealed class ProgramTickTests
{
    private static ProgramDefinition Ticking(string name, Action<Shell> tick) => new()
    {
        Name = name,
        Capabilities = new Capability[] { new Capability.Ticks(tick) },
        Build = context => _ = new ListBox(context.App, name + " list", Array.Empty<string>()),
    };

    [Fact]
    public void TicksRunEveryHostIterationWithoutAnInstance()
    {
        var ticks = 0;
        Shell? seen = null;
        using var ui = new ShellTestUi(Ticking("Timer", shell => { ticks++; seen = shell; }));

        ui.Tick();
        ui.Tick();
        Assert.Equal(2, ticks);
        Assert.Same(ui.Shell, seen);
    }

    [Fact]
    public void AThrowingTickIsAnnouncedAndNeverCalledAgain()
    {
        var calls = 0;
        using var ui = new ShellTestUi(
            TestPrograms.Program("Home"),
            Ticking("Timer", _ =>
            {
                calls++;
                throw new InvalidOperationException("clock unreadable");
            }));
        ui.Spawn("Home");

        ui.Tick();
        ui.Expect("Timer stopped its background work: clock unreadable");
        ui.Tick();
        ui.ExpectNoSpeech();
        ui.Tick();
        Assert.Equal(1, calls);
    }

    [Fact]
    public void OneProgramsFailureLeavesTheOthersTicking()
    {
        var healthy = 0;
        using var ui = new ShellTestUi(
            Ticking("Broken", _ => throw new InvalidOperationException("no")),
            Ticking("Healthy", _ => healthy++));

        ui.Tick();
        ui.Tick();
        Assert.Equal(2, healthy);
    }
}
