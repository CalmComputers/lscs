using Srui.Core;

namespace Lightspeed.Core;

/// <summary>Surfaces what the user taught for this exact query, above
/// everything else. A pick whose path no longer exists (or whose
/// program is gone) is announced as unavailable, never activated. A
/// remote path is presumed to exist: asking would put a network call
/// in every keystroke's search, and an open that fails says why
/// through the drive layer's error dialog, which "unavailable" never
/// could. Runs first: its key claims win the pool's dedupe.</summary>
public sealed class LearnedProvider : ISearchProvider
{
    private readonly LearnedChoices _learned;
    private readonly IReadOnlyList<ProgramDefinition> _programs;
    private readonly Func<string, bool> _pathExists;
    private readonly StartMenuCatalogue? _startMenu;

    public LearnedProvider(
        LearnedChoices learned,
        IReadOnlyList<ProgramDefinition> programs,
        Func<string, bool>? pathExists = null,
        StartMenuCatalogue? startMenu = null)
    {
        _learned = learned;
        _programs = programs;
        _pathExists = pathExists ?? (path => File.Exists(path) || Directory.Exists(path));
        _startMenu = startMenu;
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
            return !Drives.IsLocal(path) || _pathExists(path)
                ? new SearchAction.OpenPath(path)
                : null;
        if (SearchKeys.TryGetProgram(key, out var name))
            return _programs.Any(p => string.Equals(p.Name, name, StringComparison.Ordinal))
                ? new SearchAction.Spawn(name)
                : null;
        // Until the Start menu has been listed there is nothing to say
        // an entry is gone, and the launch says so if it is.
        if (SearchKeys.TryGetApp(key, out var appId))
            return _startMenu is null || _startMenu.Knows(appId)
                ? new SearchAction.LaunchApp(appId)
                : null;
        return null;
    }
}

/// <summary>Launchable programs, matched by name or tagline.</summary>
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
            var byName = Fuzzy.FuzzyScore(query, program.Name);
            var byTagline = program.Tagline is { } tagline
                ? Fuzzy.FuzzyScore(query, tagline)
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

/// <summary>What the Windows Start menu lists, matched by name: its
/// programs as "external program", below Lightspeed's own among equal
/// matches, and the documents, folders, and web links beside them as
/// "start menu various", with no bonus at all. Filters the catalogue's
/// last listing, so a query costs no call into Windows; nothing until
/// the first listing lands.</summary>
public sealed class StartMenuProvider : ISearchProvider
{
    public const string ProgramCategory = "external program";
    public const string VariousCategory = "start menu various";

    private readonly StartMenuCatalogue _startMenu;

    public StartMenuProvider(StartMenuCatalogue startMenu) => _startMenu = startMenu;

    public IEnumerable<SearchResult> Search(string query)
    {
        if (_startMenu.Entries is not { } entries)
            yield break;
        foreach (var entry in entries)
        {
            if (Fuzzy.FuzzyScore(query, entry.Name) is not { } match)
                continue;
            yield return entry.IsProgram
                ? new SearchResult(
                    SearchKeys.ForApp(entry.AppId), entry.Name, ProgramCategory,
                    match + SearchScoring.ExternalProgramBonus,
                    new SearchAction.LaunchApp(entry.AppId))
                : new SearchResult(
                    SearchKeys.ForApp(entry.AppId), entry.Name, VariousCategory,
                    match,
                    new SearchAction.LaunchApp(entry.AppId));
        }
    }
}

/// <summary>Recently opened paths, matched by their display names,
/// newest first among equal matches.</summary>
public sealed class RecentProvider : ISearchProvider
{
    private readonly RecencyService _recency;

    public RecentProvider(RecencyService recency) => _recency = recency;

    public IEnumerable<SearchResult> Search(string query)
    {
        var index = -1;
        foreach (var recent in _recency.RecentPaths)
        {
            index++;
            var title = DisplayName(recent.Path);
            if (Fuzzy.FuzzyScore(query, title) is not { } match)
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

/// <summary>Frequently used paths, weighted by frecency.</summary>
public sealed class FrequentProvider : ISearchProvider
{
    private readonly RecencyService _recency;

    public FrequentProvider(RecencyService recency) => _recency = recency;

    public IEnumerable<SearchResult> Search(string query)
    {
        foreach (var frequent in _recency.FrequentPaths())
        {
            var title = RecentProvider.DisplayName(frequent.Path);
            if (Fuzzy.FuzzyScore(query, title) is not { } match)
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
