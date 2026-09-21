using System.Text.Json.Serialization;

namespace Lightspeed.Core;

/// <summary>A recently used path, most recent first in
/// <see cref="RecencyService.RecentPaths"/>.</summary>
public sealed record RecentPath(string Path, bool IsDirectory);

/// <summary>A frequently used path with its current frecency score
/// (see <see cref="RecencyService"/>).</summary>
public sealed record FrequentPath(string Path, bool IsDirectory, double Score);

/// <summary>
/// Tracks what the user opens: a bounded most-recent-first list of
/// paths, a bounded frecency map of paths, and a bounded frecency map
/// of launches - programs started by name, keyed as search keys are
/// (<see cref="SearchKeys"/>). All three feed search ranking. Path and
/// launch keys compare case-insensitively. All access is
/// single-threaded (the app thread); background search gets snapshots,
/// never the live service.
///
/// A frecency score is the sum, over every use, of one half to the
/// power of that use's age in half-lives:
///
///     score = sum over uses of 2^(-age in days / HalfLifeDays)
///
/// so a use today is worth 1, one a fortnight ago a half, one two
/// months ago next to nothing. It is kept as one number and the day it
/// was true: decay it to today, add 1. It needs no history and bounds
/// itself - something used once every day levels off near
/// 1 / (1 - 2^(-1/14)), about 20 - which is what lets
/// <see cref="SearchScoring.Frecency"/> turn it into a bonus on a fixed
/// scale. Whole days, so every use within one day counts in full.
///
/// When a map is full, a first-time entry only gets in by evicting
/// something that has decayed strictly below a newcomer's score, so an
/// active working set is never churned by one-off opens. An entry
/// decayed below <see cref="Forgotten"/> is dropped when the settings
/// are next loaded, and not listed meanwhile.
/// </summary>
public sealed class RecencyService
{
    public const int MaxRecent = 500;
    public const int MaxFrequent = 500;
    public const int MaxLaunches = 500;
    public const int HalfLifeDays = 14;

    /// <summary>One use, a month and a half ago.</summary>
    public const double Forgotten = 0.1;

    /// <summary>What a use count from before scores decayed is worth at
    /// most: about where daily use levels off.</summary>
    private const int MigratedCeiling = 20;

    private readonly Func<int> _today;
    private readonly int _maxRecent;
    private readonly int _maxFrequent;

    private readonly List<RecentPath> _recent = new();
    private readonly Dictionary<string, Slot> _frequent = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Slot> _launches = new(SearchKeys.Comparer);

    private sealed class Slot
    {
        public required string Key;
        public bool IsDirectory;

        /// <summary>The score as of <see cref="LastDay"/>.</summary>
        public double Score;
        public int LastDay;
    }

    /// <summary>Today as a whole-day number. The default is UTC
    /// calendar days; tests inject their own.</summary>
    public static int TodayDayNumber() => DateOnly.FromDateTime(DateTime.UtcNow).DayNumber;

    public RecencyService(Func<int>? today = null, int maxRecent = MaxRecent, int maxFrequent = MaxFrequent)
    {
        _today = today ?? TodayDayNumber;
        _maxRecent = maxRecent;
        _maxFrequent = maxFrequent;
    }

    /// <summary>Records a use of the path, updating both the recent
    /// list and the frecency map.</summary>
    public void Touch(string path, bool isDirectory)
    {
        _recent.RemoveAll(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase));
        _recent.Insert(0, new RecentPath(path, isDirectory));
        if (_recent.Count > _maxRecent)
            _recent.RemoveAt(_recent.Count - 1);

