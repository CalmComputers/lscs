using Srui.Core;

namespace Lightspeed.Core;

/// <summary>What activating a search result does. Carried on the
/// result as data so activation needs no per-category dispatch.</summary>
public abstract record SearchAction
{
    public sealed record Spawn(string Program, string? Argument = null) : SearchAction;
    public sealed record OpenPath(string Path) : SearchAction;

    /// <summary>Install a program the server publishes, where the user
    /// stands. The listing entry rides along: it is a Core type, so a
    /// provider may carry it (see CLAUDE.md 4.7).</summary>
    public sealed record Install(FeedProgram Program) : SearchAction;
}

/// <summary>One search result: a stable identity key (results with the
/// same key are the same thing, whichever provider surfaced them), a
/// display title, a spoken category, a precomputed score, and the
/// activation. A null action is announce-only - a learned pick whose
/// target no longer exists.</summary>
public sealed record SearchResult(
    string Key, string Title, string Category, int Score, SearchAction? Action);

/// <summary>Identity keys: "path:" plus the path as the provider had
/// it, or "program:" plus the program name. Keys compare under
/// <see cref="Comparer"/>, case-insensitively, so a file that is
/// recent, frequent, and indexed is one key everywhere and the pool
/// dedupes across providers by construction. The key is never folded:
/// a learned pick is rebuilt from it, and what it opens must be the
/// path the user picked, not a lowercased spelling of it.</summary>
public static class SearchKeys
{
    /// <summary>How keys are compared, everywhere they are.</summary>
    public static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;

    public static string ForPath(string path) => "path:" + path;

    public static string ForProgram(string name) => "program:" + name;

    public static bool TryGetPath(string key, out string path)
    {
        if (key.StartsWith("path:", StringComparison.Ordinal))
        {
            path = key["path:".Length..];
            return true;
        }
        path = "";
        return false;
    }

    public static bool TryGetProgram(string key, out string name)
    {
        if (key.StartsWith("program:", StringComparison.Ordinal))
        {
            name = key["program:".Length..];
            return true;
        }
        name = "";
        return false;
    }
}

/// <summary>
/// Lightspeed's additions to SRUI's scoring (<see cref="Fuzzy"/>):
/// providers score a candidate with <see cref="Fuzzy.FuzzyScore"/>,
/// whose tiers decide by match quality first, and add one of these.
/// The category bonuses stay under <see cref="Fuzzy.BonusLimit"/>, so
/// a program, a recent path, or a frequent one can only reorder among
/// matches of the same kind - a program matching mid-word never
/// outranks a folder the query starts. The learned tier sits above
/// the best match SRUI can produce.
/// </summary>
public static class SearchScoring
{
    /// <summary>The user previously picked this for this exact query.
    /// Above any match quality.</summary>
    public const int LearnedTier = 300_000;

    // Category bonuses: small reorderings within a match kind.
    public const int ProgramBonus = 1_500;
    public const int RecentBonus = 900;
    public const int FrequentBonus = 600;
    public const int MaxFrecencyBonus = 500;
}
