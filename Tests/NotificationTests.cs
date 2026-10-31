using Lightspeed.Core;
using Lightspeed.Home;
using Lightspeed.Settings;
using Lightspeed.Testing;
using Srui;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>Notifications: what a program sends, how often it is told
/// by its level, Home's list, and the Settings page. The shell's clock
/// starts at Wednesday 28 October 2026, 10 am, and the test moves it.</summary>
public sealed class NotificationTests
{
    private DateTime _now = new(2026, 10, 28, 10, 0, 0);

    /// <summary>A program that sends notifications: an instance is one
    /// list named for its room, and takes a notification about its own
    /// room; opened with none running, a new instance is made on the
    /// notification's room.</summary>
    private static ProgramDefinition Chat() => new()
    {
        Name = "Chat",
        Capabilities = [new Capability.SendsNotifications()],
        Build = context =>
        {
            var room = context.Notification?.Argument ?? context.Argument ?? "lobby";
            var list = new ListBox(context.App, room, Array.Empty<string>());
            context.NotificationClaim = notification =>
            {
                if (notification.Argument != room)
                    return false;
                list.Focus();
                return true;
            };
        },
    };

    private ShellTestUi Ui(params ProgramDefinition[] others)
    {
        var definitions = new List<ProgramDefinition> { HomeProgram.Create(), Chat(), TestPrograms.Program("Other") };
        definitions.AddRange(others);
        var ui = new ShellTestUi(definitions.ToArray());
        ui.Shell.Clock = () => _now;
        return ui;
    }

    private NotificationCenter Center(ShellTestUi ui) => ui.Shell.Notifications;

    private static Notification Message(string id, string title = "Sam", string text = "lunch?", string? room = "lobby") =>
        new() { Id = id, Title = title, Text = text, Argument = room };

    private void Pass(ShellTestUi ui, TimeSpan time)
    {
        _now += time;
        ui.Tick();
    }

    // ── Time ──

    [Theory]
    [InlineData(0, 0, "now")]
    [InlineData(0, -50, "now")]
    [InlineData(0, 50, "now")]
    [InlineData(-2, 0, "2 minutes ago")]
    [InlineData(-1, -30, "1 minute ago")]
    [InlineData(10, 0, "in 10 minutes")]
    [InlineData(14, 30, "in 15 minutes")]
    [InlineData(-59, 0, "59 minutes ago")]
    [InlineData(-60, 0, "9 am")]
    [InlineData(4 * 60 + 29, 0, "2:29 pm")]
    public void WhenWithinTheDay(int minutes, int seconds, string expected)
    {
        var time = _now + new TimeSpan(0, minutes, seconds);
        Assert.Equal(expected, NotificationCenter.When(time, dateOnly: false, _now));
    }

    [Theory]
    [InlineData("2026-10-27 02:29", false, "yesterday 2:29 am")]
    [InlineData("2026-10-29 14:00", false, "tomorrow 2 pm")]
    [InlineData("2026-10-26 12:00", false, "monday 12 pm")]
    [InlineData("2026-11-02 00:00", false, "monday 12 am")]
    [InlineData("2026-10-12 09:15", false, "oct 12 9:15 am")]
    [InlineData("2025-12-31 18:00", false, "dec 31 2025 6 pm")]
    [InlineData("2026-10-28 00:00", true, "today")]
    [InlineData("2026-10-29 00:00", true, "tomorrow")]
    [InlineData("2026-11-20 00:00", true, "nov 20")]
    public void WhenOnAnotherDay(string time, bool dateOnly, string expected) =>
        Assert.Equal(expected, NotificationCenter.When(DateTime.Parse(time), dateOnly, _now));

    // ── Levels ──

    [Fact]
    public void LowIsToldOnceWithItsSound()
    {
        using var ui = Ui();
        ui.Spawn("Other");
        ui.Drain();
        Center(ui).Send("Chat", Message("1"));
        ui.Expect("Chat, now, Sam, lunch?");
        var sound = Assert.Single(ui.Audio.OneShots);
        Assert.Equal(NotificationCenter.AudioOwner, sound.Owner);
        Assert.EndsWith("bling.ogg", sound.Path);
        Assert.True(File.Exists(sound.Path));
        Assert.Equal(0.8f, sound.Volume);
        Pass(ui, TimeSpan.FromMinutes(5));
        ui.ExpectNoSpeech();
    }