        Record(_frequent, _maxFrequent, path, isDirectory);
    }

    /// <summary>Records that the user started something by name: a
    /// program or a Start menu entry, by its search key. A program
    /// spawned to open a file is not a launch - that is the file's use,
    /// and <see cref="Touch"/> has it.</summary>
    public void TouchLaunch(string key) => Record(_launches, MaxLaunches, key, false);

    private void Record(Dictionary<string, Slot> map, int max, string key, bool isDirectory)
    {
        var today = _today();
        if (map.TryGetValue(key, out var slot))
        {
            slot.Score = Decayed(slot, today) + 1;
            slot.LastDay = today;
            return;
        }

        if (map.Count >= max)
        {
            var lowest = map.Values.MinBy(s => Decayed(s, today))!;
            if (Decayed(lowest, today) >= 1)
                return;
            map.Remove(lowest.Key);
        }
        map[key] = new Slot { Key = key, IsDirectory = isDirectory, Score = 1, LastDay = today };
    }

    /// <summary>Most recent first.</summary>
    public IReadOnlyList<RecentPath> RecentPaths => _recent;

    /// <summary>Highest frecency first, ties by path, so the order is
    /// stable. Forgotten paths are left out.</summary>
    public IReadOnlyList<FrequentPath> FrequentPaths()
    {
        var today = _today();
        return _frequent.Values
            .Select(s => new FrequentPath(s.Key, s.IsDirectory, Decayed(s, today)))
            .Where(p => p.Score >= Forgotten)
            .OrderByDescending(p => p.Score)
            .ThenBy(p => p.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The path's current frecency score, or zero when the
    /// path was never tracked.</summary>
    public double FrecencyScore(string path) =>
        _frequent.TryGetValue(path, out var slot) ? Decayed(slot, _today()) : 0;

    /// <summary>The launch key's current frecency score, or zero when
    /// it was never launched by name.</summary>
    public double LaunchScore(string key) =>
        _launches.TryGetValue(key, out var slot) ? Decayed(slot, _today()) : 0;

    private static double Decayed(Slot slot, int today) =>
        slot.Score * Math.Pow(0.5, Math.Max(today - slot.LastDay, 0) / (double)HalfLifeDays);

    public RecencySettings ToSettings() => new()
    {
        Recent = _recent
            .Select(r => new RecentEntry { Path = r.Path, IsDirectory = r.IsDirectory })
            .ToList(),
        Frequent = _frequent.Values
            .Select(s => new FrequentEntry
            {
                Path = s.Key,
                IsDirectory = s.IsDirectory,
                Score = s.Score,
                LastDay = s.LastDay,
            })
            .ToList(),
        Launches = _launches.Values
            .OrderBy(s => s.Key, StringComparer.Ordinal)
            .Select(s => new LaunchEntry { Key = s.Key, Score = s.Score, LastDay = s.LastDay })
            .ToList(),
    };

    public static RecencyService FromSettings(RecencySettings settings, Func<int>? today = null)
    {
        var service = new RecencyService(today);
        var now = service._today();
        foreach (var entry in settings.Recent.Take(MaxRecent))
            service._recent.Add(new RecentPath(entry.Path, entry.IsDirectory));
        foreach (var entry in settings.Frequent)
        {
            // A document from before scores decayed holds a use count.
            var score = entry.Score > 0 ? entry.Score : Math.Min(entry.Count, MigratedCeiling);
            Restore(service._frequent, MaxFrequent, now, new Slot
            {
                Key = entry.Path,
                IsDirectory = entry.IsDirectory,
                Score = score,
                LastDay = entry.LastDay,
            });
        }
        foreach (var entry in settings.Launches)
            Restore(service._launches, MaxLaunches, now, new Slot
            {
                Key = entry.Key,
                Score = entry.Score,
                LastDay = entry.LastDay,
            });
        return service;
    }

    private static void Restore(Dictionary<string, Slot> map, int max, int today, Slot slot)
    {
        if (map.Count < max && Decayed(slot, today) >= Forgotten)
            map[slot.Key] = slot;
    }
}

/// <summary>The persisted shape of <see cref="RecencyService"/>, a
/// settings-store document named "recency".</summary>
public sealed class RecencySettings
{
    public List<RecentEntry> Recent { get; set; } = new();
    public List<FrequentEntry> Frequent { get; set; } = new();
    public List<LaunchEntry> Launches { get; set; } = new();
}

public sealed class RecentEntry
{
    public string Path { get; set; } = "";
    public bool IsDirectory { get; set; }
}

public sealed class FrequentEntry
{
    public string Path { get; set; } = "";
    public bool IsDirectory { get; set; }
    public double Score { get; set; }
    public int LastDay { get; set; }

    /// <summary>The use count a document held before scores decayed;
    /// read once, never written.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Count { get; set; }
}

public sealed class LaunchEntry
{
    public string Key { get; set; } = "";
    public double Score { get; set; }
    public int LastDay { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(RecencySettings))]
public sealed partial class RecencyJsonContext : JsonSerializerContext
{
}
