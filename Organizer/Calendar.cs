using System.Text.Json.Serialization;

namespace Lightspeed.Organizer;

/// <summary>An item's priority. None is the absence of one, and sorts
/// below Low.</summary>
public enum Priority
{
    None = 0,
    Low = 1,
    Medium = 2,
    High = 3,
}

public enum Frequency
{
    Daily,
    Weekly,
    Monthly,
    Yearly,
}

/// <summary>
/// A recurrence rule: the subset of RFC 5545's RRULE the organizer
/// speaks (frequency, interval, by-day, until, count), anchored to the
/// date of the series' first occurrence. The anchor is what an interval
/// counts from - "every other friday" means the fridays an even number
/// of weeks from the first - and what a monthly or yearly rule takes
/// its day from. Dates are wall dates: a recurring time stays at the
/// same clock time across a change of clocks (docs/organizer.md, section 7).
/// </summary>
public sealed record Recurrence(Frequency Frequency, int Interval = 1)
{
    /// <summary>The weekdays a weekly rule falls on; empty means the
    /// anchor's own weekday.</summary>
    public IReadOnlyList<DayOfWeek> Days { get; init; } = [];

    /// <summary>The first date the series no longer reaches: "until
    /// december" is until 1 December, exclusive.</summary>
    public DateOnly? Until { get; init; }

    /// <summary>Occurrences remaining, the current one included; null
    /// for no limit.</summary>
    public int? Count { get; init; }

    /// <summary>The series' first date, which intervals count from.
    /// Set when an item is scheduled; default until then.</summary>
    public DateOnly Anchor { get; init; }

    public bool Equals(Recurrence? other) =>
        other is not null && Frequency == other.Frequency && Interval == other.Interval
        && Days.SequenceEqual(other.Days) && Until == other.Until && Count == other.Count
        && Anchor == other.Anchor;

    public override int GetHashCode() => HashCode.Combine(Frequency, Interval, Days.Count, Until, Count, Anchor);

    /// <summary>The weekdays a weekly rule actually falls on.</summary>
    [JsonIgnore]
    public IReadOnlyList<DayOfWeek> EffectiveDays => Days.Count > 0 ? Days : [Anchor.DayOfWeek];

    /// <summary>Whether a weekly rule falls on Monday to Friday and
    /// nothing else.</summary>
    [JsonIgnore]
    public bool IsWeekdays => Frequency == Frequency.Weekly && Interval == 1 && Days.Count == 5
        && !Days.Contains(DayOfWeek.Saturday) && !Days.Contains(DayOfWeek.Sunday);

    /// <summary>The first occurrence on or after <paramref name="from"/>,
    /// or null when the series has ended by then.</summary>
    public DateOnly? Next(DateOnly from)
    {
        if (from < Anchor)
            from = Anchor;
        var found = Frequency switch
        {
            Frequency.Daily => NextDaily(from),
            Frequency.Weekly => NextWeekly(from),
            Frequency.Monthly => NextMonthly(from),
            _ => NextYearly(from),
        };
        return Until is { } until && found >= until ? null : found;
    }

    private DateOnly NextDaily(DateOnly from)
    {
        var days = from.DayNumber - Anchor.DayNumber;
        var steps = (days + Interval - 1) / Interval;
        return Anchor.AddDays(steps * Interval);
    }

    private DateOnly NextWeekly(DateOnly from)
    {
        var days = EffectiveDays;
        var anchorWeek = MondayOf(Anchor);
        for (var date = from; ; date = date.AddDays(1))
        {
            var week = (MondayOf(date).DayNumber - anchorWeek.DayNumber) / 7;
            if (week % Interval != 0)
            {
                // Skip to the next week the rule is live in.
                date = MondayOf(date).AddDays(7 * (Interval - week % Interval) - 1);
                continue;
            }
            if (days.Contains(date.DayOfWeek))
                return date;
        }
    }

    private DateOnly NextMonthly(DateOnly from)
    {
        var months = (from.Year - Anchor.Year) * 12 + from.Month - Anchor.Month;
        var step = Math.Max(0, (months + Interval - 1) / Interval) * Interval;
        while (true)
        {
            // AddMonths clamps to the month's length: a series on the
            // 31st falls on the 30th in a 30-day month, and is back on
            // the 31st the month after, since every step counts from
            // the anchor.
            var date = Anchor.AddMonths(step);
            if (date >= from)
                return date;
            step += Interval;
        }
    }

