using System.Globalization;
using System.Reflection;
using System.Text.Json.Serialization;

namespace Lightspeed.Core;

/// <summary>How insistently a program's notifications are told, chosen
/// per program on the Settings screen's Notifications page.</summary>
public enum NotificationLevel
{
    /// <summary>The program sends nothing: what it sends is dropped,
    /// and what it sent before is out of the list.</summary>
    Off,

    /// <summary>Told once, when it arrives.</summary>
    Low,

    /// <summary>Told when it arrives, and again two minutes later if
    /// it is still in the list.</summary>
    High,

    /// <summary>Told when it arrives, then every five seconds until it
    /// is opened, dismissed, or snoozed.</summary>
    Urgent,
}

/// <summary>What a program sends. Plain data, so it crosses into the
/// shell and back out to a later generation of the program after a
/// reload (section 4.7).</summary>
public sealed record Notification
{
    /// <summary>The program's own identity for it: sending again under
    /// the same id replaces it, and the program updates or removes it
    /// by the id.</summary>
    public required string Id { get; init; }

    public required string Title { get; init; }

    /// <summary>Said after the title; empty for nothing.</summary>
    public string Text { get; init; } = "";

    /// <summary>When it is about: what "2 minutes ago" or "in 10
    /// minutes" is counted from, worked out each time it is read, so
    /// it is never stale. A reminder gives the time of the thing it
    /// reminds of, which is in the future. Null is when it was sent.</summary>
    public DateTime? Time { get; init; }

    /// <summary>Whether only the day of <see cref="Time"/> matters
    /// ("tomorrow"), not the hour.</summary>
    public bool DateOnly { get; init; }

    /// <summary>The program's own payload, handed back when the user
    /// opens it: what to show, in the program's own words.</summary>
    public string? Argument { get; init; }
}

/// <summary>A notification in the list: what was sent, by whom, and
/// where it is in being told.</summary>
public sealed class PostedNotification
{
    public string Program { get; set; } = "";
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTime Time { get; set; }
    public bool DateOnly { get; set; }
    public string? Argument { get; set; }

    /// <summary>When it arrived - or came back from a snooze - which
    /// is what "newest" means in the list.</summary>
    public DateTime Received { get; set; }

    /// <summary>When it is next told; null when it will not be again.</summary>
    public DateTime? NextAlert { get; set; }

    /// <summary>Out of the list until then, when it arrives again.</summary>
    public DateTime? SnoozedUntil { get; set; }

    /// <summary>The program's view of it, as it would send it.</summary>
    public Notification ToNotification() => new()
    {
        Id = Id,
        Title = Title,
        Text = Text,
        Time = Time,
        DateOnly = DateOnly,
        Argument = Argument,
    };

    internal void Take(Notification notification, DateTime now)
    {
        Id = notification.Id;
        Title = notification.Title;
        Text = notification.Text;
        Time = notification.Time ?? now;
        DateOnly = notification.DateOnly;
        Argument = notification.Argument;
    }
}

/// <summary>One program's choices: how insistent, which sound, how
/// loud.</summary>
public sealed class ProgramNotificationSettings
{
    public NotificationLevel Level { get; set; } = NotificationLevel.Low;

    /// <summary>A name from <see cref="NotificationSounds.Names"/>, or
    /// <see cref="NotificationSounds.None"/>.</summary>
    public string Sound { get; set; } = NotificationSounds.Default;

    /// <summary>0 to 100.</summary>
    public int Volume { get; set; } = 80;
}

/// <summary>The shell's notifications document: the general options
/// and each program's choices, keyed by program name.</summary>
public sealed class NotificationSettings
{
    public const string Key = "notifications";

    public Dictionary<string, ProgramNotificationSettings> Programs { get; set; } =
        new(StringComparer.Ordinal);

    /// <summary>Whether the quick notifications command opens the first
    /// notification; off, it goes to the list with the first under the
    /// cursor.</summary>
    public bool QuickOpens { get; set; }

    /// <summary>How long a snooze lasts.</summary>
    public int SnoozeMinutes { get; set; } = 10;

    /// <summary>Notifications still arrive, silently.</summary>
    public bool DoNotDisturb { get; set; }
}

/// <summary>The list itself, kept so it outlives the process: an
/// urgent notification not yet opened is still urgent at the next
/// start.</summary>
public sealed class NotificationList
{
    public const string Key = "notification-list";

    public List<PostedNotification> Items { get; set; } = new();
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(NotificationSettings))]
[JsonSerializable(typeof(NotificationList))]
public sealed partial class NotificationJsonContext : JsonSerializerContext
{
}

