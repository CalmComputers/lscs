using Lightspeed.Core;

namespace Lightspeed.Organizer;

/// <summary>
/// Reminders: when they fall due, and firing them from the program's
/// tick, so they are heard with no Organizer open (docs/organizer.md, section 7.1).
/// A reminder is a notification (Core/Notifications.cs): the item is its
/// title, its recurrence and priority its text, and its time the item's,
/// so the shell says how far off that is whenever it is read - which is
/// all of the date and time a reminder needs. Its id
/// names the item and its system, and is kept in step with the item:
/// an edit updates it, and an item completed, deleted, or left without
/// a date takes it away.
///
/// The tick cannot afford to open every system, so the program's
/// settings document keeps each system's next reminder
/// (<see cref="OrganizerSettings.Reminders"/>), rewritten whenever a
/// system is written. The tick reads only that, and opens a system only
/// when something in it is due: through the instance that has it open,
/// or briefly itself. A system another process holds is left to that
/// process. A reminder that fell due while Lightspeed was closed is sent
/// at the next start, and its time says how long ago its item was.
/// </summary>
internal sealed class Reminders
{
    /// <summary>How often the tick looks, in wall-clock time.</summary>
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(10);

    private readonly Func<DateTime> _clock;
    private readonly IReadOnlyDictionary<string, OrganizerProgram.Instance> _open;
    private DateTime _lastLook = DateTime.MinValue;

    public Reminders(Func<DateTime> clock, IReadOnlyDictionary<string, OrganizerProgram.Instance> open)
    {
        _clock = clock;
        _open = open;
    }

    // ── When ──

    /// <summary>The moment up to which an item's reminders count as
    /// fired: set whenever its schedule is made or moved, so a reminder
    /// already past then is not fired late.</summary>
    private static DateTime Since(Item item) => item.RemindedThrough ?? item.Created;

    /// <summary>When an item's next reminder fires after
    /// <paramref name="since"/> for its current occurrence, in this
    /// machine's time, or null for none. Wall times are the item's own
    /// zone's; a repeating reminder steps in wall time, so "overdue
    /// every day" stays at its clock time across a change of clocks.</summary>
    public static DateTime? NextFire(Item item, DateTime since)
    {
        if (item.Archived is not null || item.Schedule.Date is not { } date)
            return null;
        DateTime? next = null;
        foreach (var reminder in item.Schedule.Reminders)
        {
            var wall = reminder.FiresAt(date, item.Schedule.Time);
            var time = ToLocal(wall, item.TimeZone);
            if (time <= since && reminder.Every is { } every && every > TimeSpan.Zero)
            {
                // Straight to the first repeat after since, then on
                // past any the zone conversion left behind.
                var steps = (long)((since - time) / every) + 1;
                time = ToLocal(wall + steps * every, item.TimeZone);
                while (time <= since)
                    time = ToLocal(wall + ++steps * every, item.TimeZone);
            }
            if (time > since && (next is null || time < next))
                next = time;
        }
        return next;
    }

    /// <summary>When the item's current occurrence is, in this
    /// machine's time - an all-day item's at the start of its day -
    /// or null for an item with no date.</summary>
    public static DateTime? EventTime(Item item) =>
        item.Schedule.Date is { } date
            ? ToLocal(date.ToDateTime(item.Schedule.Time ?? TimeOnly.MinValue), item.TimeZone)
            : null;

