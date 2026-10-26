using Lightspeed.Organizer;
using Lightspeed.Testing;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>Reminders fire from the program's tick, from an open
/// Organizer or from a system nobody has open, and late ones are said
/// as missed. The clock starts at Wednesday 28 October 2026, 10 am,
/// and the test moves it.</summary>
public sealed class OrganizerReminderTests : IDisposable
{
    private readonly IndexSandbox _sandbox = new();
    private DateTime _now = new(2026, 10, 28, 10, 0, 0);

    public void Dispose() => _sandbox.Dispose();

    private ShellTestUi Ui() =>
        new(OrganizerProgram.Create(_sandbox.Index, () => _now), TestPrograms.Program("Other"));

    private static void Add(ShellTestUi ui, string line)
    {
        ui.Press("tab");
        ui.Type(line);
        ui.Press("enter");
        ui.Press("shift+tab");
        ui.Drain();
    }

    private void At(ShellTestUi ui, int hour, int minute)
    {
        _now = _now.Date + new TimeSpan(hour, minute, 0);
        ui.Tick();
    }

    [Fact]
    public void AReminderFiresOnceAtItsTime()
    {
        using var ui = Ui();
        ui.Spawn(OrganizerProgram.ProgramName);
        Add(ui, "physics lecture, today 2 pm, remind me 10 minutes before");
        At(ui, 13, 49);
        ui.ExpectNoSpeech();
        At(ui, 13, 50);
        ui.Expect("Reminder, physics lecture, today 2 pm");
        At(ui, 13, 55);
        ui.ExpectNoSpeech();
    }

    [Fact]
    public void ItIsHeardWithNoOrganizerOpenAndLateIsMissed()
    {
        using var ui = Ui();
        var organizer = ui.Spawn(OrganizerProgram.ProgramName)!;
        Add(ui, "physics lecture, today 2 pm, remind me at 1 pm");
        organizer.Close();
        ui.Spawn("Other");
        ui.Drain();
        At(ui, 15, 0);
        ui.Expect("Missed reminder, physics lecture, today 2 pm");
        At(ui, 16, 0);
        ui.ExpectNoSpeech();
    }

    [Fact]
    public void AReminderAlreadyPastWhenSetIsNotFired()
    {
        using var ui = Ui();
        ui.Spawn(OrganizerProgram.ProgramName);
        Add(ui, "standup, today 9 am, remind me");
        At(ui, 10, 5);
        ui.ExpectNoSpeech();
    }

    [Fact]
    public void ACompletedRecurringItemRemindsForItsNextOccurrence()
    {
        using var ui = Ui();
        ui.Spawn(OrganizerProgram.ProgramName);
        Add(ui, "standup, every weekday 9 am, remind me 5 minutes before");
        // Tomorrow's, since today's 9 am has passed.
        _now = new DateTime(2026, 10, 29, 8, 55, 0);
        ui.Tick();
        ui.Expect("Reminder, standup, every weekday 9 am");
        ui.Press("ctrl+d");
        ui.Drain();
        _now = new DateTime(2026, 10, 30, 8, 55, 0);
        ui.Tick();
        ui.Expect("Reminder, standup, every weekday 9 am");
    }
}