/// <summary>The sounds a notification can make: the shell's set, built
/// into Core and written out to the profile on first use, since the
/// audio engine plays files.</summary>
public static class NotificationSounds
{
    public const string None = "None";
    public const string Default = "Bling";

    private static readonly (string Name, string File)[] Catalogue =
    [
        ("Bling", "bling.ogg"),
        ("Cute", "cute.ogg"),
        ("Penthouse", "penthouse.ogg"),
        ("Retro whoosh", "retro-whoosh.ogg"),
        ("Transmit", "transmit.ogg"),
        ("Transmit 2", "transmit-2.ogg"),
    ];

    /// <summary>The sounds by name, in the order the Settings page
    /// lists them, after <see cref="None"/>.</summary>
    public static IReadOnlyList<string> Names { get; } = Catalogue.Select(entry => entry.Name).ToArray();

    /// <summary>The file for a sound, written into
    /// <paramref name="folder"/> if it is not there already; null for
    /// <see cref="None"/>, a name not in the set, or a folder that
    /// cannot be written.</summary>
    public static string? PathOf(string name, string folder)
    {
        var file = Catalogue.FirstOrDefault(entry => entry.Name == name).File;
        if (file is null)
            return null;
        var path = Path.Combine(folder, file);
        try
        {
            using var resource = Assembly.GetExecutingAssembly()
                .GetManifestResourceStream("Lightspeed.Core.Sounds." + file);
            if (resource is null)
                return null;
            if (!File.Exists(path) || new FileInfo(path).Length != resource.Length)
            {
                Directory.CreateDirectory(folder);
                using var output = File.Create(path);
                resource.CopyTo(output);
            }
            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>
/// The shell's notifications: what programs send, kept in one list that
/// Home shows, told aloud as each program's level says, and opened back
/// into the program that sent it. Single-threaded, on the app thread.
///
/// A program sends under an id of its own; sending again under it
/// replaces the old one and is told as new. <see cref="Update"/> changes
/// one in place without telling it again, and <see cref="Remove"/> takes
/// it away; both do nothing when the id is not in the list. The center
/// holds data only - nothing of a program's is kept but strings - so it
/// pins no program's assembly (section 4.7).
/// </summary>
public sealed class NotificationCenter
{
    /// <summary>The bus the sounds play on.</summary>
    public const string AudioOwner = "Notifications";

    private static readonly TimeSpan HighRepeat = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan UrgentRepeat = TimeSpan.FromSeconds(5);

    private readonly Shell _shell;
    private readonly NotificationList _list;

    public NotificationCenter(Shell shell)
    {
        _shell = shell;
        Settings = shell.Settings.Get(NotificationSettings.Key, NotificationJsonContext.Default.NotificationSettings);
        _list = shell.Settings.Get(NotificationList.Key, NotificationJsonContext.Default.NotificationList);
    }

    /// <summary>The general options and each program's choices. Change
    /// a program's through <see cref="SetLevel"/>, <see cref="SetSound"/>,
    /// and <see cref="SetVolume"/>.</summary>
    public NotificationSettings Settings { get; }

    /// <summary>Advances whenever what the list shows changes: Home
    /// polls it rather than subscribing (section 4.7).</summary>
    public long Version { get; private set; }

    private DateTime Now => _shell.Clock();

    /// <summary>A program's choices; the defaults for a program that
    /// has made none.</summary>
    public ProgramNotificationSettings For(string program) =>
        Settings.Programs.TryGetValue(program, out var chosen) ? chosen : new ProgramNotificationSettings();

    private ProgramNotificationSettings Choose(string program)
    {
        if (!Settings.Programs.TryGetValue(program, out var chosen))
            Settings.Programs[program] = chosen = new ProgramNotificationSettings();
        return chosen;
    }

    public void SetLevel(string program, NotificationLevel level)
    {
        Choose(program).Level = level;
        Version++;
    }

    public void SetSound(string program, string sound) => Choose(program).Sound = sound;

    public void SetVolume(string program, int volume) => Choose(program).Volume = Math.Clamp(volume, 0, 100);

    public bool DoNotDisturb
    {
        get => Settings.DoNotDisturb;
        set => Settings.DoNotDisturb = value;
    }

    // ── What programs do ──

    /// <summary>Send a notification, told as the program's level says.
    /// One already in the list under the same id is replaced. With the
    /// program's level off, nothing happens.</summary>
    public void Send(string program, Notification notification)
    {
        if (For(program).Level == NotificationLevel.Off)
            return;
        var now = Now;
        _list.Items.RemoveAll(entry => Is(entry, program, notification.Id));
        var posted = new PostedNotification { Program = program, Received = now };
        posted.Take(notification, now);
        _list.Items.Add(posted);
        Version++;
        Arrive(posted, now);
    }

    /// <summary>Change a notification in place, without telling it
    /// again; nothing when the id is not in the list.</summary>
    public void Update(string program, Notification notification)
    {
        if (Find(program, notification.Id) is not { } posted)
            return;
        var before = posted.ToNotification();
        posted.Take(notification, posted.Time);
        if (posted.ToNotification() != before)
            Version++;
    }

    /// <summary>Take a notification away; nothing when the id is not
    /// in the list.</summary>
    public void Remove(string program, string id)
    {
        if (_list.Items.RemoveAll(entry => Is(entry, program, id)) > 0)
            Version++;
    }

    /// <summary>Whether the program has a notification under the id in
    /// the list, snoozed ones included.</summary>
    public bool Contains(string program, string id) => Find(program, id) is not null;

    /// <summary>The ids the program has in the list, snoozed ones
    /// included - for a program keeping its notifications in step with
    /// its own data.</summary>
    public IReadOnlyList<string> IdsOf(string program) =>
        _list.Items.Where(entry => entry.Program == program).Select(entry => entry.Id).ToList();

    // ── What the user does ──

    /// <summary>The list as Home shows it: urgent first, then high,
    /// then low, newest first within each; snoozed notifications and
    /// those of a program turned off are left out.</summary>
    public IReadOnlyList<PostedNotification> Visible => _list.Items
        .Where(entry => entry.SnoozedUntil is null && For(entry.Program).Level != NotificationLevel.Off)
        .OrderByDescending(entry => For(entry.Program).Level)
        .ThenByDescending(entry => entry.Received)
        .ToList();

    /// <summary>The most recently arrived of <see cref="Visible"/>.</summary>
    public PostedNotification? Newest => Visible.MaxBy(entry => entry.Received);

    public void Dismiss(PostedNotification posted)
    {
        if (_list.Items.Remove(posted))
            Version++;
    }

    /// <summary>Dismiss every notification, snoozed ones too.</summary>
    public void Clear()
    {
        if (_list.Items.Count == 0)
            return;
        _list.Items.Clear();
        Version++;
    }

    /// <summary>Out of the list for <see cref="NotificationSettings.SnoozeMinutes"/>,
    /// then back, told as if it had just arrived.</summary>
    public void Snooze(PostedNotification posted)
    {
        posted.SnoozedUntil = Now.AddMinutes(Math.Max(1, Settings.SnoozeMinutes));
        posted.NextAlert = null;
        Version++;
    }

    /// <summary>Open a notification: it leaves the list and goes back
    /// to its program, which takes the user to what it is about (<see
    /// cref="Shell.OpenNotification"/>). False, with the reason said,
    /// when the program is not there to take it or failed to start;
    /// the notification then stays.</summary>
    public bool Open(PostedNotification posted)
    {
        if (_shell.Definitions.FirstOrDefault(d => d.Name == posted.Program) is not { } definition)
        {
            _shell.Announce($"{posted.Program} is not available");
            return false;
        }
        Dismiss(posted);
        if (_shell.OpenNotification(definition, posted.ToNotification()))
            return true;
        // The program failed to start, which was announced: keep it.
        _list.Items.Add(posted);
        Version++;
        return false;
    }

    // ── Telling ──

    /// <summary>How a notification is read, in the list and aloud:
    /// "Organizer, 2 minutes ago, physics lecture, today 2 pm". Brief
    /// leaves out the text, for an urgent notification's repeats.</summary>
    public string Line(PostedNotification posted, bool brief = false)
    {
        var line = $"{posted.Program}, {When(posted.Time, posted.DateOnly, Now)}, {posted.Title}";
        return brief || posted.Text.Length == 0 ? line : $"{line}, {posted.Text}";
    }

    /// <summary>The shell's per-iteration tick: snoozes that ran out
    /// arrive again, and repeats that are due are told.</summary>
    internal void Tick()
    {
        if (_list.Items.Count == 0)
            return;
        var now = Now;
        foreach (var posted in _list.Items.ToList())
        {
            if (posted.SnoozedUntil is { } until)
            {
                if (until > now)
                    continue;
                posted.SnoozedUntil = null;
                posted.Received = now;
                Version++;
                Arrive(posted, now);
                continue;
            }
            if (posted.NextAlert is not { } due || due > now)
                continue;
            var level = For(posted.Program).Level;
            posted.NextAlert = level == NotificationLevel.Urgent ? now + UrgentRepeat : null;
            if (level is NotificationLevel.High or NotificationLevel.Urgent)
                Tell(posted, brief: level == NotificationLevel.Urgent);
        }
    }

    private void Arrive(PostedNotification posted, DateTime now)
    {
        var level = For(posted.Program).Level;
        posted.NextAlert = level switch
        {
            NotificationLevel.High => now + HighRepeat,
            NotificationLevel.Urgent => now + UrgentRepeat,
            _ => null,
        };
        Tell(posted, brief: false);
    }

    /// <summary>The sound and the line - neither while do not disturb
    /// is on, though the schedule moves on regardless, so a repeat
    /// missed under it is not made up afterwards.</summary>
    private void Tell(PostedNotification posted, bool brief)
    {
        if (Settings.DoNotDisturb)
            return;
        Play(For(posted.Program));
        _shell.Announce(Line(posted, brief));
    }

    /// <summary>Play a program's sound at its volume - an alert, or the
    /// Settings page letting the user hear a choice.</summary>
    public void Play(ProgramNotificationSettings chosen)
    {
        if (SoundPath(chosen.Sound) is not { } path || chosen.Volume == 0)
            return;
        try
        {
            _shell.Audio.PlayOneShot(AudioOwner, path, volume: chosen.Volume / 100f);
        }
        catch (Exception)
        {
            // No device, or a file it will not open: the line is still
            // said, which is what matters.
        }
    }

    /// <summary>Where a sound's file is, written out on first use; null
    /// for none.</summary>
    public string? SoundPath(string sound) =>
        NotificationSounds.PathOf(sound, Path.Combine(_shell.Settings.DataPath, NotificationSettings.Key, "sounds"));

    private PostedNotification? Find(string program, string id) =>
        _list.Items.FirstOrDefault(entry => Is(entry, program, id));

    private static bool Is(PostedNotification entry, string program, string id) =>
        entry.Program == program && entry.Id == id;

    // ── Time ──

    private static readonly string[] MonthNames =
        ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    /// <summary>
    /// When a notification is about, from <paramref name="now"/>:
    ///
    ///     within a minute either way    now
    ///     within the hour               5 minutes ago, in 10 minutes
    ///     today otherwise               2:29 pm
    ///     another day                   the day, then the time
    ///
    /// and the day alone for a date-only notification. A day is today,
    /// yesterday, tomorrow, the weekday name within six days either way,
    /// else the month and day ("oct 27"), with the year when it is not
    /// this one. Minutes count whole ones gone by, or still to come, so
    /// a reminder fired a quarter of an hour ahead says "in 15 minutes"
    /// for the whole of its first minute.
    /// </summary>
    public static string When(DateTime time, bool dateOnly, DateTime now)
    {
        var days = DateOnly.FromDateTime(time).DayNumber - DateOnly.FromDateTime(now).DayNumber;
        if (dateOnly)
            return Day(time, days, now);
        var delta = time - now;
        var minutes = delta >= TimeSpan.Zero
            ? (int)Math.Ceiling(delta.TotalMinutes)
            : (int)Math.Floor(-delta.TotalMinutes);
        if (delta > TimeSpan.FromMinutes(-1) && delta < TimeSpan.FromMinutes(1))
            return "now";
        if (minutes < 60)
        {
            var unit = minutes == 1 ? "minute" : "minutes";
            return delta > TimeSpan.Zero ? $"in {minutes} {unit}" : $"{minutes} {unit} ago";
        }
        return days == 0 ? Clock(time) : $"{Day(time, days, now)} {Clock(time)}";
    }

    private static string Day(DateTime time, int days, DateTime now) => days switch
    {
        0 => "today",
        1 => "tomorrow",
        -1 => "yesterday",
        >= -6 and <= 6 => CultureInfo.InvariantCulture.DateTimeFormat.GetDayName(time.DayOfWeek).ToLowerInvariant(),
        _ when time.Year == now.Year => $"{MonthNames[time.Month - 1]} {time.Day}",
        _ => $"{MonthNames[time.Month - 1]} {time.Day} {time.Year}",
    };

    /// <summary>"5 pm", "5:30 pm", "12 pm" for noon, "12 am" for
    /// midnight.</summary>
    private static string Clock(DateTime time)
    {
        var hour = time.Hour % 12 == 0 ? 12 : time.Hour % 12;
        var half = time.Hour < 12 ? "am" : "pm";
        return time.Minute == 0 ? $"{hour} {half}" : $"{hour}:{time.Minute:00} {half}";
    }
}
