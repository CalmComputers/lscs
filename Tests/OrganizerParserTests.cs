using Lightspeed.Organizer;
using Xunit;

namespace Lightspeed.Tests;

/// <summary>The organizer's language for time and priority: what a
/// concept means, what stays content, the spelling it forgives, and that
/// what an item reads back parses to what it is. "Now" is Wednesday 28
/// October 2026, 10 am, throughout.</summary>
public sealed class OrganizerParserTests
{
    private static readonly DateTime Now = new(2026, 10, 28, 10, 0, 0);
    private static readonly DateOnly Today = DateOnly.FromDateTime(Now);

    private static Meta? Add(string concept) => Parser.Parse(concept, Now, ParseMode.Add);

    private static Meta? Query(string concept) => Parser.Parse(concept, Now, ParseMode.Query);

    private static Schedule Schedule(params string[] concepts) =>
        Parser.Schedule(concepts.Select(c => Add(c) ?? throw new Exception($"{c} is content")), Now);

    private static DateOnly D(int month, int day, int year = 2026) => new(year, month, day);

    // ── Splitting ──

    [Fact]
    public void CommasSplitAndTheSpacesBesideThemGo()
    {
        Assert.Equal(
            [new Concept("a", false), new Concept("b c", false), new Concept("d", false)],
            Concepts.Split(" a ,b  c,, d "));
    }

    [Fact]
    public void QuotesKeepACommaAndMarkTheConceptRaw()
    {
        Assert.Equal(
            [new Concept("Smith, John", true), new Concept("friday", true), new Concept("tomorrow", false)],
            Concepts.Split("\"Smith, John\", \"friday\", tomorrow"));
        Assert.True(Concepts.EndsRaw("a, \"b"));
        Assert.False(Concepts.EndsRaw("a, \"b\""));
    }

    // ── Content and metadata ──

    [Theory]
    [InlineData("meeting about the friday report")]
    [InlineData("5")]
    [InlineData("on")]
    [InlineData("the")]
    [InlineData("sun")]
    [InlineData("may")]
    [InlineData("sigh")]
    [InlineData("man")]
    [InlineData("weak")]
    [InlineData("buy milk")]
    public void ContentIsNotMetadata(string concept) => Assert.Null(Add(concept));

    [Theory]
    [InlineData("today", 10, 28)]
    [InlineData("tomorrow", 10, 29)]
    [InlineData("yesterday", 10, 27)]
    [InlineData("friday", 10, 30)]
    [InlineData("this friday", 10, 30)]
    [InlineData("next friday", 11, 6)]
    [InlineData("wednesday", 10, 28)]
    [InlineData("next wednesday", 11, 4)]
    [InlineData("tuesday", 11, 3)]
    [InlineData("next tuesday", 11, 10)]
    [InlineData("nov 4", 11, 4)]
    [InlineData("4 nov", 11, 4)]
    [InlineData("4th of november", 11, 4)]
    [InlineData("the 4th", 11, 4)]
    [InlineData("the 30th", 10, 30)]
    [InlineData("due on the 30th", 10, 30)]
    [InlineData("in 3 days", 10, 31)]
    [InlineData("in a week", 11, 4)]
    [InlineData("30/10", 10, 30)]
    public void Dates(string concept, int month, int day)
    {
        var meta = Add(concept);
        Assert.NotNull(meta);
        Assert.Equal(D(month, day), meta.Date);
    }

    [Theory]
    [InlineData("aug 4", 2027)]
    [InlineData("4/8", 2027)]
    [InlineData("aug 4 2027", 2027)]
    [InlineData("4 august 2030", 2030)]
    [InlineData("4/8/26", 2026)]
    public void APassedDateWithNoYearIsNextYears(string concept, int year) =>
        Assert.Equal(D(8, 4, year), Add(concept)!.Date);

    [Fact]
    public void AQueryDateMeansWhatItSays() => Assert.Equal(D(8, 4), Query("aug 4")!.Date);

    [Theory]
    [InlineData("2 pm", 14, 0)]
    [InlineData("2pm", 14, 0)]
    [InlineData("2:30 pm", 14, 30)]
    [InlineData("2:30pm", 14, 30)]
    [InlineData("14:30", 14, 30)]
    [InlineData("9 am", 9, 0)]
    [InlineData("12 am", 0, 0)]
    [InlineData("12 pm", 12, 0)]
    [InlineData("at 5", 17, 0)]
    [InlineData("at 9", 9, 0)]
    [InlineData("5 o'clock", 17, 0)]
    [InlineData("noon", 12, 0)]
    [InlineData("midnight", 0, 0)]
    [InlineData("in the morning", 9, 0)]
    public void Times(string concept, int hour, int minute) =>
        Assert.Equal(new TimeOnly(hour, minute), Add(concept)!.Time);

