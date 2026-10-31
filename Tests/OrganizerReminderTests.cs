using Lightspeed.Organizer;
using Lightspeed.Testing;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>Reminders fire from the program's tick, from an open
/// Organizer or from a system nobody has open, as notifications whose
/// time is their item's, so a late one says how long ago that was.
/// The clock - the Organizer's and the shell's - starts at Wednesday
/// 28 October 2026, 10 am, and the test moves it.</summary>
public sealed class OrganizerReminderTests : IDisposable
{
    private readonly IndexSandbox _sandbox = new();
    private DateTime _now = new(2026, 10, 28, 10, 0, 0);

    public void Dispose() => _sandbox.Dispose();

    private ShellTestUi Ui()
    {
        var ui = new ShellTestUi(OrganizerProgram.Create(_sandbox.Index, () => _now), TestPrograms.Program("Other"));
        ui.Shell.Clock = () => _now;
        return ui;
    }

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
        ui.Expect("Organizer, in 10 minutes, physics lecture");
        At(ui, 13, 55);
        ui.ExpectNoSpeech();
        Assert.Single(ui.Shell.Notifications.Visible);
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
        ui.Expect("Organizer, 2 pm, physics lecture");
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
    public void AnOverdueReminderRepeatsUntilTheItemIsDone()
    {
        using var ui = Ui();
        ui.Spawn(OrganizerProgram.ProgramName);
        Add(ui, "physics essay, today 2 pm, overdue 2 hours every hour");
        At(ui, 15, 59);
        ui.ExpectNoSpeech();
        At(ui, 16, 0);
        ui.Expect("Organizer, 2 pm, physics essay");
        At(ui, 16, 30);
        ui.ExpectNoSpeech();
        At(ui, 17, 0);
        ui.Expect("Organizer, 2 pm, physics essay");
        ui.Press("ctrl+d");
        ui.Drain();
        At(ui, 18, 0);
        ui.ExpectNoSpeech();
    }

    [Fact]
    public void AnAllDayItemFallsOverdueTheNextMorning()
    {
        using var ui = Ui();
        ui.Spawn(OrganizerProgram.ProgramName);
        Add(ui, "milk, today, overdue every day");
        _now = new DateTime(2026, 10, 29, 8, 59, 0);
        ui.Tick();
        ui.ExpectNoSpeech();
        _now = new DateTime(2026, 10, 29, 9, 0, 0);
        ui.Tick();
        ui.Expect("Organizer, yesterday, milk", "Organizer, now, 1 item overdue, milk");
        _now = new DateTime(2026, 10, 30, 9, 0, 0);
        ui.Tick();
        ui.Expect("Organizer, wednesday, milk", "Organizer, now, 1 item overdue, milk");
    }

    [Fact]
    public void TheDailySummarySaysWhatIsDueAndSkipsAnEmptyDay()
    {
        using var ui = Ui();
        ui.Spawn(OrganizerProgram.ProgramName);
        Add(ui, "standup, tomorrow 11 am");
        Add(ui, "dentist, tomorrow 3 pm");
        Add(ui, "report, today 5 pm");
        _now = new DateTime(2026, 10, 29, 9, 0, 0);
        ui.Tick();
        ui.Expect("Organizer, now, 2 items today and 1 overdue, report; standup; dentist");
        _now = new DateTime(2026, 10, 29, 12, 0, 0);
        ui.Press("ctrl+d");
        ui.Press("ctrl+d");
        ui.Press("ctrl+d");
        ui.Drain();
        _now = new DateTime(2026, 10, 30, 9, 0, 0);
        ui.Tick();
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
        ui.Expect("Organizer, in 5 minutes, standup, every weekday");
        ui.Press("ctrl+d");
        ui.Drain();
        _now = new DateTime(2026, 10, 30, 8, 55, 0);
        ui.Tick();
        ui.Expect("Organizer, in 5 minutes, standup, every weekday");
    }

    [Fact]
    public void EditingTheItemUpdatesItsReminderQuietly()
    {
        using var ui = Ui();
        ui.Spawn(OrganizerProgram.ProgramName);
        Add(ui, "physics lecture, today 2 pm, remind me 10 minutes before");
        At(ui, 13, 50);
        ui.Press("enter");
        ui.Press("tab");
        ui.Press("tab");
        ui.Press("tab");
        ui.Press("end");
        ui.Expect("high");
        ui.Press("escape");
        ui.Expect("Items list physics lecture, today 2 pm high 1 of 1 with help");
        Assert.Equal("high", Assert.Single(ui.Shell.Notifications.Visible).Text);
    }

    [Fact]
    public void DeletingTheItemTakesItsReminderAway()
    {
        using var ui = Ui();
        ui.Spawn(OrganizerProgram.ProgramName);
        Add(ui, "physics lecture, today 2 pm, remind me 10 minutes before");
        At(ui, 13, 50);
        ui.Press("delete");
        ui.Press("enter");
        Assert.Empty(ui.Shell.Notifications.Visible);
    }

    /// <summary>Opened from the list, the reminder goes to the Organizer
    /// holding its system, which comes forward on the item.</summary>
    [Fact]
    public void OpeningTheReminderOpensItsItem()
    {
        using var ui = Ui();
        ui.Spawn(OrganizerProgram.ProgramName);
        Add(ui, "physics lecture, today 2 pm, remind me 10 minutes before");
        ui.Spawn("Other");
        At(ui, 13, 50);
        ui.Drain();
        Assert.True(ui.Shell.Notifications.Open(Assert.Single(ui.Shell.Notifications.Visible)));
        ui.Expect("edit physics lecture");
        Assert.Equal(OrganizerProgram.ProgramName, ui.Shell.DefinitionOf(ui.Shell.Active!)!.Name);
        Assert.Empty(ui.Shell.Notifications.Visible);
        Assert.Equal(2, ui.Host.Apps.Count);
    }

    /// <summary>With no Organizer open, opening the reminder starts one
    /// on the reminder's system, on the item.</summary>
    [Fact]
    public void OpeningTheReminderWithNoOrganizerOpenStartsOne()
    {
        using var ui = Ui();
        var organizer = ui.Spawn(OrganizerProgram.ProgramName)!;
        Add(ui, "physics lecture, today 2 pm, remind me 10 minutes before");
        organizer.Close();
        ui.Spawn("Other");
        At(ui, 13, 50);
        ui.Drain();
        Assert.True(ui.Shell.Notifications.Open(Assert.Single(ui.Shell.Notifications.Visible)));
        ui.Expect("edit physics lecture");
        Assert.Equal(OrganizerProgram.ProgramName, ui.Shell.DefinitionOf(ui.Shell.Active!)!.Name);
    }
}