    private static DateTime ToLocal(DateTime wall, string zone)
    {
        if (zone == TimeZoneInfo.Local.Id)
            return wall;
        try
        {
            var from = TimeZoneInfo.FindSystemTimeZoneById(zone);
            return from.Id == TimeZoneInfo.Local.Id
                ? wall
                : TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(wall, DateTimeKind.Unspecified), from, TimeZoneInfo.Local);
        }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException)
        {
            return wall;
        }
    }

    /// <summary>The earliest reminder in a system still to fire, which
    /// may already be past (one missed while closed), with its daily
    /// summary; null for none.</summary>
    public static DateTime? Next(SystemStore store)
    {
        var next = Briefing.Next(store);
        foreach (var item in store.Items)
        {
            // Most items have no reminders; this runs after every change.
            if (item.Schedule.Reminders.Count == 0)
                continue;
            if (NextFire(item, Since(item)) is { } time && (next is null || time < next))
                next = time;
        }
        return next;
    }

    /// <summary>Fire what is due in a store at <paramref name="now"/>:
    /// the notifications to send, each item written with its reminders
    /// marked, and the daily summary when its time has come. A
    /// repeating reminder missed several times is sent once.</summary>
    public static List<Notification> Fire(SystemStore store, DateTime now)
    {
        var due = new List<Notification>();
        foreach (var item in store.Items.ToList())
        {
            if (item.Schedule.Reminders.Count == 0 || NextFire(item, Since(item)) is not { } time || time > now)
                continue;
            item.RemindedThrough = now;
            store.Update(item);
            if (Notification(item, store.Path, now) is { } notification)
                due.Add(notification);
        }
        if (Briefing.Fire(store, now) is { } briefing)
            due.Add(briefing);
        return due;
    }

    // ── Notifications ──

    /// <summary>The reminder for an item, or null for one with no date
    /// left to remind of.</summary>
    public static Notification? Notification(Item item, string system, DateTime now)
    {
        if (EventTime(item) is not { } time || item.Archived is not null)
            return null;
        return new Notification
        {
            Id = Id(item, system),
            Title = string.Join(", ", item.ContentTexts),
            Text = Reading.Extras(item.Schedule, item.Priority, now),
            Time = time,
            DateOnly = item.Schedule.Time is null,
            Argument = Id(item, system),
        };
    }

    /// <summary>"42 C:\...\work.organizer": the item, then its system.</summary>
    private static string Id(Item item, string system) => $"{item.Id} {system}";

    /// <summary>The item and system a reminder's id or argument names;
    /// null for anything else, a daily summary's included.</summary>
    public static (long Item, string System)? Parse(string? id)
    {
        if (id is null || id.IndexOf(' ') is var space && space < 0)
            return null;
        return long.TryParse(id.AsSpan(0, space), out var item) ? (item, id[(space + 1)..]) : null;
    }

    /// <summary>Keep a system's reminders in the shell's list in step
    /// with its items: run after every write.</summary>
    public static void Sync(Shell shell, SystemStore store, DateTime now)
    {
        var center = shell.Notifications;
        foreach (var id in center.IdsOf(OrganizerProgram.ProgramName))
        {
            if (Parse(id) is not var (itemId, system)
                || !string.Equals(system, store.Path, StringComparison.OrdinalIgnoreCase))
                continue;
            var item = store.Items.FirstOrDefault(i => i.Id == itemId);
            if (item is not null && Notification(item, store.Path, now) is { } updated)
                center.Update(OrganizerProgram.ProgramName, updated);
            else
                center.Remove(OrganizerProgram.ProgramName, id);
        }
    }

    // ── The tick ──

    public void Tick(Shell shell)
    {
        var now = _clock();
        if (now - _lastLook < Every && now >= _lastLook)
            return;
        _lastLook = now;
        var index = shell.Settings.Get(OrganizerProgram.SettingsKey, OrganizerJsonContext.Default.OrganizerSettings).Reminders;
        foreach (var (path, next) in index.ToList())
        {
            if (next > now)
                continue;
            if (_open.TryGetValue(path, out var instance))
            {
                foreach (var notification in instance.FireReminders(now))
                    shell.Notifications.Send(OrganizerProgram.ProgramName, notification);
                // A summary writes no item, so nothing else moves the
                // index on.
                Record(index, instance.Store);
                continue;
            }
            if (!File.Exists(path))
            {
                index.Remove(path);
                continue;
            }
            try
            {
                using var store = SystemStore.Open(path);
                foreach (var notification in Fire(store, now))
                    shell.Notifications.Send(OrganizerProgram.ProgramName, notification);
                Record(index, store);
            }
            catch (SystemStoreException)
            {
                // Another Lightspeed has it, and fires it.
            }
        }
    }

    /// <summary>Write a system's next reminder into the index.</summary>
    public static void Record(Dictionary<string, DateTime> index, SystemStore store)
    {
        if (Next(store) is { } next)
            index[store.Path] = next;
        else
            index.Remove(store.Path);
    }
}
