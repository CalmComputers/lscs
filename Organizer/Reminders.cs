using Lightspeed.Core;

namespace Lightspeed.Organizer;

/// <summary>
/// Reminders: when they fall due, and firing them from the program's
/// tick, so they are heard with no Organizer open (the knowledge base's
/// projects/organizer.md, section 7.1).
///
/// The tick cannot afford to open every system, so the program's
/// settings document keeps each system's next reminder
/// (<see cref="OrganizerSettings.Reminders"/>), rewritten whenever a
/// system is written. The tick reads only that, and opens a system only
/// when something in it is due: through the instance that has it open,
/// or briefly itself. A system another process holds is left to that
/// process. A reminder that fell due while Lightspeed was closed is said
/// at the next start, as missed.
/// </summary>
internal sealed class Reminders
{
    /// <summary>How often the tick looks, in wall-clock time.</summary>
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(10);

    /// <summary>A reminder this late when it fires was missed.</summary>
    private static readonly TimeSpan Late = TimeSpan.FromMinutes(2);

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

    /// <summary>When an item's reminders fire for its current
    /// occurrence, in this machine's time. Wall times are the item's own
    /// zone's.</summary>
    public static IEnumerable<DateTime> FireTimes(Item item)
    {
        if (item.Archived is not null || item.Schedule.Date is not { } date)
            yield break;
        foreach (var reminder in item.Schedule.Reminders)
            yield return ToLocal(reminder.FiresAt(date, item.Schedule.Time), item.TimeZone);
    }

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
    /// may already be past (one missed while closed); null for none.</summary>
    public static DateTime? Next(IEnumerable<Item> items)
    {
        DateTime? next = null;
        foreach (var item in items)
        {
            // Most items have no reminders; this runs after every change.
            if (item.Schedule.Reminders.Count == 0)
                continue;
            var since = Since(item);
            foreach (var time in FireTimes(item))
                if (time > since && (next is null || time < next))
                    next = time;
        }
        return next;
    }

    /// <summary>Fire what is due in a store at <paramref name="now"/>:
    /// the lines to speak, each item written with its reminders marked.</summary>
    public static List<string> Fire(SystemStore store, DateTime now)
    {
        var said = new List<string>();
        foreach (var item in store.Items.ToList())
        {
            var since = Since(item);
            var due = FireTimes(item).Where(t => t > since && t <= now).ToList();
            if (due.Count == 0)
                continue;
            var line = Reading.Line(item.ContentTexts, item.Schedule, item.Priority, now);
            said.Add(now - due.Max() > Late ? $"Missed reminder, {line}" : $"Reminder, {line}");
            item.RemindedThrough = now;
            store.Update(item);
        }
        return said;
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
                foreach (var line in instance.FireReminders(now))
                    shell.Announce(line);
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
                foreach (var line in Fire(store, now))
                    shell.Announce(line);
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
        if (Next(store.Items) is { } next)
            index[store.Path] = next;
        else
            index.Remove(store.Path);
    }
}
