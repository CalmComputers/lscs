using System.Globalization;

namespace Lightspeed.Organizer;

/// <summary>
/// How an item is read: its content concepts, then its date, time, and
/// priority, tersely - "something, tomorrow 5 pm medium". A date is
/// read in the parser's own words with the parser's own meanings, so
/// what is heard can be typed back and means the same (docs/organizer.md, section 3.1).
/// </summary>
public static class Reading
{
    private static readonly string[] MonthNames =
        ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    private static readonly string[] FullMonthNames =
        ["january", "february", "march", "april", "may", "june", "july", "august", "september",
         "october", "november", "december"];

    /// <summary>The item's line; an overdue item's ends "overdue", since
    /// "yesterday" alone does not say it is still to do.</summary>
    public static string Line(IEnumerable<string> content, Schedule schedule, Priority priority, DateTime now,
        bool overdue = false)
    {
        var text = string.Join(", ", content);
        var meta = Metadata(schedule, priority, now);
        if (overdue)
            meta = meta.Length == 0 ? "overdue" : $"{meta}, overdue";
        if (meta.Length == 0)
            return text;
        return text.Length == 0 ? meta : $"{text}, {meta}";
    }

    /// <summary>The date, time, recurrence, and priority words, or empty
    /// for an item with none.</summary>
    public static string Metadata(Schedule schedule, Priority priority, DateTime now)
    {
        var today = DateOnly.FromDateTime(now);
        var parts = new List<string>();
        if (schedule.Recurrence is { } rule && schedule.Date is { } next)
        {
            parts.Add(Rule(rule));
            // The next date is said when the rule's words alone would
            // give another: "every month" from today is today, so a
            // series on the 1st says "nov 1"; "every friday" needs
            // nothing more unless this friday is done.
            var fromWords = Parser.Schedule(
                [new Meta { Recurrence = rule with { Anchor = default, Until = null, Count = null }, Time = schedule.Time }],
                now).Date;
            if (fromWords != next)
                parts.Add(Date(next, today));
        }
        else if (schedule.Date is { } date)
            parts.Add(Date(date, today));
        if (schedule.Time is { } time)
            parts.Add(Time(time));
        if (schedule.Recurrence is { Until: { } until })
            parts.Add("until " + Until(until, today));
        if (schedule.Recurrence is { Count: { } count })
            parts.Add(count == 1 ? "1 time" : $"{count} times");
        if (priority != Organizer.Priority.None)
            parts.Add(Priority(priority));
        return string.Join(' ', parts);
    }

    /// <summary>The words beyond the date and time - recurrence and
    /// priority, "every weekday high" - for a reminder, whose time the
    /// shell says itself; empty for none.</summary>
    public static string Extras(Schedule schedule, Priority priority, DateTime now)
    {
        var today = DateOnly.FromDateTime(now);
        var parts = new List<string>();
        if (schedule.Recurrence is { } rule)
        {
            parts.Add(Rule(rule));
            if (rule.Until is { } until)
                parts.Add("until " + Until(until, today));
            if (rule.Count is { } count)
                parts.Add(count == 1 ? "1 time" : $"{count} times");
        }
        if (priority != Organizer.Priority.None)
            parts.Add(Priority(priority));
        return string.Join(' ', parts);
    }

    public static string Priority(Priority priority) => priority switch
    {
        Organizer.Priority.High => "high",
        Organizer.Priority.Medium => "medium",
        Organizer.Priority.Low => "low",
        _ => "",
    };

    /// <summary>
    /// A date as the parser reads it back:
    ///
    ///     days ahead 0          today
    ///     days ahead 1          tomorrow
    ///     days ahead 2 to 6     the weekday name
    ///     days ahead 7 to 13    "next" and the weekday name
    ///     1 day ago             yesterday
    ///     otherwise, this year  month and day ("aug 4")
    ///     otherwise             month, day, and year ("aug 4 2027")
    /// </summary>
    public static string Date(DateOnly date, DateOnly today)
    {
        var ahead = date.DayNumber - today.DayNumber;
        return ahead switch
        {
            0 => "today",
            1 => "tomorrow",
            -1 => "yesterday",
            >= 2 and <= 6 => Weekday(date.DayOfWeek),
            >= 7 and <= 13 => "next " + Weekday(date.DayOfWeek),
            _ when date.Year == today.Year => $"{MonthNames[date.Month - 1]} {date.Day}",
            _ => $"{MonthNames[date.Month - 1]} {date.Day} {date.Year}",
        };
    }

    /// <summary>"5 pm", "5:30 pm", "12 pm" for noon, "12 am" for
    /// midnight.</summary>
    public static string Time(TimeOnly time)
    {
        var hour = time.Hour % 12 == 0 ? 12 : time.Hour % 12;
        var half = time.Hour < 12 ? "am" : "pm";
        return time.Minute == 0 ? $"{hour} {half}" : $"{hour}:{time.Minute:00} {half}";
    }

    public static string Weekday(DayOfWeek day) =>
        CultureInfo.InvariantCulture.DateTimeFormat.GetDayName(day).ToLowerInvariant();

    /// <summary>"every friday", "every other day", "every weekday",
    /// "every 3 months".</summary>
    public static string Rule(Recurrence rule)
    {
        if (rule.IsWeekdays)
            return "every weekday";
        var every = rule.Interval switch
        {
            1 => "every",
            2 => "every other",
            _ => $"every {rule.Interval}",
        };
        var plural = rule.Interval > 2 ? "s" : "";
        return rule.Frequency switch
        {
            Frequency.Daily => $"{every} day{plural}",
            Frequency.Weekly when rule.Interval <= 2 =>
                $"{every} {string.Join(" and ", rule.EffectiveDays.Select(Weekday))}",
            Frequency.Weekly => $"{every} weeks",
            Frequency.Monthly => $"{every} month{plural}",
            _ => $"{every} year{plural}",
        };
    }

    /// <summary>The end of a series: a month by its name when it ends
    /// on the month's first day ("until december"), else the last day
    /// it reaches.</summary>
    private static string Until(DateOnly until, DateOnly today)
    {
        if (until.Day == 1)
        {
            var month = FullMonthNames[until.Month - 1];
            // "until december" is read as the coming one; another year
            // says so.
            var assumed = until.Month > today.Month ? today.Year : today.Year + 1;
            return until.Year == assumed ? month : $"{month} {until.Year}";
        }
        return Date(until.AddDays(-1), today);
    }
}