    [Fact]
    public void HighIsToldAgainAfterTwoMinutes()
    {
        using var ui = Ui();
        Center(ui).SetLevel("Chat", NotificationLevel.High);
        ui.Spawn("Other");
        ui.Drain();
        Center(ui).Send("Chat", Message("1"));
        ui.Expect("Chat, now, Sam, lunch?");
        Pass(ui, TimeSpan.FromSeconds(119));
        ui.ExpectNoSpeech();
        Pass(ui, TimeSpan.FromSeconds(1));
        ui.Expect("Chat, 2 minutes ago, Sam, lunch?");
        Pass(ui, TimeSpan.FromMinutes(10));
        ui.ExpectNoSpeech();
        Assert.Equal(2, ui.Audio.OneShots.Count);
    }

    [Fact]
    public void UrgentRepeatsBrieflyUntilOpened()
    {
        using var ui = Ui();
        Center(ui).SetLevel("Chat", NotificationLevel.Urgent);
        ui.Spawn("Other");
        ui.Drain();
        Center(ui).Send("Chat", Message("1"));
        ui.Expect("Chat, now, Sam, lunch?");
        Pass(ui, TimeSpan.FromSeconds(5));
        ui.Expect("Chat, now, Sam");
        Pass(ui, TimeSpan.FromSeconds(5));
        ui.Expect("Chat, now, Sam");
        Pass(ui, TimeSpan.FromSeconds(60));
        ui.Expect("Chat, 1 minute ago, Sam");

        Assert.True(Center(ui).Open(Assert.Single(Center(ui).Visible)));
        Pass(ui, TimeSpan.FromSeconds(5));
        ui.ExpectNoSpeech();
    }

    [Fact]
    public void OffSendsNothing()
    {
        using var ui = Ui();
        ui.Spawn("Other");
        Center(ui).Send("Chat", Message("1"));
        Center(ui).SetLevel("Chat", NotificationLevel.Off);
        Assert.Empty(Center(ui).Visible);
        ui.Drain();
        Center(ui).Send("Chat", Message("2"));
        ui.ExpectNoSpeech();
        Assert.Empty(Center(ui).Visible);
        // Turned back on, what was in the list before is back.
        Center(ui).SetLevel("Chat", NotificationLevel.Low);
        Assert.Equal("1", Assert.Single(Center(ui).Visible).Id);
    }

    [Fact]
    public void DoNotDisturbListsWithoutTelling()
    {
        using var ui = Ui();
        Center(ui).SetLevel("Chat", NotificationLevel.Urgent);
        Center(ui).DoNotDisturb = true;
        ui.Spawn("Other");
        ui.Drain();
        Center(ui).Send("Chat", Message("1"));
        ui.ExpectNoSpeech();
        Pass(ui, TimeSpan.FromSeconds(5));
        ui.ExpectNoSpeech();
        Assert.Empty(ui.Audio.OneShots);
        Assert.Single(Center(ui).Visible);

        Center(ui).DoNotDisturb = false;
        Pass(ui, TimeSpan.FromSeconds(5));
        ui.Expect("Chat, now, Sam");
    }

    // ── Ids ──

    [Fact]
    public void SendingUnderTheSameIdReplacesAndTellsAgain()
    {
        using var ui = Ui();
        ui.Spawn("Other");
        Center(ui).Send("Chat", Message("1"));
        ui.Drain();
        Center(ui).Send("Chat", Message("1", text: "dinner?"));
        ui.Expect("Chat, now, Sam, dinner?");
        Assert.Equal("dinner?", Assert.Single(Center(ui).Visible).Text);
    }

    [Fact]
    public void UpdateAndRemoveChangeOnlyWhatIsThere()
    {
        using var ui = Ui();
        ui.Spawn("Other");
        Center(ui).Send("Chat", Message("1"));
        ui.Drain();
        Center(ui).Update("Chat", Message("1", text: "dinner?"));
        Center(ui).Update("Chat", Message("2"));
        Center(ui).Remove("Chat", "3");
        ui.ExpectNoSpeech();
        Assert.Equal("dinner?", Assert.Single(Center(ui).Visible).Text);
        // An update without a time keeps the one it had.
        Pass(ui, TimeSpan.FromMinutes(3));
        Center(ui).Update("Chat", Message("1", text: "breakfast?"));
        Assert.Equal("Chat, 3 minutes ago, Sam, breakfast?", Center(ui).Line(Center(ui).Visible[0]));

        Center(ui).Remove("Chat", "1");
        Assert.Empty(Center(ui).Visible);
    }

    [Fact]
    public void AnotherProgramsIdIsItsOwn()
    {
        using var ui = Ui();
        Center(ui).Send("Chat", Message("1"));
        Center(ui).Send("Other", Message("1"));
        Center(ui).Remove("Other", "1");
        Assert.Equal("Chat", Assert.Single(Center(ui).Visible).Program);
    }