    private DateOnly NextYearly(DateOnly from)
    {
        var step = Math.Max(0, from.Year - Anchor.Year);
        step = (step + Interval - 1) / Interval * Interval;
        while (true)
        {
            var year = Anchor.Year + step;
            var date = new DateOnly(year, Anchor.Month, Math.Min(Anchor.Day, DateTime.DaysInMonth(year, Anchor.Month)));
            if (date >= from)
                return date;
            step += Interval;
        }
    }

    internal static DateOnly MondayOf(DateOnly date) =>
        date.AddDays(-(((int)date.DayOfWeek + 6) % 7));
}

/// <summary>A reminder: some time before the item's time
/// (<see cref="Before"/>, zero for "at the time"), at a clock time
/// (<see cref="At"/>) on the item's date or on a date of its own
/// (<see cref="On"/>), or some time after the item fell overdue
/// (<see cref="After"/>, zero for the moment it does). Any of them may
/// repeat (<see cref="Every"/>) until the item is done or moved;
/// "overdue every day" is the one the grammar makes.</summary>
public sealed record Reminder(TimeSpan? Before = null, TimeOnly? At = null, DateOnly? On = null,
    TimeSpan? After = null, TimeSpan? Every = null)
{
    /// <summary>When an all-day item's reminders count from.</summary>
    public static readonly TimeOnly AllDayBase = new(9, 0);

    /// <summary>Whether it counts from the item falling overdue rather
    /// than from the item's time.</summary>
    [JsonIgnore]
    public bool Overdue => After is not null;

    /// <summary>Whether it needs the item's own date and time to
    /// count from: everything but a clock time on a date of its own.</summary>
    [JsonIgnore]
    public bool Relative => At is null || On is null;

    /// <summary>When the reminder first fires for an occurrence on
    /// <paramref name="date"/> at <paramref name="time"/> (null for
    /// all day), in the item's wall time. An all-day item falls
    /// overdue when its day is over, so its overdue reminders count
    /// from the next morning.</summary>
    public DateTime FiresAt(DateOnly date, TimeOnly? time)
    {
        if (At is { } at)
            return (On ?? date).ToDateTime(at);
        if (After is { } after)
            return (time is { } t ? date.ToDateTime(t) : date.AddDays(1).ToDateTime(AllDayBase)) + after;
        return date.ToDateTime(time ?? AllDayBase) - (Before ?? TimeSpan.Zero);
    }
}

/// <summary>An item's place in time: a date (all day when there is no
/// time), a time, a recurrence, a duration, reminders. Every part is
/// optional; an item with none is undated.</summary>
public sealed record Schedule
{
    public static readonly Schedule None = new();

    public DateOnly? Date { get; init; }
    public TimeOnly? Time { get; init; }
    public Recurrence? Recurrence { get; init; }
    public TimeSpan? Duration { get; init; }
    public IReadOnlyList<Reminder> Reminders { get; init; } = [];

    [JsonIgnore]
    public bool IsDated => Date is not null;

    [JsonIgnore]
    public bool AllDay => Date is not null && Time is null;

    /// <summary>Whether its moment has gone by: a timed item once its
    /// time has, an all-day item once its day is over.</summary>
    public bool IsOverdue(DateTime now) =>
        Date is { } date && (Time is { } time ? date.ToDateTime(time) < now : date < DateOnly.FromDateTime(now));

    /// <summary>When the item is due, for ordering: its time, or the
    /// end of the day for an all-day item, which sorts after the
    /// day's timed items.</summary>
    [JsonIgnore]
    public DateTime? Due => Date?.ToDateTime(Time ?? new TimeOnly(23, 59, 59));

    public bool Equals(Schedule? other) =>
        other is not null && Date == other.Date && Time == other.Time
        && Equals(Recurrence, other.Recurrence) && Duration == other.Duration
        && Reminders.SequenceEqual(other.Reminders);

    public override int GetHashCode() => HashCode.Combine(Date, Time, Recurrence, Duration, Reminders.Count);

    /// <summary>
    /// What completing the item does to its schedule: a recurring item
    /// moves to its next occurrence after today - not after its old
    /// date, so a week of missed dailies leaves no backlog - and the
    /// item stays; anything else returns null, and the item goes to the
    /// archive. A series that has run out returns null too.
    /// </summary>
    public Schedule? Advance(DateOnly today)
    {
        if (Recurrence is not { } rule || Date is not { } date)
            return null;
        if (rule.Count is { } count && count <= 1)
            return null;
        var from = (date > today ? date : today).AddDays(1);
        if (rule.Next(from) is not { } next)
            return null;
        return this with
        {
            Date = next,
            Recurrence = rule.Count is { } c ? rule with { Count = c - 1 } : rule,
        };
    }
}
