using System.Text.Json.Serialization;

namespace Lightspeed.Core;

/// <summary>A recently used path, most recent first in
/// <see cref="RecencyService.RecentPaths"/>.</summary>
public sealed record RecentPath(string Path, bool IsDirectory);

/// <summary>A frequently used path with its current frecency score
/// (use count decayed by staleness, day-granular integer math).</summary>
public sealed record FrequentPath(string Path, bool IsDirectory, int Score);

/// <summary>
/// Tracks which paths the user opens: a bounded most-recent-first list
/// and a bounded frecency map. Both feed search ranking and the
/// launcher's recent/frequent providers. Path keys compare
/// case-insensitively. All access is single-threaded (the app thread);
/// background search gets snapshots, never the live service.
///
/// Frecency is deliberately coarse: score = times used minus days since
/// last use (staleness capped), on whole days. When the frequent map is
/// full, a first-time path only enters by evicting something that has
/// decayed strictly below a newcomer's score, so an active working set
/// is never churned by one-off opens.
/// </summary>
public sealed class RecencyService
{
    public const int MaxRecent = 500;
    public const int MaxFrequent = 500;
    public const int MaxDecay = 50;

    private readonly Func<int> _today;
    private readonly int _maxRecent;
    private readonly int _maxFrequent;

    private readonly List<RecentPath> _recent = new();
    private readonly Dictionary<string, FrequentSlot> _frequent =
        new(StringComparer.OrdinalIgnoreCase);

    private sealed class FrequentSlot
    {
        public required string Path;
        public required bool IsDirectory;
        public int Count;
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

        var today = _today();
        if (_frequent.TryGetValue(path, out var slot))
        {
            slot.Count++;
            slot.LastDay = today;
            return;
        }

        if (_frequent.Count >= _maxFrequent)
        {
            var (evict, lowest) = LowestScoring(today);
            if (lowest >= 1)
                return;
            _frequent.Remove(evict);
        }
        _frequent[path] = new FrequentSlot
        {
            Path = path,
            IsDirectory = isDirectory,
            Count = 1,
            LastDay = today,
        };
    }

    /// <summary>Most recent first.</summary>
    public IReadOnlyList<RecentPath> RecentPaths => _recent;

    /// <summary>Highest frecency first; ties broken by use count, then
    /// path, so the order is stable.</summary>
    public IReadOnlyList<FrequentPath> FrequentPaths()
    {
        var today = _today();
        return _frequent.Values
            .Select(s => (slot: s, score: Score(s, today)))
            .OrderByDescending(e => e.score)
            .ThenByDescending(e => e.slot.Count)
            .ThenBy(e => e.slot.Path, StringComparer.OrdinalIgnoreCase)
            .Select(e => new FrequentPath(e.slot.Path, e.slot.IsDirectory, e.score))
            .ToList();
    }

    /// <summary>The path's current frecency score, or zero when the
    /// path was never tracked.</summary>
    public int FrecencyScore(string path) =>
        _frequent.TryGetValue(path, out var slot) ? Score(slot, _today()) : 0;

    private static int Score(FrequentSlot slot, int today) =>
        slot.Count - Math.Min(Math.Max(today - slot.LastDay, 0), MaxDecay);

    private (string path, int score) LowestScoring(int today)
    {
        var evict = "";
        var lowest = int.MaxValue;
        foreach (var slot in _frequent.Values)
        {
            var score = Score(slot, today);
            if (score < lowest)
            {
                lowest = score;
                evict = slot.Path;
            }
        }
        return (evict, lowest);
    }

    public RecencySettings ToSettings() => new()
    {
        Recent = _recent
            .Select(r => new RecentEntry { Path = r.Path, IsDirectory = r.IsDirectory })
            .ToList(),
        Frequent = _frequent.Values
            .Select(s => new FrequentEntry
            {
                Path = s.Path,
                IsDirectory = s.IsDirectory,
                Count = s.Count,
                LastDay = s.LastDay,
            })
            .ToList(),
    };

    public static RecencyService FromSettings(RecencySettings settings, Func<int>? today = null)
    {
        var service = new RecencyService(today);
        foreach (var entry in settings.Recent.Take(MaxRecent))
            service._recent.Add(new RecentPath(entry.Path, entry.IsDirectory));
        foreach (var entry in settings.Frequent.Take(MaxFrequent))
            service._frequent[entry.Path] = new FrequentSlot
            {
                Path = entry.Path,
                IsDirectory = entry.IsDirectory,
                Count = entry.Count,
                LastDay = entry.LastDay,
            };
        return service;
    }
}

/// <summary>The persisted shape of <see cref="RecencyService"/>, a
/// settings-store document named "recency".</summary>
public sealed class RecencySettings
{
    public List<RecentEntry> Recent { get; set; } = new();
    public List<FrequentEntry> Frequent { get; set; } = new();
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
    public int Count { get; set; }
    public int LastDay { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(RecencySettings))]
public sealed partial class RecencyJsonContext : JsonSerializerContext
{
}