    [Fact]
    public void AFutureTimeReadsAheadAndTheTimeStaysTrue()
    {
        using var ui = Ui();
        ui.Spawn("Other");
        ui.Drain();
        Center(ui).Send("Chat", new Notification { Id = "1", Title = "standup", Time = _now.AddMinutes(10) });
        ui.Expect("Chat, in 10 minutes, standup");
        _now = _now.AddMinutes(30);
        Assert.Equal("Chat, 20 minutes ago, standup", Center(ui).Line(Center(ui).Visible[0]));
    }

    // ── The list ──

    [Fact]
    public void TheListIsByLevelThenNewestFirst()
    {
        using var ui = Ui();
        Center(ui).SetLevel("Other", NotificationLevel.Urgent);
        // The urgent one is the oldest, and still comes first.
        Center(ui).Send("Other", Message("urgent", title: "urgent"));
        Pass(ui, TimeSpan.FromMinutes(1));
        Center(ui).Send("Chat", Message("old", title: "old"));
        Pass(ui, TimeSpan.FromMinutes(1));
        Center(ui).Send("Chat", Message("new", title: "new"));
        Assert.Equal(["urgent", "new", "old"], Center(ui).Visible.Select(n => n.Title));
    }

    [Fact]
    public void SnoozingHidesItUntilItArrivesAgain()
    {
        using var ui = Ui();
        ui.Spawn("Other");
        Center(ui).Send("Chat", Message("1"));
        ui.Drain();
        Center(ui).Snooze(Center(ui).Visible[0]);
        Assert.Empty(Center(ui).Visible);
        Pass(ui, TimeSpan.FromMinutes(9));
        ui.ExpectNoSpeech();
        Pass(ui, TimeSpan.FromMinutes(1));
        ui.Expect("Chat, 10 minutes ago, Sam, lunch?");
        Assert.Single(Center(ui).Visible);
    }

    [Fact]
    public void HomeListsReadsAndDismisses()
    {
        using var ui = Ui();
        Center(ui).Send("Chat", Message("1", title: "Sam"));
        Pass(ui, TimeSpan.FromMinutes(2));
        Center(ui).Send("Chat", Message("2", title: "Kai", text: "hi"));
        ui.Spawn("Home");
        ui.Press("alt+n");
        ui.Expect("Notifications list Chat, now, Kai, hi alt n");
        _now = _now.AddMinutes(1);
        ui.Press("down");
        ui.Expect("Chat, 3 minutes ago, Sam, lunch?");
        ui.Press("delete");
        ui.Expect("Chat, 1 minute ago, Kai, hi");
        Assert.Single(Center(ui).Visible);
        ui.Press("shift+delete");
        ui.Expect("Cleared", "empty");
        Assert.Empty(Center(ui).Visible);
    }

    [Fact]
    public void ANotificationArrivingWhileHomeIsOpenJoinsTheList()
    {
        using var ui = Ui();
        ui.Spawn("Home");
        ui.Press("alt+n");
        ui.Drain();
        Center(ui).Send("Chat", Message("1"));
        ui.Wait(200);
        ui.Press("down");
        ui.Expect("bottom, Chat, now, Sam, lunch?");
    }

    [Fact]
    public void EnterOpensItInTheInstanceThatTakesIt()
    {
        using var ui = Ui();
        ui.Spawn("Chat", "kitchen");
        ui.Spawn("Chat", "lobby");
        Center(ui).Send("Chat", Message("1", room: "kitchen"));
        ui.Spawn("Home");
        ui.Press("alt+n");
        ui.Press("enter");
        ui.Expect("kitchen list empty");
        Assert.Equal("kitchen", ui.Shell.Active!.App.FocusedWidget?.Name);
        Assert.Empty(Center(ui).Visible);
        Assert.Equal(3, ui.Host.Apps.Count);
    }

    [Fact]
    public void WhenNoInstanceTakesItANewOneOpensOnIt()
    {
        using var ui = Ui();
        ui.Spawn("Chat", "lobby");
        Center(ui).Send("Chat", Message("1", room: "garden"));
        ui.Spawn("Home");
        ui.Press("alt+n");
        ui.Press("enter");
        ui.Expect("garden list empty");
        Assert.Equal(3, ui.Host.Apps.Count);
    }

    [Fact]
    public void ANotificationFromAProgramNoLongerThereStays()
    {
        using var ui = Ui();
        Center(ui).Send("Gone", Message("1"));
        ui.Spawn("Home");
        ui.Press("alt+n");
        ui.Press("enter");
        ui.Expect("Gone is not available");
        Assert.Single(Center(ui).Visible);
    }