    [Fact]
    public void ADateAndATimeInOneConcept()
    {
        var meta = Add("tomorrow 5 pm medium")!;
        Assert.Equal(D(10, 29), meta.Date);
        Assert.Equal(new TimeOnly(17, 0), meta.Time);
        Assert.Equal(Priority.Medium, meta.Priority);

        meta = Add("2 pm tomorrow")!;
        Assert.Equal(D(10, 29), meta.Date);
        Assert.Equal(new TimeOnly(14, 0), meta.Time);
    }

    [Fact]
    public void TwoDatesInOneConceptAreNotADate() => Assert.Null(Add("tomorrow friday"));

    [Theory]
    [InlineData("high", Priority.High)]
    [InlineData("high priority", Priority.High)]
    [InlineData("priority high", Priority.High)]
    [InlineData("urgent", Priority.High)]
    [InlineData("p1", Priority.High)]
    [InlineData("medium", Priority.Medium)]
    [InlineData("p2", Priority.Medium)]
    [InlineData("low priority", Priority.Low)]
    [InlineData("p3", Priority.Low)]
    public void Priorities(string concept, Priority priority) => Assert.Equal(priority, Add(concept)!.Priority);

    // ── Recurrence ──

    [Fact]
    public void WeeklyRules()
    {
        Assert.Equal([DayOfWeek.Friday], Add("every friday")!.Recurrence!.Days);
        Assert.Equal([DayOfWeek.Friday], Add("fridays")!.Recurrence!.Days);
        Assert.Equal([DayOfWeek.Friday], Add("on fridays")!.Recurrence!.Days);
        Assert.Equal([DayOfWeek.Monday, DayOfWeek.Friday], Add("every monday and friday")!.Recurrence!.Days);
        Assert.Equal([DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday], Add("every fri mon wed")!.Recurrence!.Days);
        Assert.True(Add("weekdays")!.Recurrence!.IsWeekdays);
        Assert.True(Add("every weekday")!.Recurrence!.IsWeekdays);
        Assert.Equal(2, Add("every other friday")!.Recurrence!.Interval);
        Assert.Equal(new Recurrence(Frequency.Weekly, 2), Add("fortnightly")!.Recurrence);
        Assert.Equal(new Recurrence(Frequency.Weekly, 2), Add("every other week")!.Recurrence);
    }

    [Fact]
    public void OtherRules()
    {
        Assert.Equal(new Recurrence(Frequency.Daily), Add("daily")!.Recurrence);
        Assert.Equal(new Recurrence(Frequency.Daily), Add("every day")!.Recurrence);
        Assert.Equal(new Recurrence(Frequency.Daily, 3), Add("every 3 days")!.Recurrence);
        Assert.Equal(new Recurrence(Frequency.Monthly), Add("every month")!.Recurrence);
        Assert.Equal(new Recurrence(Frequency.Yearly), Add("every year")!.Recurrence);
        Assert.Equal(new Recurrence(Frequency.Yearly), Add("annually")!.Recurrence);
    }

    [Fact]
    public void UntilAMonthIsUntilItsFirstDay()
    {
        Assert.Equal(D(12, 1), Add("every day until december")!.Until);
        Assert.Equal(D(3, 1, 2027), Add("every day until march")!.Until);
        Assert.Equal(D(10, 1, 2027), Add("every day until october")!.Until);
        Assert.Equal(D(12, 1, 2028), Add("every day until december 2028")!.Until);
    }

    [Fact]
    public void UntilADayIncludesIt() => Assert.Equal(D(11, 21), Add("every friday until nov 20")!.Until);

    [Fact]
    public void ACount()
    {
        Assert.Equal(5, Add("every day 5 times")!.Count);
        Assert.Equal(5, Add("every day for 5 times")!.Count);
    }

    // ── Durations and reminders ──

    [Theory]
    [InlineData("for 2 hours", 120)]
    [InlineData("for an hour", 60)]
    [InlineData("for half an hour", 30)]
    [InlineData("for 90 minutes", 90)]
    [InlineData("for 90 mins", 90)]
    public void Durations(string concept, int minutes) =>
        Assert.Equal(TimeSpan.FromMinutes(minutes), Add(concept)!.Duration);

