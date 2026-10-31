using Lightspeed.Core;

namespace Lightspeed.Organizer;

/// <summary>
/// The daily summary: once a day, at the time a system's settings say,
/// a notification of what is due today and what is overdue - "3 items
/// today and 1 overdue", its text the items themselves, overdue first.
/// A day with nothing due sends nothing. It fires from the same tick
/// and index as reminders (Reminders.cs), and opening it shows the
/// system's agenda.
/// </summary>
internal static class Briefing
{
    private const string Prefix = "summary ";

    /// <summary>"summary C:\...\work.organizer": one per system, so a
    /// day's replaces the last.</summary>
    public static string Id(string system) => Prefix + system;

    /// <summary>The system a summary's id or argument names, or null
    /// for anything else.</summary>
    public static string? Parse(string? id) =>
        id is not null && id.StartsWith(Prefix, StringComparison.Ordinal) ? id[Prefix.Length..] : null;

    /// <summary>The next summary after the last one sent, or null when
    /// the system sends none. A system that has never sent one counts
    /// from when it was opened with summaries on (<see cref="Start"/>).</summary>
    public static DateTime? Next(SystemStore store)
    {
        var settings = store.Settings;
        if (!settings.Summary || settings.SummarizedThrough is not { } since)
            return null;
        var next = since.Date + settings.SummaryTime.ToTimeSpan();
        return next > since ? next : next.AddDays(1);
    }

    /// <summary>Count summaries from now, for a system that has never
    /// sent one: a summary already past today is not sent late.</summary>
    public static void Start(SystemStore store, DateTime now)
    {
        if (store.Settings.SummarizedThrough is not null)
            return;
        store.Settings.SummarizedThrough = now;
        store.SaveSettings();
    }

    /// <summary>The summary when its time has come, marking it sent;
    /// null when it has not, or when nothing is due. One missed on an
    /// earlier day is sent late only once today's time has passed too:
    /// before then, today's is on its way.</summary>
    public static Notification? Fire(SystemStore store, DateTime now)
    {
        if (Next(store) is not { } next || next > now)
            return null;
        store.Settings.SummarizedThrough = now;
        store.SaveSettings();
        if (next.Date < now.Date && TimeOnly.FromDateTime(now) < store.Settings.SummaryTime)
            return null;
        return Summary(store, now);
    }

    /// <summary>What is due today and overdue at <paramref name="now"/>,
    /// as a notification; null for nothing.</summary>
    public static Notification? Summary(SystemStore store, DateTime now)
    {
        var today = DateOnly.FromDateTime(now);
        var live = store.Items.Where(i => i.Archived is null && i.Schedule.Date is not null)
            .OrderBy(i => i.Schedule.Due).ToList();
        var overdue = live.Where(i => i.Schedule.IsOverdue(now)).ToList();
        var due = live.Where(i => i.Schedule.Date == today && !i.Schedule.IsOverdue(now)).ToList();
        if (overdue.Count == 0 && due.Count == 0)
            return null;
        return new Notification
        {
            Id = Id(store.Path),
            Title = Title(due.Count, overdue.Count),
            Text = string.Join("; ", overdue.Concat(due).Select(i => string.Join(", ", i.ContentTexts))),
            Time = now,
            Argument = Id(store.Path),
        };
    }

    /// <summary>"3 items today and 1 overdue", "1 item today", "2 items
    /// overdue".</summary>
    public static string Title(int today, int overdue)
    {
        static string Items(int n) => n == 1 ? "1 item" : $"{n} items";
        if (overdue == 0)
            return $"{Items(today)} today";
        if (today == 0)
            return $"{Items(overdue)} overdue";
        return $"{Items(today)} today and {overdue} overdue";
    }
}