    [Fact]
    public void SnoozingFromTheListSaysForHowLong()
    {
        using var ui = Ui();
        Center(ui).Send("Chat", Message("1"));
        ui.Spawn("Home");
        ui.Press("alt+n");
        ui.Press("ctrl+s");
        ui.Expect("Snoozed for 10 minutes", "empty");
    }

    [Fact]
    public void QuickNotificationsGoesToTheFirstOrOpensIt()
    {
        using var ui = Ui();
        ui.Spawn("Home");
        Center(ui).Send("Chat", Message("1", room: "garden"));
        ui.Spawn("Other");
        ui.Tick(); // the shell registers its system-wide combos
        ui.Hotkey("win+alt+n");
        ui.Expect("Notifications list Chat, now, Sam, lunch? alt n");
        Assert.Equal(1, ui.Shell.WindowRaised);

        ui.Spawn("Other");
        Center(ui).Settings.QuickOpens = true;
        ui.Hotkey("win+alt+n");
        ui.Expect("garden list empty");
        Assert.Empty(Center(ui).Visible);
    }

    [Fact]
    public void QuickSnoozeTakesTheNewest()
    {
        using var ui = Ui();
        ui.Spawn("Home");
        Center(ui).Send("Chat", Message("1", title: "Sam"));
        Pass(ui, TimeSpan.FromMinutes(1));
        Center(ui).Send("Chat", Message("2", title: "Kai"));
        ui.Spawn("Other");
        ui.Drain();
        ui.Shell.Bindings.SetOverride(
            new CommandIdentity(CommandScope.Global, "Home", "Snooze the newest notification"),
            [KeyCombo.CtrlShift(Key.Char('z'))]);
        ui.Press("ctrl+shift+z");
        ui.Expect("Snoozed Kai");
        Assert.Equal("Sam", Assert.Single(Center(ui).Visible).Title);
    }

    [Fact]
    public void ThePaletteSaysWhichWayDoNotDisturbGoes()
    {
        using var ui = Ui();
        ui.Spawn("Home");
        ui.Press("ctrl+shift+p");
        ui.Type("do not disturb");
        ui.Input(InputKind.SpeakFocus);
        ui.Expect("All list Turn on do not disturb 1 of 1 filter do not disturb alt a");
        ui.Press("enter");
        Assert.True(Center(ui).DoNotDisturb);

        ui.Press("ctrl+shift+p");
        ui.Type("do not disturb");
        ui.Input(InputKind.SpeakFocus);
        ui.Expect("All list Turn off do not disturb 1 of 1 filter do not disturb alt a");
    }

    // ── Settings ──

    private static ProgramDefinition SettingsDefinition(string folder)
    {
        var index = new FileIndexService(Array.Empty<string>());
        return SettingsProgram.Create(
            new IndexSubscriptions(index, new SettingsService(new SettingsStore(folder))), new IndexLog(folder));
    }

    [Fact]
    public void TheSettingsPageHasATabPerProgram()
    {
        var folder = Path.Combine(Path.GetTempPath(), "lightspeed-notifications-" + Guid.NewGuid().ToString("N"));
        using var ui = Ui(SettingsDefinition(folder));
        ui.Spawn("Settings");
        ui.Type("notif");
        ui.Press("enter");
        ui.Expect("Quick notifications opens the first notification check box not checked");
        ui.Press("tab");
        ui.Press("tab");
        ui.Press("tab");
        ui.Expect("Programs tab control Chat");
        ui.Press("tab");
        ui.Expect("Level list Low priority");
        ui.Press("down");
        ui.Expect("High priority");
        Assert.Equal(NotificationLevel.High, Center(ui).For("Chat").Level);

        ui.Press("tab");
        ui.Expect("Sound list Bling");
        ui.Press("down");
        ui.Expect("Cute");
        Assert.Equal("Cute", Center(ui).For("Chat").Sound);
        var preview = ui.Audio.Channel!;
        Assert.EndsWith("cute.ogg", preview.Loaded[^1]);
        Assert.Equal(0.8f, preview.Volume);

        ui.Press("tab");
        ui.Expect("Volume slider 80%");
        ui.Press("down");
        Assert.Equal(79, Center(ui).For("Chat").Volume);
        Assert.Same(preview, ui.Audio.Channel);
        Assert.Equal(0.79f, preview.Volume, 3);

        ui.Press("escape");
        Assert.True(preview.IsDisposed);
    }
}