    [Fact]
    public void Reminders()
    {
        Assert.Equal([new Reminder(Before: TimeSpan.FromMinutes(10))], Add("remind me 10 minutes before")!.Reminders);
        Assert.Equal([new Reminder(Before: TimeSpan.FromDays(1))], Add("remind me a day before")!.Reminders);
        Assert.Equal([new Reminder(At: new TimeOnly(9, 0))], Add("remind me at 9")!.Reminders);
        Assert.Equal([new Reminder(At: new TimeOnly(9, 0), On: D(10, 29))], Add("remind me tomorrow at 9")!.Reminders);
        Assert.Equal([new Reminder(Before: TimeSpan.Zero)], Add("remind me")!.Reminders);
        Assert.Equal([new Reminder(At: new TimeOnly(10, 30), On: Today)], Add("remind me in 30 minutes")!.Reminders);
    }

    [Fact]
    public void OverdueReminders()
    {
        Assert.Equal([new Reminder(After: TimeSpan.Zero)], Add("overdue")!.Reminders);
        Assert.Equal([new Reminder(After: TimeSpan.FromHours(2))], Add("overdue 2 hours")!.Reminders);
        Assert.Equal([new Reminder(After: TimeSpan.FromHours(2))], Add("overdue by 2 hours")!.Reminders);
        Assert.Equal([new Reminder(After: TimeSpan.FromHours(2))], Add("remind me 2 hours after")!.Reminders);
        Assert.Equal([new Reminder(After: TimeSpan.Zero, Every: TimeSpan.FromDays(1))], Add("overdue every day")!.Reminders);
        Assert.Equal([new Reminder(After: TimeSpan.Zero, Every: TimeSpan.FromDays(1))], Add("overdue daily")!.Reminders);
        Assert.Equal([new Reminder(After: TimeSpan.FromHours(1), Every: TimeSpan.FromHours(2))],
            Add("overdue an hour every 2 hours")!.Reminders);
        // In the sort list it is still the filter.
        Assert.Empty(Query("overdue")!.Reminders);
    }

    [Fact]
    public void RemindersBeforeAndAfterTogether()
    {
        var schedule = Schedule("tomorrow 2 pm", "remind me 10 minutes before", "overdue every day");
        Assert.Equal(
            [new Reminder(Before: TimeSpan.FromMinutes(10)), new Reminder(After: TimeSpan.Zero, Every: TimeSpan.FromDays(1))],
            schedule.Reminders);
    }

    [Theory]
    [InlineData("2 hours", 10, 28, 12, 0)]
    [InlineData("10 minutes", 10, 28, 10, 10)]
    [InlineData("an hour", 10, 28, 11, 0)]
    public void AnAmountAloneIsFromNow(string concept, int month, int day, int hour, int minute)
    {
        var meta = Add(concept)!;
        Assert.Equal(D(month, day), meta.Date);
        Assert.Equal(new TimeOnly(hour, minute), meta.Time);
        Assert.Equal(D(10, 31), Add("3 days")!.Date);
        Assert.Equal(TimeSpan.FromHours(2), Add("for 2 hours")!.Duration);
    }

    [Fact]
    public void AReminderAtItsOwnMomentGivesTheItemItsWhen()
    {
        var soon = Schedule("remind me in 10 minutes");
        Assert.Equal(Today, soon.Date);
        Assert.Equal(new TimeOnly(10, 10), soon.Time);
        Assert.Equal([new Reminder(Before: TimeSpan.Zero)], soon.Reminders);

        var tomorrow = Schedule("remind me tomorrow at 9");
        Assert.Equal(D(10, 29), tomorrow.Date);
        Assert.Equal(new TimeOnly(9, 0), tomorrow.Time);

        // One that counts from the item's time leaves it undated, for
        // the Add box to refuse.
        Assert.Null(Schedule("remind me 10 minutes before").Date);
    }

    [Fact]
    public void AReminderAndAPriorityInOneConcept()
    {
        var meta = Add("remind me high priority")!;
        Assert.Equal([new Reminder(Before: TimeSpan.Zero)], meta.Reminders);
        Assert.Equal(Priority.High, meta.Priority);
    }

    // ── Query words ──

