using Lightspeed.Core;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>Closing the window: the shell walks every instance's
/// close guard, a refusal aborts the quit and lands the user on the
/// refusing app, and a consented quit closes every app so close-time
/// state flushes run.</summary>
public sealed class QuitProtocolTests
{
    private static ProgramDefinition Counting(string name, Action onClosed)
    {
        return new ProgramDefinition
        {
            Name = name,
            Build = context =>
            {
                _ = new ListBox(context.App, "Body", new[] { "x" });
                context.Hosted.Closed += onClosed;
            },
        };
    }

    private static ProgramDefinition Guarded(
        string name, Func<bool> dirty, Action onClosed)
    {
        return new ProgramDefinition
        {
            Name = name,
            Build = context =>
            {
                _ = new ListBox(context.App, "Body", new[] { "x" });
                context.Hosted.Closed += onClosed;
                context.CloseGuard = () =>
                {
                    if (!dirty())
                        return true;
                    var dialog = context.App.OpenDialog();
                    _ = new Label(dialog, "Unsaved changes.");
                    _ = new Button(dialog, "Discard");
                    dialog.AnnounceOpened();
                    return false;
                };
            },
        };
    }

    [Fact]
    public void CleanQuitClosesEveryAppAndStops()
    {
        var closed = 0;
        using var ui = new ShellTestUi(
            Counting("One", () => closed++),
            Counting("Two", () => closed++));
        ui.Shell.Spawn("One");
        ui.Shell.Spawn("Two");
        ui.Drain();

        Assert.True(ui.Host.RequestQuit());
        ui.Drain();
        Assert.Equal(2, closed);
        Assert.False(ui.Host.Tick());
    }

    [Fact]
    public void ADirtyGuardBlocksTheQuitAndTakesTheUserThere()
    {
        var closed = 0;
        using var ui = new ShellTestUi(
            Guarded("Edit", dirty: () => true, () => closed++),
            Counting("Other", () => closed++));
        var guarded = ui.Shell.Spawn("Edit")!;
        ui.Shell.Spawn("Other");
        ui.Drain();

        Assert.False(ui.Host.RequestQuit());
        ui.Drain();
        // Nothing closed, the host keeps running, and the user is on
        // the refusing app with its dialog up.
        Assert.Equal(0, closed);
        Assert.True(ui.Host.Tick());
        Assert.True(guarded.IsActive);
        // Focus landed inside the guard's dialog.
        ui.Input(InputKind.SpeakFocus);
        Assert.Contains(ui.Spoken(), s => s.Contains("Discard"));
    }

    [Fact]
    public void ACleanGuardConsentsAndTheQuitProceeds()
    {
        var closed = 0;
        using var ui = new ShellTestUi(
            Guarded("Edit", dirty: () => false, () => closed++));
        ui.Shell.Spawn("Edit");
        ui.Drain();

        Assert.True(ui.Host.RequestQuit());
        ui.Drain();
        Assert.Equal(1, closed);
    }
}
