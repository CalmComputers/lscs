using System.Text.Json.Serialization;

namespace Lightspeed.Core;

/// <summary>A remembered pick: what the user chose for a query, often
/// enough to say how often.</summary>
public sealed record LearnedPick(string Key, string Title, string Category, int Count);

/// <summary>
/// The taught associations behind "you asked for this before": picking
/// a search result records query → result, and the same normalized
/// query later surfaces that pick above everything else
/// (<see cref="SearchScoring.LearnedTier"/>). Only results whose action
/// can be rebuilt from their key (paths, programs, and Start menu
/// entries) are learnable.
/// Entries expire after two weeks unused; queries and picks-per-query
/// are capped. App-thread only.
/// </summary>
public sealed class LearnedChoices
{
    public const int MaxQueries = 500;
    public const int MaxPerQuery = 10;
    public const int ExpiryDays = 14;

    private readonly Func<int> _today;
    private readonly Dictionary<string, List<Slot>> _byQuery = new(StringComparer.Ordinal);

    private sealed class Slot
    {
        public required string Key;
        public required string Title;
        public required string Category;
        public int Count;
        public int LastDay;
    }

    public LearnedChoices(Func<int>? today = null) =>
        _today = today ?? RecencyService.TodayDayNumber;

    /// <summary>Lowercased, trimmed, inner whitespace collapsed - the
    /// form queries are compared in.</summary>
    public static string Normalize(string query) => string.Join(' ',
        query.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Records that the query led to the pick. Results whose
    /// key is not a path, a program, or a Start menu entry are ignored
    /// - they could not be rebuilt at recall time.</summary>
    public void Learn(string query, SearchResult picked)
    {
        var normalized = Normalize(query);
        if (normalized.Length == 0)
            return;
        if (!SearchKeys.TryGetPath(picked.Key, out _)
            && !SearchKeys.TryGetProgram(picked.Key, out _)
            && !SearchKeys.TryGetApp(picked.Key, out _))
            return;

        var today = _today();
        if (!_byQuery.TryGetValue(normalized, out var slots))
        {
            if (_byQuery.Count >= MaxQueries)
                EvictOldestQuery();
            _byQuery[normalized] = slots = new List<Slot>();
        }

        if (slots.FirstOrDefault(s => SearchKeys.Comparer.Equals(s.Key, picked.Key)) is { } slot)
        {
            // The pick's spelling wins: a slot learned under another
            // casing of the same path takes this one, since the key is
            // what a recall opens.
            slot.Key = picked.Key;
            slot.Title = picked.Title;
            slot.Count++;
            slot.LastDay = today;
            return;
        }
        if (slots.Count >= MaxPerQuery)
            slots.Remove(slots.MinBy(s => (s.Count, s.LastDay))!);
        slots.Add(new Slot
        {
            Key = picked.Key,
            Title = picked.Title,
            Category = picked.Category,
            Count = 1,
            LastDay = today,
        });
    }

    /// <summary>The unexpired picks for the query, most taught first.</summary>
    public IReadOnlyList<LearnedPick> For(string query)
    {
        var normalized = Normalize(query);
        if (!_byQuery.TryGetValue(normalized, out var slots))
            return Array.Empty<LearnedPick>();

        var today = _today();
        slots.RemoveAll(s => today - s.LastDay > ExpiryDays);
        if (slots.Count == 0)
        {
            _byQuery.Remove(normalized);
            return Array.Empty<LearnedPick>();
        }
        return slots
            .OrderByDescending(s => s.Count)
            .ThenByDescending(s => s.LastDay)
            .Select(s => new LearnedPick(s.Key, s.Title, s.Category, s.Count))
            .ToList();
    }

    private void EvictOldestQuery()
    {
        var oldest = _byQuery.MinBy(pair => pair.Value.Max(s => s.LastDay));
        _byQuery.Remove(oldest.Key);
    }

    public LearnedSettings ToSettings() => new()
    {
        Entries = _byQuery
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .SelectMany(pair => pair.Value.Select(s => new LearnedEntry
            {
                Query = pair.Key,
                Key = s.Key,
                Title = s.Title,
                Category = s.Category,
                Count = s.Count,
                LastDay = s.LastDay,
            }))
            .ToList(),
    };

    public static LearnedChoices FromSettings(LearnedSettings settings, Func<int>? today = null)
    {
        var learned = new LearnedChoices(today);
        var now = learned._today();
        foreach (var entry in settings.Entries)
        {
            if (now - entry.LastDay > ExpiryDays)
                continue;
            if (!learned._byQuery.TryGetValue(entry.Query, out var slots))
            {
                if (learned._byQuery.Count >= MaxQueries)
                    continue;
                learned._byQuery[entry.Query] = slots = new List<Slot>();
            }
            if (slots.Count >= MaxPerQuery)
                continue;
            slots.Add(new Slot
            {
                Key = entry.Key,
                Title = entry.Title,
                Category = entry.Category,
                Count = entry.Count,
                LastDay = entry.LastDay,
            });
        }
        return learned;
    }
}

/// <summary>The persisted shape of <see cref="LearnedChoices"/>, a
/// settings-store document named "learned".</summary>
public sealed class LearnedSettings
{
    public List<LearnedEntry> Entries { get; set; } = new();
}

public sealed class LearnedEntry
{
    public string Query { get; set; } = "";
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public string Category { get; set; } = "";
    public int Count { get; set; }
    public int LastDay { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(LearnedSettings))]
public sealed partial class LearnedJsonContext : JsonSerializerContext
{
}