    [Fact]
    public void QueryWords()
    {
        Assert.True(Query("overdue")!.Overdue);
        Assert.True(Query("archived")!.Archived);
        Assert.True(Query("done")!.Archived);
        Assert.Equal((D(10, 26), D(11, 2)), Query("this week")!.Range);
        Assert.Equal((D(11, 2), D(11, 9)), Query("next week")!.Range);
        Assert.Equal((D(10, 1), D(11, 1)), Query("this month")!.Range);
        Assert.Equal((D(10, 31), D(11, 2)), Query("this weekend")!.Range);
        Assert.Null(Add("archived"));
    }

    // ── Spelling ──

    [Theory]
    [InlineData("tomorow", "tomorrow")]
    [InlineData("tommorow", "tomorrow")]
    [InlineData("tommorrow", "tomorrow")]
    [InlineData("tomorrw", "tomorrow")]
    [InlineData("tmrw", "tomorrow")]
    [InlineData("yestoday", "yesterday")]
    [InlineData("wensday", "wednesday")]
    [InlineData("wendsday", "wednesday")]
    [InlineData("wednsday", "wednesday")]
    [InlineData("teusday", "tuesday")]
    [InlineData("chewsday", "tuesday")]
    [InlineData("thirsday", "thursday")]
    [InlineData("fryday", "friday")]
    [InlineData("saterday", "saturday")]
    [InlineData("munday", "monday")]
    [InlineData("febuary", "february")]
    [InlineData("priorety", "priority")]
    [InlineData("hihg", "high")]
    [InlineData("medum", "medium")]
    [InlineData("evry", "every")]
    [InlineData("untill", "until")]
    [InlineData("remnd", "remind")]
    public void Misspellings(string typed, string meant)
    {
        Assert.Equal(meant, Parser.Speller.Correct(typed));
    }

    [Fact]
    public void MisspelledConceptsParse()
    {
        Assert.Equal(D(10, 29), Add("tomorow")!.Date);
        Assert.Equal(Priority.High, Add("high priorety")!.Priority);
        Assert.Equal(D(2, 3, 2027), Add("febuary 3")!.Date);
        Assert.Equal([DayOfWeek.Wednesday], Add("evry wensday")!.Recurrence!.Days);
    }

    [Fact]
    public void TheDistanceCountsASwapOnce()
    {
        Assert.Equal(1, Spelling.Distance("teh", "the"));
        Assert.Equal(1, Spelling.Distance("tomorow", "tomorrow"));
        Assert.Equal(3, Spelling.Distance("kitten", "sitting"));
    }

    // ── Schedules ──

    [Fact]
    public void ATimeWithNoDateIsTheNextOne()
    {
        Assert.Equal(Today, Schedule("2 pm").Date);
        Assert.Equal(Today.AddDays(1), Schedule("9 am").Date);
    }

    [Fact]
    public void TonightIsEightUnlessATimeIsGiven()
    {
        Assert.Equal(new TimeOnly(20, 0), Schedule("tonight").Time);
        Assert.Equal(new TimeOnly(21, 30), Schedule("tonight", "9:30 pm").Time);
        Assert.Null(Schedule("tonight", "all day").Time);
    }

    [Fact]
    public void ARecurrenceStartsAtItsFirstOccurrence()
    {
        var s = Schedule("every friday", "9 am");
        Assert.Equal(D(10, 30), s.Date);
        Assert.Equal(D(10, 30), s.Recurrence!.Anchor);
        // Today's occurrence has passed at 10 am, so next week's.
        Assert.Equal(D(11, 4), Schedule("every wednesday 9 am").Date);
        Assert.Equal(Today, Schedule("every wednesday 11 am").Date);
        // A start date moves to the rule's first day on or after it.
        Assert.Equal(D(11, 6), Schedule("every friday", "nov 4").Date);
    }

    [Fact]
    public void ASpanGivesItsFirstDayNotPast()
    {
        Assert.Equal(D(11, 2), Schedule("next week").Date);
    }

    [Fact]
    public void CompletingARecurringItemMovesItPastToday()
    {
        var daily = new Schedule { Date = D(10, 20), Recurrence = new Recurrence(Frequency.Daily) { Anchor = D(10, 1) } };
        Assert.Equal(D(10, 29), daily.Advance(Today)!.Date);

        var future = daily with { Date = D(11, 5) };
        Assert.Equal(D(11, 6), future.Advance(Today)!.Date);

        Assert.Null(new Schedule { Date = Today }.Advance(Today));
    }

