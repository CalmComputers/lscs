namespace Lightspeed.Core;

/// <summary>Surfaces what the user taught for this exact query, above
/// everything else. A pick whose path no longer exists (or whose
/// program is gone) is announced as unavailable, never activated.
/// Runs first: its key claims win the pool's dedupe.</summary>
public sealed class LearnedProvider : ISearchProvider
{
    private readonly LearnedChoices _learned;
    private readonly IReadOnlyList<ProgramDefinition> _programs;
    private readonly Func<string, bool> _pathExists;

    public LearnedProvider(
        LearnedChoices learned,
        IReadOnlyList<ProgramDefinition> programs,
        Func<string, bool>? pathExists = null)
    {
        _learned = learned;
        _programs = programs;
        _pathExists = pathExists ?? (path => File.Exists(path) || Directory.Exists(path));
    }

    public IEnumerable<SearchResult> Search(string query)
    {
        if (LearnedChoices.Normalize(query).Length == 0)
            yield break;
        foreach (var pick in _learned.For(query))
        {
            var action = Rebuild(pick.Key);
            yield return new SearchResult(
                pick.Key, pick.Title,
                action is null ? "unavailable" : pick.Category,
                SearchScoring.LearnedTier + pick.Count,
                action);
        }
    }

    private SearchAction? Rebuild(string key)
    {
        if (SearchKeys.TryGetPath(key, out var path))
            return _pathExists(path) ? new SearchAction.OpenPath(path) : null;
        if (SearchKeys.TryGetProgram(key, out var name))
            return _programs.Any(p => string.Equals(p.Name, name, StringComparison.Ordinal))
                ? new SearchAction.Spawn(name)
                : null;
        return null;
    }
}

/// <summary>Launchable programs. Browsing (empty query) lists them
/// all; a query matches their names.</summary>
public sealed class ProgramProvider : ISearchProvider
{
    private readonly IReadOnlyList<ProgramDefinition> _programs;

    public ProgramProvider(IReadOnlyList<ProgramDefinition> programs) => _programs = programs;

    public IEnumerable<SearchResult> Search(string query)
    {
        foreach (var program in _programs)
        {
            if (!program.UserVisible)
                continue;
            // The tagline matches too, so "wikipedia" finds Wick -
            // but a name match scores as itself, never worse.
            var byName = SearchScoring.MatchScore(query, program.Name);
            var byTagline = program.Tagline is { } tagline
                ? SearchScoring.MatchScore(query, tagline)
                : null;
            if (Best(byName, byTagline) is not { } match)
                continue;
            yield return new SearchResult(
                SearchKeys.ForProgram(program.Name), program.Name, "program",
                match + SearchScoring.ProgramBonus,
                new SearchAction.Spawn(program.Name));
        }
    }

    private static int? Best(int? a, int? b)
    {
        if (a is null)
            return b;
        return b is null ? a : Math.Max(a.Value, b.Value);
    }
}

/// <summary>Recently opened paths, matched by their display names.
/// Browsing shows the newest few in order.</summary>
public sealed class RecentProvider : ISearchProvider
{
    private readonly RecencyService _recency;
    private readonly int _browseLimit;

    public RecentProvider(RecencyService recency, int browseLimit = 20)
    {
        _recency = recency;
        _browseLimit = browseLimit;
    }

    public IEnumerable<SearchResult> Search(string query)
    {
        var browsing = query.Length == 0;
        var index = -1;
        foreach (var recent in _recency.RecentPaths)
        {
            index++;
            if (browsing && index >= _browseLimit)
                yield break;
            var title = DisplayName(recent.Path);
            if (SearchScoring.MatchScore(query, title) is not { } match)
                continue;
            // The recency-order penalty keeps newest-first among equal
            // matches without ever outweighing a match-quality tier.
            yield return new SearchResult(
                SearchKeys.ForPath(recent.Path), title,
                recent.IsDirectory ? "recent folder" : "recent file",
                match + SearchScoring.RecentBonus - Math.Min(index, SearchScoring.RecentBonus),
                new SearchAction.OpenPath(recent.Path));
        }
    }

    internal static string DisplayName(string path)
    {
        var name = Path.GetFileName(path);
        return name.Length == 0 ? path : name;
    }
}

/// <summary>Frequently used paths, weighted by frecency. Query-only:
/// browsing is the recent list's job.</summary>
public sealed class FrequentProvider : ISearchProvider
{
    private readonly RecencyService _recency;

    public FrequentProvider(RecencyService recency) => _recency = recency;

    public IEnumerable<SearchResult> Search(string query)
    {
        if (query.Length == 0)
            yield break;
        foreach (var frequent in _recency.FrequentPaths())
        {
            var title = RecentProvider.DisplayName(frequent.Path);
            if (SearchScoring.MatchScore(query, title) is not { } match)
                continue;
            yield return new SearchResult(
                SearchKeys.ForPath(frequent.Path), title,
                frequent.IsDirectory ? "frequent folder" : "frequent file",
                match + SearchScoring.FrequentBonus
                    + Math.Clamp(frequent.Score, 0, SearchScoring.MaxFrecencyBonus),
                new SearchAction.OpenPath(frequent.Path));
        }
    }
}