    [Fact]
    public void ACountRunsOut()
    {
        var s = Schedule("every day 2 times");
        Assert.Equal(2, s.Recurrence!.Count);
        s = s.Advance(Today)!;
        Assert.Equal(1, s.Recurrence!.Count);
        Assert.Null(s.Advance(Today));
    }

    [Fact]
    public void UntilEndsTheSeries()
    {
        var s = Schedule("every day until oct 30");
        Assert.Equal(Today, s.Date);
        s = s.Advance(Today)!;
        Assert.Equal(D(10, 29), s.Date);
        s = s.Advance(D(10, 29))!;
        Assert.Equal(D(10, 30), s.Date);
        Assert.Null(s.Advance(D(10, 30)));
    }

    [Fact]
    public void EveryOtherFridayKeepsItsParity()
    {
        var rule = new Recurrence(Frequency.Weekly, 2) { Days = [DayOfWeek.Friday], Anchor = D(10, 30) };
        Assert.Equal(D(10, 30), rule.Next(D(10, 28)));
        Assert.Equal(D(11, 13), rule.Next(D(10, 31)));
        Assert.Equal(D(11, 27), rule.Next(D(11, 14)));
    }

    [Fact]
    public void AMonthlySeriesOnThe31stClampsAndComesBack()
    {
        var rule = new Recurrence(Frequency.Monthly) { Anchor = D(1, 31) };
        Assert.Equal(D(2, 28), rule.Next(D(2, 1)));
        Assert.Equal(D(3, 31), rule.Next(D(3, 1)));
        Assert.Equal(D(4, 30), rule.Next(D(4, 1)));
    }

    // ── Reading back ──

    [Fact]
    public void TheLine()
    {
        Assert.Equal("something, tomorrow 5 pm medium",
            Reading.Line(["something"], Schedule("tomorrow 5 pm medium"), Priority.Medium, Now));
        Assert.Equal("something, next tuesday low",
            Reading.Line(["something"], Schedule("next tuesday"), Priority.Low, Now));
        Assert.Equal("something, aug 4 2027 high",
            Reading.Line(["something"], Schedule("aug 4 2027"), Priority.High, Now));
        Assert.Equal("a, b", Reading.Line(["a", "b"], global::Lightspeed.Organizer.Schedule.None, Priority.None, Now));
        Assert.Equal("standup, every weekday 9:30 am",
            Reading.Line(["standup"], Schedule("weekdays 9:30 am"), Priority.None, Now));
        Assert.Equal("rent, every month nov 15 until december 2027",
            Reading.Line(["rent"], Schedule("every month", "nov 15", "until december 2027"), Priority.None, Now));
    }

    [Fact]
    public void EveryDateReadsBackToItself()
    {
        for (var ahead = 0; ahead < 800; ahead++)
        {
            var date = Today.AddDays(ahead);
            var read = Reading.Date(date, Today);
            Assert.True(Add(read)?.Date == date, $"{date} read as \"{read}\", which parses as {Add(read)?.Date}");
        }
    }

    [Fact]
    public void EveryTimeReadsBackToItself()
    {
        for (var minutes = 0; minutes < 24 * 60; minutes += 5)
        {
            var time = new TimeOnly(minutes / 60, minutes % 60);
            var read = Reading.Time(time);
            Assert.True(Add(read)?.Time == time, $"{time} read as \"{read}\"");
        }
    }

    [Theory]
    [InlineData("every friday 9 am")]
    [InlineData("every other friday")]
    [InlineData("every monday and thursday")]
    [InlineData("weekdays 9:30 am")]
    [InlineData("every day")]
    [InlineData("every 3 days")]
    [InlineData("every 3 weeks")]
    [InlineData("every month")]
    [InlineData("every other month")]
    [InlineData("every year")]
    [InlineData("every friday until december")]
    [InlineData("every friday until nov 20")]
    [InlineData("every day 4 times")]
    [InlineData("tomorrow 5 pm medium")]
    [InlineData("nov 20 2027 2:15 pm high")]
    public void EveryScheduleReadsBackToItself(string typed)
    {
        var meta = Add(typed)!;
        var schedule = Parser.Schedule([meta], Now);
        var priority = meta.Priority ?? Priority.None;
        var read = Reading.Metadata(schedule, priority, Now);
        var again = Add(read);
        Assert.True(again is not null, $"\"{typed}\" read as \"{read}\", which is content");
        Assert.Equal(schedule, Parser.Schedule([again], Now));
        Assert.Equal(priority, again.Priority ?? Priority.None);
    }
}
